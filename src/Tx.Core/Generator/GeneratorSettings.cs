using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tx.Core.Generator;

public enum ActionKind
{
    CustomerOrder,
    ShipOrder,
    InvoiceOrder,
    CancelOrder,
    CustomerPayment,
    ReceiveInventory,
    PayVendors,
}

/// <summary>
/// Everything that shapes generated data. Defaults are below; an optional
/// generator-settings.json next to the app overrides any of them.
/// </summary>
public sealed class GeneratorSettings
{
    public string TimeZone { get; set; } = "America/Chicago";

    public int DefaultRate { get; set; } = 10;

    public int CustomerCap { get; set; } = 500;

    public int VendorCap { get; set; } = 20;

    /// <summary>Default staff counts per job for seeding.</summary>
    public Dictionary<string, int> StaffCounts { get; set; } = new()
    {
        ["Sales"] = 10,
        ["Warehouse"] = 5,
        ["Billing"] = 4,
        ["Payables"] = 3,
        ["Executive"] = 3,
    };

    /// <summary>Relative order volume per location id (1-5).</summary>
    public double[] LocationWeights { get; set; } = { 1.25, 0.85, 1.3, 1.0, 0.8 };

    public bool SkipHolidays { get; set; } = true;

    public List<HolidayRule> Holidays { get; set; } = HolidayRule.Defaults();

    /// <summary>Activity levels as a share of the peak rate.</summary>
    public Dictionary<string, double> Levels { get; set; } = new()
    {
        ["Off"] = 0.0,
        ["Low"] = 0.1,
        ["Normal"] = 0.6,
        ["Peak"] = 1.0,
    };

    public Dictionary<string, ActionSettings> Actions { get; set; } = ActionSettings.Defaults();

    public CustomerHabitSettings CustomerHabits { get; set; } = new();

    public VendorHabitSettings VendorHabits { get; set; } = new();

    /// <summary>Chance (%) that a batch payment leaves one invoice out; it is paid later on its own.</summary>
    public double LeftOutInvoicePct { get; set; } = 3;

    public int LeftOutLateDaysMin { get; set; } = 7;

    public int LeftOutLateDaysMax { get; set; } = 30;

    /// <summary>Chance (%) that a payment only partly pays its last invoice.</summary>
    public double PartialPaymentPct { get; set; } = 10;

    /// <summary>Chance (%) that Ship or Invoice passes over the oldest eligible order.</summary>
    public double PassOverPct { get; set; } = 5;

    /// <summary>Share (%) of receipts that restock low or backordered products.</summary>
    public double RestockPct { get; set; } = 80;

    /// <summary>Share (%) of restock receipts that come from the product's typical vendor.</summary>
    public double TypicalVendorPct { get; set; } = 85;

    public int ReorderPoint { get; set; } = 8;

    public int RestockTargetMin { get; set; } = 20;

    public int RestockTargetMax { get; set; } = 40;

    public int MaxReceiptLines { get; set; } = 6;

    /// <summary>Largest random difference (%) between a line's price or cost and the list value.</summary>
    public double LinePriceVariationPct { get; set; } = 5;

    public PriceChangeSettings PriceChanges { get; set; } = new();

    public List<TermsOption> Terms { get; set; } = new()
    {
        new() { Name = "Due on receipt", Days = 0, Weight = 10 },
        new() { Name = "Net 15", Days = 15, Weight = 20 },
        new() { Name = "Net 30", Days = 30, Weight = 55 },
        new() { Name = "Net 45", Days = 45, Weight = 15 },
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Loads defaults, then applies the JSON file if it exists.</summary>
    public static GeneratorSettings Load(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return new GeneratorSettings();
        }
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<GeneratorSettings>(json, JsonOptions) ?? new GeneratorSettings();
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>Reads settings JSON; missing fields keep their defaults. Throws JsonException on bad JSON.</summary>
    public static GeneratorSettings FromJson(string? json)
        => string.IsNullOrWhiteSpace(json) ? new GeneratorSettings() : JsonSerializer.Deserialize<GeneratorSettings>(json, JsonOptions) ?? new GeneratorSettings();

    /// <summary>A deep copy (through JSON).</summary>
    public GeneratorSettings Clone() => FromJson(ToJson());

    public ActionSettings ActionFor(ActionKind kind)
        => Actions.TryGetValue(kind.ToString(), out var a) ? a : new ActionSettings();
}

public sealed class ActionSettings
{
    public double Odds { get; set; }

