using System.Globalization;
using Tx.Core.Data;

namespace Tx.Core.Generator;

/// <summary>
/// The transaction generator. Seeding, catch-up and live generation all run through AdvanceTo;
/// only the clock differs (simulated for seeding and catch-up, real time for live).
/// The engine keeps the working state in memory and records every change in Pending,
/// which EngineStore writes to PostgreSQL in one transaction per flush.
/// </summary>
public sealed partial class Engine
{
    private static readonly ActionKind[] Kinds = Enum.GetValues<ActionKind>();
    private static readonly CultureInfo Money = CultureInfo.GetCultureInfo("en-US");

    public static readonly string[] Jobs = { "Sales", "Warehouse", "Billing", "Payables", "Executive" };
    public static readonly string[] DataTypes = { "Inventory", "Invoicing", "Customer payments", "Vendor payments" };

    private readonly GeneratorSettings _s;
    private readonly CompanyClock _clock;
    private readonly HolidayCalendar _holidays;
    private readonly WeeklySchedule[] _schedules;
    private readonly double[] _odds;
    private readonly double _sumOdds;
    private readonly double[,] _hourWeight = new double[7, 24];

    private Random _r = new(1);
    private ulong _salt;

    internal string[] LocationCodes = Array.Empty<string>();
    private double[] _locCum = Array.Empty<double>();
    internal ProductInfo[] Products = Array.Empty<ProductInfo>();
    private double[] _prodCum = Array.Empty<double>();

    internal readonly Dictionary<int, StaffInfo> Staff = new();
    private readonly Dictionary<string, List<StaffInfo>> _staffByJob = new();
    private readonly Dictionary<(string Job, short Loc), List<StaffInfo>> _staffByJobLoc = new();
    internal readonly List<CustomerInfo> Customers = new();
    private readonly HashSet<string> _customerNames = new(StringComparer.Ordinal);
    internal readonly List<VendorInfo> Vendors = new();
    private readonly Dictionary<string, VendorInfo> _vendorByName = new(StringComparer.Ordinal);

    internal StockCell[,] Stock = new StockCell[0, 0];
    private int[,] _backorderQty = new int[0, 0];

    internal readonly Dictionary<long, OrderInfo> ActiveOrders = new();
    private readonly SortedSet<long> _openOrders = new();
    private SortedSet<long>[] _backorders = Array.Empty<SortedSet<long>>();
    private readonly SortedSet<long> _shippedOrders = new();
    private readonly RandomSet<long> _cancelable = new();

    private readonly PriorityQueue<Doc, DateTime> _waitingInvoices = new();
    private readonly Dictionary<int, List<Doc>> _eligibleInvoices = new();
    private readonly RandomSet<int> _eligibleCustomers = new();
    private readonly PriorityQueue<Doc, DateTime> _waitingReceipts = new();
    private readonly Dictionary<int, List<Doc>> _eligibleReceipts = new();
    private readonly RandomSet<int> _eligibleVendors = new();

    internal long LastOrderId;
    internal long LastReceiptId;
    internal long LastInvoiceId;
    internal long LastCustomerPaymentId;
    internal long LastSupplierPaymentId;
    internal long LastPriceChangeId;
    internal int LastStaffId;

    private DateOnly _lastPriceDay;
    private DateOnly _holidayDay = DateOnly.MinValue;
    private bool _holidayValue;

    internal readonly ChangeSet Pending = new();

    public Engine(GeneratorSettings settings, CompanyClock clock)
    {
        _s = settings;
        _clock = clock;
        _holidays = new HolidayCalendar(settings.Holidays);
        _schedules = Kinds.Select(k => new WeeklySchedule(settings.ActionFor(k).Schedule, settings.Levels)).ToArray();
        _odds = Kinds.Select(k => Math.Max(0, settings.ActionFor(k).Odds)).ToArray();
        _sumOdds = _odds.Sum();
        for (int d = 0; d < 7; d++)
        {
            for (int h = 0; h < 24; h++)
            {
                double w = 0;
                for (int i = 0; i < Kinds.Length; i++) w += _odds[i] * _schedules[i].At(d, h);
                _hourWeight[d, h] = w;
            }
        }
    }

