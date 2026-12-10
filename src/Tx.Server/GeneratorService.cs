using System.Globalization;
using Microsoft.Extensions.Logging;
using Tx.Core;
using Tx.Core.Data;
using Tx.Core.Generator;

namespace Tx.Server;

public sealed record SeedRequest(int Years, string? EndDate, string? SeedValue, Dictionary<string, int>? Staff, int? ProfileId);

public sealed record ProgressDto(string From, string To, string At, int Percent);

public sealed record GeneratorStatusDto(
    string Mode,
    int Rate,
    string Now,
    string? SimClock,
    ProgressDto? Progress,
    string? Message,
    string? Error,
    IReadOnlyDictionary<string, long> Counts,
    IReadOnlyList<FeedItemDto> Recent);

public sealed record FeedItemDto(string At, string Action, string Record, string Location, string Amount);

/// <summary>
/// Runs the generator in the background: seeding, catch-up and live generation.
/// Only one of them runs at a time. The generator always starts paused when the app starts.
/// </summary>
public sealed class GeneratorService : IAsyncDisposable
{
    public const int MaxRate = 600;

    private readonly IDb _db;
    private readonly GeneratorSettings _settings;
    private readonly CompanyClock _clock;
    private readonly ILogger<GeneratorService> _log;
    private readonly SemaphoreSlim _control = new(1, 1);
    private readonly object _lock = new();

    private Task? _worker;
    private CancellationTokenSource? _cts;
    private Engine? _engine;
    private string _mode = "paused";
    private int _rate;
    private DateTime? _progressFrom;
    private DateTime? _progressTo;
    private string? _message;
    private string? _error;
    private DateTime? _savedClock;

    public GeneratorService(IDb db, GeneratorSettings settings, CompanyClock clock, ILogger<GeneratorService> log)
    {
        _db = db;
        _settings = settings;
        _clock = clock;
        _log = log;
        _rate = settings.DefaultRate;
        Owner = $"{Environment.MachineName} (pid {Environment.ProcessId}) #{Random.Shared.Next(0x1000, 0xFFFF):x4}";
    }

    /// <summary>Settings from generator-settings.json: the starting point for new business profiles.</summary>
    public GeneratorSettings Defaults => _settings;

    /// <summary>Identifies this app instance in the generator lease.</summary>
    public string Owner { get; }

    /// <summary>True while seeding, catching up or running.</summary>
    public bool IsActive
    {
        get
        {
            lock (_lock) return _mode is "running" or "catching_up" or "seeding";
        }
    }

