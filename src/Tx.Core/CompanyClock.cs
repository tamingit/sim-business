using System.Globalization;

namespace Tx.Core;

/// <summary>
/// The company's wall clock. The generator works in company-local time (business hours,
/// holidays); timestamps are written with their UTC offset so PostgreSQL stores the right instant.
/// </summary>
public sealed class CompanyClock
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Windows without ICU (before Windows 10 1903) only knows Windows zone names.
    private static readonly Dictionary<string, string> WindowsZones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["America/New_York"] = "Eastern Standard Time",
        ["America/Chicago"] = "Central Standard Time",
        ["America/Denver"] = "Mountain Standard Time",
        ["America/Phoenix"] = "US Mountain Standard Time",
        ["America/Los_Angeles"] = "Pacific Standard Time",
        ["America/Anchorage"] = "Alaskan Standard Time",
        ["Pacific/Honolulu"] = "Hawaiian Standard Time",
    };

    private sealed record Current(TimeZoneInfo Zone, string ZoneId);

    private volatile Current _current;

    public CompanyClock(string timeZoneId)
    {
        _current = Resolve(timeZoneId) ?? new Current(TimeZoneInfo.Utc, "UTC");
    }

    private static Current? Resolve(string timeZoneId)
    {
        if (TryFind(timeZoneId, out var zone) ||
            (WindowsZones.TryGetValue(timeZoneId, out var windowsId) && TryFind(windowsId, out zone)))
        {
            return new Current(zone, timeZoneId);
        }
        return null;
    }

    /// <summary>Whether this machine knows the time zone (IANA name, e.g. America/Chicago).</summary>
    public static bool IsKnown(string? timeZoneId) => !string.IsNullOrWhiteSpace(timeZoneId) && Resolve(timeZoneId) != null;

    /// <summary>Switches to another company's time zone (the business profile in use decides it). Unknown zones are ignored.</summary>
    public void Use(string timeZoneId)
    {
        var next = Resolve(timeZoneId);
        if (next != null) _current = next;
    }

    private static bool TryFind(string id, out TimeZoneInfo zone)
    {
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception)
        {
            zone = TimeZoneInfo.Utc;
            return false;
        }
    }

    public TimeZoneInfo Zone => _current.Zone;

    /// <summary>IANA zone name, also understood by PostgreSQL.</summary>
    public string ZoneId => _current.ZoneId;

    public DateTime NowLocal() => DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone), DateTimeKind.Unspecified);

    /// <summary>Company-local time as a timestamptz literal with offset, e.g. 2026-12-09 12:06:00.000000-06:00.</summary>
    public string Ts(DateTime local)
    {
        var off = Zone.IsInvalidTime(local) ? Zone.BaseUtcOffset : Zone.GetUtcOffset(local);
        var sign = off < TimeSpan.Zero ? "-" : "+";
        off = off.Duration();
        return local.ToString("yyyy-MM-dd HH:mm:ss.ffffff", Inv) + sign + off.ToString("hh\\:mm", Inv);
    }

    /// <summary>SQL expression that returns a timestamptz column as company-local text yyyy-MM-dd HH:mm:ss.</summary>
    public string LocalText(string column) => $"to_char({column} at time zone '{ZoneId}', 'YYYY-MM-DD HH24:MI:SS')";

    public static DateTime ParseLocal(string s) => DateTime.ParseExact(s, "yyyy-MM-dd HH:mm:ss", Inv);

    public static DateOnly ParseDate(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", Inv);
}