    public List<ScheduleWindow> Schedule { get; set; } = new();

    private static ScheduleWindow W(string days, int from, int to, string level) => new() { Days = days, From = from, To = to, Level = level };

    public static Dictionary<string, ActionSettings> Defaults() => new()
    {
        [nameof(ActionKind.CustomerOrder)] = new() { Odds = 28, Schedule = { W("Mon-Fri", 8, 17, "Normal"), W("Mon-Fri", 11, 14, "Peak"), W("Sat", 9, 13, "Low") } },
        [nameof(ActionKind.ShipOrder)] = new() { Odds = 32, Schedule = { W("Mon-Fri", 8, 17, "Normal"), W("Mon-Fri", 11, 14, "Peak") } },
        [nameof(ActionKind.InvoiceOrder)] = new() { Odds = 32, Schedule = { W("Mon-Fri", 8, 17, "Normal"), W("Mon-Fri", 11, 14, "Peak") } },
        [nameof(ActionKind.CancelOrder)] = new() { Odds = 1, Schedule = { W("Mon-Fri", 8, 17, "Normal") } },
        [nameof(ActionKind.CustomerPayment)] = new() { Odds = 10, Schedule = { W("All", 0, 24, "Low"), W("Mon-Fri", 8, 17, "Normal") } },
        [nameof(ActionKind.ReceiveInventory)] = new() { Odds = 8, Schedule = { W("Mon,Wed,Fri", 9, 12, "Normal") } },
        [nameof(ActionKind.PayVendors)] = new() { Odds = 3, Schedule = { W("Tue,Thu", 9, 15, "Normal") } },
    };
}

/// <summary>A weekly window, e.g. Mon-Fri 8 to 17 at Normal. Later windows override earlier ones.</summary>
public sealed class ScheduleWindow
{
    /// <summary>All, Mon-Fri, Sat-Sun, or a list such as Mon,Wed,Fri.</summary>
    public string Days { get; set; } = "Mon-Fri";

    /// <summary>First hour (0-23).</summary>
    public int From { get; set; }

    /// <summary>End hour, exclusive (1-24).</summary>
    public int To { get; set; } = 24;

    public string Level { get; set; } = "Normal";
}

public sealed class CustomerHabitSettings
{
    public double OnTimePct { get; set; } = 70;

    public double LatePct { get; set; } = 25;

    public double NeverPct { get; set; } = 5;

    /// <summary>Each customer pays on one weekday (fixed per customer), so invoices due the same week are paid together.</summary>
    public bool WeeklyPaymentDay { get; set; } = true;

    /// <summary>On-time customers pay up to this many days before the due date.</summary>
    public int OnTimeDaysEarlyMax { get; set; } = 5;

    public int LateDaysMin { get; set; } = 5;

    public int LateDaysMax { get; set; } = 45;

    /// <summary>Share (%) of a never-pay customer's invoices that are never paid.</summary>
    public double NeverUnpaidPct { get; set; } = 30;
}

public sealed class VendorHabitSettings
{
    /// <summary>Share (%) of vendors paid only when they demand it.</summary>
    public double WhenDemandedPct { get; set; } = 15;

    /// <summary>Normal vendors are paid this many days before the due date.</summary>
    public int PayDaysEarly { get; set; } = 3;

    public int DemandedLateDaysMin { get; set; } = 7;

    public int DemandedLateDaysMax { get; set; } = 28;
}

public sealed class PriceChangeSettings
{
    /// <summary>Average days between list-price changes for one product.</summary>
    public double AverageDays { get; set; } = 60;

    public double MaxPct { get; set; } = 25;

    /// <summary>Share (%) of changes that are small.</summary>
    public double SmallSharePct { get; set; } = 80;

    public double SmallMaxPct { get; set; } = 4;

    /// <summary>Share (%) of changes that are increases.</summary>
    public double IncreasePct { get; set; } = 60;
}

public sealed class TermsOption
{
    public string Name { get; set; } = "Net 30";

    public int Days { get; set; } = 30;

    public double Weight { get; set; } = 1;
}