    /// <summary>Loads the saved rate and clock (after connecting, or reconnecting to another database).</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            _engine = null;
            _mode = "paused";
            _message = null;
            _error = null;
            _progressFrom = null;
            _progressTo = null;
        }
        await ProfileStore.EnsureDefaultAsync(_db, _settings, ct);
        var active = await ProfileStore.ActiveAsync(_db, ct);
        _clock.Use(active?.Settings.TimeZone ?? _settings.TimeZone);
        var row = (await _db.QueryAsync(
            $"select g.rate::text, {_clock.LocalText("g.sim_clock")} from app.generator_state g where g.id = 1", null, ct))[0];
        _rate = int.Parse(row[0]!, CultureInfo.InvariantCulture);
        _savedClock = row[1] == null ? null : CompanyClock.ParseLocal(row[1]!);
    }

    public GeneratorStatusDto GetStatus()
    {
        lock (_lock)
        {
            var e = _engine;
            ProgressDto? progress = null;
            if (e != null && _progressFrom.HasValue && _progressTo.HasValue && _mode is "seeding" or "catching_up")
            {
                var total = (_progressTo.Value - _progressFrom.Value).TotalSeconds;
                var done = (e.SimClock - _progressFrom.Value).TotalSeconds;
                int pct = total <= 0 ? 100 : (int)Math.Clamp(done / total * 100, 0, 100);
                progress = new ProgressDto(Iso(_progressFrom.Value), Iso(_progressTo.Value), Iso(e.SimClock), pct);
            }
            var snap = e?.Feed.Snapshot();
            return new GeneratorStatusDto(
                _mode,
                _rate,
                Iso(_clock.NowLocal()),
                e != null ? Iso(e.SimClock) : _savedClock.HasValue ? Iso(_savedClock.Value) : null,
                progress,
                _message,
                _error,
                snap?.Counts ?? new Dictionary<string, long>(),
                snap?.Recent.Select(r => new FeedItemDto(Iso(r.At), r.Action, r.Record, r.Location, r.Amount)).ToList() ?? new List<FeedItemDto>());
        }
    }

    private static string Iso(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private void SetState(string mode, string? message = null, string? error = null)
    {
        lock (_lock)
        {
            _mode = mode;
            if (message != null) _message = message;
            if (error != null) _error = error;
        }
    }

    // ------------------------------------------------------------------
    // Commands (each returns an error message, or null on success)
    // ------------------------------------------------------------------

    public async Task<string?> StartAsync()
    {
        await _control.WaitAsync();
        try
        {
            if (_mode != "paused") return "The generator is already running.";
            if (_rate <= 0) return "Set a rate above 0 to start. A rate of 0 means paused.";
            if (await _db.LongAsync("select count(*)::text from public.staff_users") == 0)
            {
                return "There's no history yet. Seed history first.";
            }
            var profile = await ProfileStore.ActiveAsync(_db);
            if (profile == null) return "This data has no business profile. Reset, then seed with a profile.";
            var leaseError = await GeneratorLease.ClaimAsync(_db, _clock, Owner);
            if (leaseError != null) return leaseError;
            Engine engine;
            try
            {
                engine = await EngineStore.LoadAsync(_db, profile, _clock);
            }
            catch
            {
                await GeneratorLease.ReleaseAsync(_db, Owner);
                throw;
            }
            engine.SetRate(_rate);
            Launch(engine, "catching_up", ct => RunLiveAsync(engine, ct), "Catching up to now.");
            return null;
        }
        finally
        {
            _control.Release();
        }
    }

    public async Task StopAsync()
    {
        await _control.WaitAsync();
        try
        {
            await StopWorkerAsync();
        }
        finally
        {
            _control.Release();
        }
    }

    public async Task<string?> SetRateAsync(int rate)
    {
        if (rate < 0 || rate > MaxRate) return $"Enter a whole number from 0 to {MaxRate}.";
        await _control.WaitAsync();
        try
        {
            await _db.ExecuteAsync("update app.generator_state set rate = @rate where id = 1", new Args { ["rate"] = rate });
            lock (_lock) _rate = rate;
            if (rate == 0 && _mode is "running" or "catching_up")
            {
                await StopWorkerAsync();
                SetState("paused", "Rate set to 0: the generator is paused.");
            }
            return null;
        }
        finally
        {
            _control.Release();
        }
    }

    public async Task<string?> SeedAsync(SeedRequest req)
    {
        if (req.Years < 1 || req.Years > 20) return "Enter a whole number of years from 1 to 20.";
        if (req.ProfileId is not { } profileId) return "Pick a business profile, or create one.";
        var profile = await ProfileStore.GetAsync(_db, profileId);
        if (profile == null) return "That business profile no longer exists. Pick another.";
        var counts = new Dictionary<string, int>();
        foreach (var job in Engine.Jobs)
        {
            int n = req.Staff != null && req.Staff.TryGetValue(job, out var v) ? v : profile.Settings.StaffCounts.GetValueOrDefault(job);
            if (n < 0 || n > 500) return $"Enter a number of {job} users from 0 to 500.";
            counts[job] = n;
        }
        int locationCount = (int)await _db.LongAsync("select count(*)::text from public.locations");
        if (counts["Sales"] < locationCount || counts["Warehouse"] < locationCount)
        {
            return $"Sales and Warehouse need at least {locationCount} users each, so every location has one.";
        }
        if (counts["Billing"] < 1 || counts["Payables"] < 1) return "Billing and Payables need at least 1 user each.";
        var seedValue = (req.SeedValue ?? "").Trim();
        if (seedValue.Length > 100) return "Keep the seed value under 100 characters.";
        if (_mode == "paused" && !await EngineStore.HasGeneratedDataAsync(_db))
        {
            // The history is in the profile's time zone (checked again below, under the lock).
            _clock.Use(profile.Settings.TimeZone);
        }

        var now = _clock.NowLocal();
        var end = now;
        if (!string.IsNullOrWhiteSpace(req.EndDate))
        {
            if (!DateOnly.TryParseExact(req.EndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDate))
            {
                return "Enter the end date as yyyy-mm-dd, or leave it blank for now.";
            }
            var endOfDay = endDate.ToDateTime(new TimeOnly(23, 59, 59));
            if (endOfDay < now) end = endOfDay;
        }
        var start = end.AddYears(-req.Years);

        await _control.WaitAsync();
        try
        {
            if (_rate <= 0) return "Set a rate above 0 before seeding; seeding ticks at the generator's rate.";
            if (_mode == "seeding") return "Seeding is already running.";
            if (await EngineStore.HasGeneratedDataAsync(_db))
            {
                return "Seeding needs an empty database. Reset first.";
            }
            await StopWorkerAsync();
            var leaseError = await GeneratorLease.ClaimAsync(_db, _clock, Owner);
            if (leaseError != null) return leaseError;
            if (seedValue.Length == 0) seedValue = RandomSeed();

            var engine = await EngineStore.LoadAsync(_db, profile, _clock);
            engine.BeginSeed(seedValue, start, _rate, counts);
            await EngineStore.SaveSeedStartAsync(_db, engine, start, profile);
            lock (_lock)
            {
                _progressFrom = start;
                _progressTo = end;
            }
            Launch(engine, "seeding", ct => RunSeedAsync(engine, end, ct),
                $"Seeding history for {profile.CompanyName} ({Costing.Name(profile.Costing)} costing) with seed value '{seedValue}'.");
            return null;
        }
        finally
        {
            _control.Release();
        }
    }

    public async Task<string?> ResetAsync()
    {
        await _control.WaitAsync();
        try
        {
            await StopWorkerAsync();
            var leaseError = await GeneratorLease.ClaimAsync(_db, _clock, Owner);
            if (leaseError != null) return leaseError;
            SetState("resetting");
            try
            {
                await EngineStore.ResetAsync(_db);
            }
            finally
            {
                await GeneratorLease.ReleaseAsync(_db, Owner);
            }
            lock (_lock)
            {
                _engine = null;
                _error = null;
                _savedClock = null;
            }
            SetState("paused", "Reset complete. Generated data, staff and the change log were removed, and list prices were restored.");
            return null;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Reset failed");
            SetState("paused", null, "Reset failed: " + ex.Message);
            return "Reset failed: " + ex.Message;
        }
        finally
        {
            _control.Release();
        }
    }

    private static string RandomSeed()
    {
        const string chars = "abcdefghjkmnpqrstuvwxyz23456789";
        return new string(Enumerable.Range(0, 8).Select(_ => chars[Random.Shared.Next(chars.Length)]).ToArray());
    }

    // ------------------------------------------------------------------
    // Workers
    // ------------------------------------------------------------------

    private void Launch(Engine engine, string mode, Func<CancellationToken, Task> work, string message)
    {
        var cts = new CancellationTokenSource();
        lock (_lock)
        {
            _engine = engine;
            _cts = cts;
            _mode = mode;
            _message = message;
            _error = null;
        }
        _worker = Task.Run(async () =>
        {
            try
            {
                await work(cts.Token);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Generator stopped with an error");
                SetState("paused", null, ex.Message);
            }
            finally
            {
                try
                {
                    // Always flush: it also saves how far the clock got.
                    await EngineStore.FlushAsync(_db, engine, CancellationToken.None, Owner);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Final flush failed");
                    SetState("paused", null, ex.Message);
                }
                try
                {
                    await GeneratorLease.ReleaseAsync(_db, Owner);
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Could not release the generator lease");
                }
                lock (_lock)
                {
                    if (_mode != "paused") _mode = "paused";
                }
            }
        });
    }

    private async Task StopWorkerAsync()
    {
        CancellationTokenSource? cts;
        Task? worker;
        string modeBefore;
        lock (_lock)
        {
            cts = _cts;
            worker = _worker;
            modeBefore = _mode;
            _cts = null;
        }
        if (cts == null || worker == null) return;
        cts.Cancel();
        try
        {
            await worker;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Generator worker ended with an error");
        }
        cts.Dispose();
        lock (_lock)
        {
            if (modeBefore is "running" or "catching_up") _message = "Paused.";
            else if (modeBefore == "seeding") _message = "Seeding was stopped before it finished. Reset to start over.";
            _mode = "paused";
        }
    }

    private static DateTime NextHour(DateTime t) => new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0).AddHours(1);

    private async Task RunSeedAsync(Engine engine, DateTime end, CancellationToken ct)
    {
        var lastFlushDay = engine.SimClock.Date;
        while (engine.SimClock < end)
        {
            ct.ThrowIfCancellationRequested();
            var next = NextHour(engine.SimClock);
            if (next > end) next = end;
            engine.AdvanceTo(next);
            if (engine.HasPendingChanges || engine.SimClock.Date != lastFlushDay)
            {
                await EngineStore.FlushAsync(_db, engine, CancellationToken.None, Owner);
                lastFlushDay = engine.SimClock.Date;
            }
        }
        await EngineStore.FlushAsync(_db, engine, CancellationToken.None, Owner);
        var counts = engine.Feed.Snapshot().Counts.Values.Sum();
        SetState("paused", $"Seeding finished: {engine.StaffCount} staff users and {counts:N0} transactions. Start the generator to continue in real time.");
    }

    private async Task RunLiveAsync(Engine engine, CancellationToken ct)
    {
        // Catch up from the last saved time to now at full speed.
        var from = engine.SimClock;
        lock (_lock)
        {
            _progressFrom = from;
            _progressTo = _clock.NowLocal();
        }
        var lastFlushDay = engine.SimClock.Date;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var now = _clock.NowLocal();
            if (now - engine.SimClock < TimeSpan.FromSeconds(2)) break;
            lock (_lock) _progressTo = now;
            var next = NextHour(engine.SimClock);
            if (next > now) next = now;
            engine.AdvanceTo(next);
            if (engine.HasPendingChanges || engine.SimClock.Date != lastFlushDay)
            {
                await EngineStore.FlushAsync(_db, engine, CancellationToken.None, Owner);
                lastFlushDay = engine.SimClock.Date;
            }
        }
        await EngineStore.FlushAsync(_db, engine, CancellationToken.None, Owner);
        SetState("running", from < _clock.NowLocal().AddMinutes(-1)
            ? $"Caught up from {Iso(from)}. Running in real time."
            : "Running in real time.");

        // Live: process ticks as real time reaches them.
        var lastFlush = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            int rate;
            lock (_lock) rate = _rate;
            if (rate != engine.Rate) engine.SetRate(rate);

            engine.AdvanceTo(_clock.NowLocal());
            if (engine.HasPendingChanges || DateTime.UtcNow - lastFlush > TimeSpan.FromMinutes(1))
            {
                await EngineStore.FlushAsync(_db, engine, CancellationToken.None, Owner);
                lastFlush = DateTime.UtcNow;
            }
            var wait = engine.NextTickAt - _clock.NowLocal();
            if (wait > TimeSpan.FromSeconds(1)) wait = TimeSpan.FromSeconds(1);
            if (wait < TimeSpan.FromMilliseconds(20)) wait = TimeSpan.FromMilliseconds(20);
            await Task.Delay(wait, ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopWorkerAsync();
    }
}