    public ActivityFeed Feed { get; } = new();

    public CompanyClock Clock => _clock;

    /// <summary>Time the engine has processed up to (company-local).</summary>
    public DateTime SimClock { get; private set; }

    public DateTime NextTickAt { get; private set; }

    public int Rate { get; private set; }

    public string SeedValue { get; private set; } = "";

    /// <summary>How shipments are costed; fixed for the life of the data (set by EngineStore.LoadAsync).</summary>
    public CostingMethod CostingMethod { get; internal set; }

    public bool HasPendingChanges => Pending.HasChanges;

    public int StaffCount => Staff.Count;

    // ------------------------------------------------------------------
    // Setup
    // ------------------------------------------------------------------

    internal void SetReference(string[] locationCodes, ProductInfo[] products)
    {
        LocationCodes = locationCodes;
        Products = products;
        int lc = locationCodes.Length, pc = products.Length;
        Stock = new StockCell[lc, pc];
        for (int l = 0; l < lc; l++)
            for (int p = 0; p < pc; p++)
                Stock[l, p] = new StockCell();
        _backorderQty = new int[lc, pc];
        _backorders = Enumerable.Range(0, lc).Select(_ => new SortedSet<long>()).ToArray();
        _locCum = Cumulative(Enumerable.Range(0, lc).Select(i => i < _s.LocationWeights.Length ? Math.Max(0, _s.LocationWeights[i]) : 1.0));
    }

    private void SetSeed(string seedValue)
    {
        SeedValue = seedValue;
        _salt = StableHash.Of(seedValue);
        foreach (var p in Products)
        {
            p.Popularity = 0.3 + StableHash.Percent(_salt, p.Id, 9) / 100.0 * 1.4;
        }
        _prodCum = Cumulative(Products.Select(p => p.Popularity));
    }

    /// <summary>Starts a new history: creates the staff and sets the clock to the start date.</summary>
    public void BeginSeed(string seedValue, DateTime start, int rate, IReadOnlyDictionary<string, int> staffCounts)
    {
        SetSeed(seedValue);
        _r = new Random((int)(_salt & 0x7FFFFFFF));
        Rate = rate;
        SimClock = start;
        _lastPriceDay = DateOnly.FromDateTime(start);
        NextTickAt = start + Gap();
        CreateStaff(start, staffCounts);
    }

    /// <summary>Finishes loading saved state; generation continues from the saved clock.</summary>
    internal void FinishLoad(string? seedValue, DateTime? simClock, int rate)
    {
        SetSeed(seedValue ?? "unseeded");
        var clock = simClock ?? _clock.NowLocal();
        _r = new Random((int)((_salt ^ (ulong)clock.Ticks) & 0x7FFFFFFF));
        Rate = rate;
        SimClock = clock;
        _lastPriceDay = DateOnly.FromDateTime(clock);
        NextTickAt = clock + Gap();
    }

    public void SetRate(int rate)
    {
        Rate = rate;
        NextTickAt = SimClock + Gap();
    }

    // ------------------------------------------------------------------
    // Clock
    // ------------------------------------------------------------------

