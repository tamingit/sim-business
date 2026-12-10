using System.Globalization;
using Tx.Core.Data;

namespace Tx.Core.Generator;

/// <summary>How shipped stock is costed.</summary>
public enum CostingMethod
{
    /// <summary>Average cost per location and product, updated by every receipt ("layered" costing is often implemented this way).</summary>
    MovingAverage,

    /// <summary>First in, first out: shipments use the oldest receipt lines first.</summary>
    Fifo,

    /// <summary>Last in, first out: shipments use the newest receipt lines first.</summary>
    Lifo,
}

public static class Costing
{
    public const string MovingAverageName = "Moving average";
    public const string FifoName = "FIFO";
    public const string LifoName = "LIFO";

    public static readonly string[] Names = { MovingAverageName, FifoName, LifoName };

    /// <summary>The name stored in the database and shown to people.</summary>
    public static string Name(CostingMethod m) => m switch
    {
        CostingMethod.Fifo => FifoName,
        CostingMethod.Lifo => LifoName,
        _ => MovingAverageName,
    };

    public static bool TryParse(string? name, out CostingMethod method)
    {
        switch ((name ?? "").Trim().ToLowerInvariant())
        {
            case "moving average": case "movingaverage": case "average": method = CostingMethod.MovingAverage; return true;
            case "fifo": method = CostingMethod.Fifo; return true;
            case "lifo": method = CostingMethod.Lifo; return true;
            default: method = CostingMethod.MovingAverage; return false;
        }
    }

    public static CostingMethod Parse(string? name)
        => TryParse(name, out var m) ? m : throw new ArgumentException($"Unknown costing method '{name}'. Use Moving average, FIFO or LIFO.");

    /// <summary>FIFO and LIFO track cost layers (receipt lines); moving average doesn't.</summary>
    public static bool UsesLayers(this CostingMethod m) => m != CostingMethod.MovingAverage;
}

/// <summary>A saved business profile: company name, costing method and generator settings.</summary>
public sealed class BusinessProfile
{
    public int Id { get; set; }

    /// <summary>The profile's own name, e.g. "Electronics, FIFO".</summary>
    public string Name { get; set; } = "";

    public string CompanyName { get; set; } = "";

    public CostingMethod Costing { get; set; }

    public GeneratorSettings Settings { get; set; } = new();

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>Reads and writes app.business_profiles, and which profile the current data uses.</summary>
public static class ProfileStore
{
    public const string DefaultProfileName = "Default";
    public const string DefaultCompanyName = "Example Electronics Supply";

    private const string Columns =
        "p.id::text, p.name, p.company_name, p.costing_method, p.settings::text, " +
        "to_char(p.created_at at time zone 'UTC', 'YYYY-MM-DD HH24:MI:SS'), to_char(p.updated_at at time zone 'UTC', 'YYYY-MM-DD HH24:MI:SS')";

    public static async Task<List<BusinessProfile>> ListAsync(IDb db, CancellationToken ct = default)
        => (await db.QueryAsync($"select {Columns} from app.business_profiles p order by lower(p.name)", null, ct)).Select(Read).ToList();

    public static async Task<BusinessProfile?> GetAsync(IDb db, int id, CancellationToken ct = default)
        => (await db.QueryAsync($"select {Columns} from app.business_profiles p where p.id = @id", new Args { ["id"] = id }, ct)).Select(Read).FirstOrDefault();

    /// <summary>The profile the current data was seeded with, or null (no data yet, or reset).</summary>
    public static async Task<BusinessProfile?> ActiveAsync(IDb db, CancellationToken ct = default)
        => (await db.QueryAsync(
            $"select {Columns} from app.business_profiles p join app.generator_state g on g.profile_id = p.id where g.id = 1", null, ct))
            .Select(Read).FirstOrDefault();

    public static async Task<int> CreateAsync(IDb db, BusinessProfile p, CancellationToken ct = default)
    {
        var id = await db.ScalarAsync(
            "insert into app.business_profiles (name, company_name, costing_method, settings) values (@name, @company, @costing, @settings::jsonb) returning id::text",
            Args(p), ct);
        p.Id = int.Parse(id!, CultureInfo.InvariantCulture);
        return p.Id;
    }

    public static Task UpdateAsync(IDb db, BusinessProfile p, CancellationToken ct = default)
    {
        var args = Args(p);
        args["id"] = p.Id;
        return db.ExecuteAsync(
            "update app.business_profiles set name = @name, company_name = @company, costing_method = @costing, settings = @settings::jsonb, " +
            "updated_at = now() where id = @id", args, ct);
    }

    public static Task DeleteAsync(IDb db, int id, CancellationToken ct = default)
        => db.ExecuteAsync("delete from app.business_profiles where id = @id", new Args { ["id"] = id }, ct);

    /// <summary>
    /// Creates the Default profile (moving average, the given settings) when there are no profiles, and gives
    /// data generated before profiles existed the Default profile, so it keeps running as it did.
    /// </summary>
    public static async Task EnsureDefaultAsync(IDb db, GeneratorSettings defaults, CancellationToken ct = default)
    {
        if (await db.LongAsync("select count(*)::text from app.business_profiles", null, ct) == 0)
        {
            await CreateAsync(db, new BusinessProfile
            {
                Name = DefaultProfileName,
                CompanyName = DefaultCompanyName,
                Costing = CostingMethod.MovingAverage,
                Settings = defaults.Clone(),
            }, ct);
        }
        if (await ActiveAsync(db, ct) == null && await EngineStore.HasGeneratedDataAsync(db, ct))
        {
            var id = await db.ScalarAsync(
                "select id::text from app.business_profiles order by (name = @name) desc, id limit 1", new Args { ["name"] = DefaultProfileName }, ct);
            var profile = await GetAsync(db, int.Parse(id!, CultureInfo.InvariantCulture), ct);
            var from = await db.ScalarAsync("select coalesce(history_from, now())::text from app.generator_state where id = 1", null, ct);
            await db.RunBatchAsync(new SqlBatch()
                .Add("update app.generator_state set profile_id = @id where id = 1", new Args { ["id"] = profile!.Id })
                .Add(CompanySql, CompanyArgs(profile, from!)), ct);
        }
    }

    internal const string CompanySql =
        "insert into public.company (id, name, costing_method, profile_name, seeded_at) values (1, @company, @costing, @profile, @from::timestamptz) " +
        "on conflict (id) do update set name = excluded.name, costing_method = excluded.costing_method, " +
        "profile_name = excluded.profile_name, seeded_at = excluded.seeded_at";

    internal static Args CompanyArgs(BusinessProfile p, string from) => new()
    {
        ["company"] = p.CompanyName,
        ["costing"] = Costing.Name(p.Costing),
        ["profile"] = p.Name,
        ["from"] = from,
    };

    private static Args Args(BusinessProfile p) => new()
    {
        ["name"] = p.Name.Trim(),
        ["company"] = p.CompanyName.Trim(),
        ["costing"] = Costing.Name(p.Costing),
        ["settings"] = p.Settings.ToJson(),
    };

    private static BusinessProfile Read(string?[] r) => new()
    {
        Id = int.Parse(r[0]!, CultureInfo.InvariantCulture),
        Name = r[1]!,
        CompanyName = r[2]!,
        Costing = Costing.Parse(r[3]),
        Settings = GeneratorSettings.FromJson(r[4]),
        CreatedAt = CompanyClock.ParseLocal(r[5]!),
        UpdatedAt = CompanyClock.ParseLocal(r[6]!),
    };
}