    /// <summary>Processes every tick up to and including limit.</summary>
    public void AdvanceTo(DateTime limit)
    {
        if (Rate <= 0)
        {
            if (limit > SimClock) SimClock = limit;
            return;
        }
        while (NextTickAt <= limit)
        {
            var t = NextTickAt;
            RunDaily(t);
            int day = WeeklySchedule.DayIndex(t), hour = t.Hour;
            if (_hourWeight[day, hour] <= 0 || IsHoliday(t))
            {
                // Nothing can happen this hour: jump to the next one.
                SimClock = t;
                NextTickAt = new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0).AddHours(1) + Gap();
                continue;
            }
            ProcessTick(t, day, hour);
            SimClock = t;
            NextTickAt = t + Gap();
        }
        if (limit > SimClock) SimClock = limit;
    }

    private TimeSpan Gap()
    {
        double mean = 60.0 / Math.Max(1, Rate);
        double u = _r.NextDouble();
        return TimeSpan.FromSeconds(-Math.Log(1.0 - u) * mean);
    }

    private bool IsHoliday(DateTime t)
    {
        if (!_s.SkipHolidays) return false;
        var d = DateOnly.FromDateTime(t);
        if (d != _holidayDay)
        {
            _holidayDay = d;
            _holidayValue = _holidays.IsHoliday(d);
        }
        return _holidayValue;
    }

    private void RunDaily(DateTime t)
    {
        var day = DateOnly.FromDateTime(t);
        while (_lastPriceDay < day)
        {
            _lastPriceDay = _lastPriceDay.AddDays(1);
            PriceChanges(_lastPriceDay);
        }
    }

    private void ProcessTick(DateTime t, int day, int hour)
    {
        DrainWaiting(t);
        Span<double> w = stackalloc double[Kinds.Length];
        double total = 0;
        for (int i = 0; i < Kinds.Length; i++)
        {
            w[i] = _odds[i] * _schedules[i].At(day, hour);
            total += w[i];
        }
        // The rate is the peak: at lower activity levels some ticks produce nothing.
        if (_r.NextDouble() * _sumOdds >= total) return;

        for (int attempt = 0; attempt < Kinds.Length; attempt++)
        {
            double eligible = 0;
            for (int i = 0; i < Kinds.Length; i++)
            {
                if (w[i] > 0 && !IsEligible(Kinds[i])) w[i] = 0;
                eligible += w[i];
            }
            if (eligible <= 0) return;

            double pick = _r.NextDouble() * eligible;
            int chosen = -1;
            for (int i = 0; i < Kinds.Length; i++)
            {
                if (w[i] <= 0) continue;
                chosen = i;
                pick -= w[i];
                if (pick < 0) break;
            }
            if (Do(Kinds[chosen], t)) return;
            w[chosen] = 0; // skip it and pick another eligible action
        }
    }

    private bool IsEligible(ActionKind k) => k switch
    {
        ActionKind.CustomerOrder => HasJob("Sales"),
        ActionKind.ShipOrder => _openOrders.Count > 0 && HasJob("Warehouse"),
        ActionKind.InvoiceOrder => _shippedOrders.Count > 0 && HasJob("Billing"),
        ActionKind.CancelOrder => _cancelable.Count > 0 && HasJob("Sales"),
        ActionKind.CustomerPayment => _eligibleCustomers.Count > 0 && HasJob("Billing"),
        ActionKind.ReceiveInventory => HasJob("Warehouse"),
        ActionKind.PayVendors => _eligibleVendors.Count > 0 && HasJob("Payables"),
        _ => false,
    };

    private bool Do(ActionKind k, DateTime t) => k switch
    {
        ActionKind.CustomerOrder => DoOrder(t),
        ActionKind.ShipOrder => DoShip(t),
        ActionKind.InvoiceOrder => DoInvoice(t),
        ActionKind.CancelOrder => DoCancel(t),
        ActionKind.CustomerPayment => DoCustomerPayment(t),
        ActionKind.ReceiveInventory => DoReceive(t),
        ActionKind.PayVendors => DoPayVendors(t),
        _ => false,
    };

    private void DrainWaiting(DateTime t)
    {
        while (_waitingInvoices.TryPeek(out var d, out var at) && at <= t)
        {
            _waitingInvoices.Dequeue();
            AddEligible(_eligibleInvoices, _eligibleCustomers, d);
        }
        while (_waitingReceipts.TryPeek(out var d, out var at) && at <= t)
        {
            _waitingReceipts.Dequeue();
            AddEligible(_eligibleReceipts, _eligibleVendors, d);
        }
    }

    private static void AddEligible(Dictionary<int, List<Doc>> byParty, RandomSet<int> parties, Doc d)
    {
        if (!byParty.TryGetValue(d.PartyId, out var list))
        {
            list = new List<Doc>();
            byParty[d.PartyId] = list;
        }
        list.Add(d);
        parties.Add(d.PartyId);
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private bool Chance(double pct) => _r.NextDouble() * 100.0 < pct;

    private T Pick<T>(IReadOnlyList<T> items) => items[_r.Next(items.Count)];

    private static double[] Cumulative(IEnumerable<double> weights)
    {
        var list = new List<double>();
        double sum = 0;
        foreach (var w in weights)
        {
            sum += w;
            list.Add(sum);
        }
        return list.ToArray();
    }

    private int PickWeighted(double[] cumulative)
    {
        double x = _r.NextDouble() * cumulative[^1];
        int i = Array.BinarySearch(cumulative, x);
        if (i < 0) i = ~i;
        return Math.Min(i, cumulative.Length - 1);
    }

    private short PickLocation() => (short)(PickWeighted(_locCum) + 1);

    private ProductInfo PickProduct() => Products[PickWeighted(_prodCum)];

    private bool HasJob(string job) => _staffByJob.TryGetValue(job, out var list) && list.Count > 0;

    private StaffInfo? PickStaff(string job, short loc)
    {
        if (_staffByJobLoc.TryGetValue((job, loc), out var here) && here.Count > 0) return here[_r.Next(here.Count)];
        if (_staffByJob.TryGetValue(job, out var all) && all.Count > 0) return all[_r.Next(all.Count)];
        return null;
    }

    private TermsOption PickTerms()
    {
        var terms = _s.Terms.Count > 0 ? _s.Terms : new List<TermsOption> { new() };
        double x = _r.NextDouble() * terms.Sum(t => Math.Max(0, t.Weight));
        foreach (var t in terms)
        {
            x -= Math.Max(0, t.Weight);
            if (x < 0) return t;
        }
        return terms[^1];
    }

    private decimal Vary(decimal list)
    {
        double pct = (_r.NextDouble() * 2 - 1) * _s.LinePriceVariationPct;
        var v = Math.Round(list * (decimal)(1 + pct / 100.0), 2, MidpointRounding.AwayFromZero);
        return v < 0.01m ? 0.01m : v;
    }

    private static string Fmt(decimal amount) => amount.ToString("C", Money);

    private string Loc(short loc) => LocationCodes[loc - 1];

    private void Log(DateTime t, string table, string record, string action, string detail)
        => Pending.ChangeLog.Add(new string?[] { _clock.Ts(t), table, record, action, detail });

    private void MarkStock(short loc, int productId)
    {
        var cell = Stock[loc - 1, productId - 1];
        if (cell.Dirty) return;
        cell.Dirty = true;
        Pending.Stock.Add((loc, productId, cell));
    }

    // ------------------------------------------------------------------
    // Loading saved state (used by EngineStore)
    // ------------------------------------------------------------------

    internal void AddStaff(StaffInfo s)
    {
        Staff[s.Id] = s;
        if (!_staffByJob.TryGetValue(s.Job, out var list)) _staffByJob[s.Job] = list = new List<StaffInfo>();
        list.Add(s);
        foreach (var loc in s.Locations)
        {
            if (!_staffByJobLoc.TryGetValue((s.Job, loc), out var here)) _staffByJobLoc[(s.Job, loc)] = here = new List<StaffInfo>();
            here.Add(s);
        }
        if (s.Id > LastStaffId) LastStaffId = s.Id;
    }

    internal void AddCustomer(CustomerInfo c, string name)
    {
        Customers.Add(c);
        _customerNames.Add(name);
    }

    internal void AddVendor(VendorInfo v)
    {
        Vendors.Add(v);
        _vendorByName[v.Name] = v;
    }

    internal void AddActiveOrder(OrderInfo o)
    {
        ActiveOrders[o.Id] = o;
        switch (o.Status)
        {
            case "Open":
                _openOrders.Add(o.Id);
                _cancelable.Add(o.Id);
                break;
            case "Backordered":
                _backorders[o.Loc - 1].Add(o.Id);
                _cancelable.Add(o.Id);
                foreach (var l in o.Lines) _backorderQty[o.Loc - 1, l.ProductId - 1] += l.Quantity;
                break;
            case "Shipped":
                _shippedOrders.Add(o.Id);
                break;
        }
    }

    /// <summary>Call after FinishLoad so the seed salt is known.</summary>
    internal void AddOpenInvoice(Doc d) => ScheduleInvoice(d, Customers[d.PartyId - 1]);

    internal void AddOpenReceipt(Doc d) => ScheduleReceipt(d, Vendors[d.PartyId - 1]);

    // ------------------------------------------------------------------
    // Payment timing (fixed by the customer's or vendor's habit)
    // ------------------------------------------------------------------

    private void ScheduleInvoice(Doc d, CustomerInfo c)
    {
        var h = _s.CustomerHabits;
        var dueAt = d.Due.ToDateTime(new TimeOnly(9, 0));
        DateTime at;
        if (d.LeftOut)
        {
            at = (dueAt > d.Date ? dueAt : d.Date).AddDays(StableHash.Range(_salt, d.Id, 7, _s.LeftOutLateDaysMin, _s.LeftOutLateDaysMax));
        }
        else if (c.Habit == "On time")
        {
            // Paid on the customer's payment day on or before the target date.
            at = dueAt.AddDays(-StableHash.Range(_salt, d.Id, 1, 0, h.OnTimeDaysEarlyMax));
            if (h.WeeklyPaymentDay)
            {
                at = at.AddDays(-DaysBack(at, PaymentDay(c.Id)));
                if (at < d.Date)
                {
                    // Short terms (e.g. due on receipt): paid on the next payment day.
                    var next = d.Date.Date.AddHours(9);
                    at = next.AddDays(DaysForward(next, PaymentDay(c.Id)));
                }
            }
        }
        else
        {
            if (c.Habit == "Never" && StableHash.Percent(_salt, d.Id, 2) < h.NeverUnpaidPct) return; // never paid
            // Paid on the customer's first payment day after the late target.
            at = dueAt.AddDays(StableHash.Range(_salt, d.Id, 3, h.LateDaysMin, h.LateDaysMax));
            if (h.WeeklyPaymentDay) at = at.AddDays(DaysForward(at, PaymentDay(c.Id)));
        }
        if (at < d.Date) at = d.Date;
        d.EligibleAt = at;
        _waitingInvoices.Enqueue(d, at);
    }

    /// <summary>The weekday (Mon = 0 ... Fri = 4) a customer sends payments.</summary>
    private int PaymentDay(int customerId) => StableHash.Range(_salt, customerId, 11, 0, 4);

    private static int DaysBack(DateTime t, int weekday) => (WeeklySchedule.DayIndex(t) - weekday + 7) % 7;

    private static int DaysForward(DateTime t, int weekday) => (weekday - WeeklySchedule.DayIndex(t) + 7) % 7;

    private void ScheduleReceipt(Doc d, VendorInfo v)
    {
        var h = _s.VendorHabits;
        var dueAt = d.Due.ToDateTime(new TimeOnly(9, 0));
        DateTime at;
        if (d.LeftOut)
        {
            at = (dueAt > d.Date ? dueAt : d.Date).AddDays(StableHash.Range(_salt, d.Id, 8, _s.LeftOutLateDaysMin, _s.LeftOutLateDaysMax));
        }
        else if (v.Habit == "When demanded")
        {
            at = dueAt.AddDays(StableHash.Range(_salt, d.Id, 4, h.DemandedLateDaysMin, h.DemandedLateDaysMax));
        }
        else
        {
            at = dueAt.AddDays(-h.PayDaysEarly);
        }
        if (at < d.Date) at = d.Date;
        d.EligibleAt = at;
        _waitingReceipts.Enqueue(d, at);
    }
}
