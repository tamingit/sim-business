using System.Globalization;

namespace Tx.Core.Generator;

/// <summary>
/// A holiday as a yearly rule:
///   fixed:MM-DD            same date every year
///   fixed:MM-DD:observed   moved to Friday/Monday when it falls on Saturday/Sunday
///   nth:MM:Weekday:N       Nth weekday of the month (N = 1-4), e.g. nth:11:Thursday:4
///   nth:MM:Weekday:N:+D    the same, plus D days (day after Thanksgiving = nth:11:Thursday:4:+1)
///   last:MM:Weekday        last weekday of the month
/// </summary>
public sealed class HolidayRule
{
    public string Name { get; set; } = "";

    public string Rule { get; set; } = "";

    public static List<HolidayRule> Defaults() => new()
    {
        new() { Name = "New Year's Day", Rule = "fixed:01-01:observed" },
        new() { Name = "Martin Luther King Jr. Day", Rule = "nth:01:Monday:3" },
        new() { Name = "Washington's Birthday", Rule = "nth:02:Monday:3" },
        new() { Name = "Memorial Day", Rule = "last:05:Monday" },
        new() { Name = "Juneteenth", Rule = "fixed:06-19:observed" },
        new() { Name = "Independence Day", Rule = "fixed:07-04:observed" },
        new() { Name = "Labor Day", Rule = "nth:09:Monday:1" },
        new() { Name = "Columbus Day", Rule = "nth:10:Monday:2" },
        new() { Name = "Veterans Day", Rule = "fixed:11-11:observed" },
        new() { Name = "Thanksgiving Day", Rule = "nth:11:Thursday:4" },
        new() { Name = "Day after Thanksgiving", Rule = "nth:11:Thursday:4:+1" },
        new() { Name = "Christmas Day", Rule = "fixed:12-25:observed" },
    };

    /// <summary>The date this rule falls on in the given year.</summary>
    public DateOnly Resolve(int year)
    {
        var p = Rule.Split(':');
        switch (p[0])
        {
            case "fixed":
            {
                var md = p[1].Split('-');
                var d = new DateOnly(year, int.Parse(md[0], CultureInfo.InvariantCulture), int.Parse(md[1], CultureInfo.InvariantCulture));
                if (p.Length > 2 && p[2] == "observed")
                {
                    if (d.DayOfWeek == DayOfWeek.Saturday) d = d.AddDays(-1);
                    else if (d.DayOfWeek == DayOfWeek.Sunday) d = d.AddDays(1);
                }
                return d;
            }
            case "nth":
            {
                int month = int.Parse(p[1], CultureInfo.InvariantCulture);
                var dow = Enum.Parse<DayOfWeek>(p[2], true);
                int n = int.Parse(p[3], CultureInfo.InvariantCulture);
                var d = new DateOnly(year, month, 1);
                while (d.DayOfWeek != dow) d = d.AddDays(1);
                d = d.AddDays(7 * (n - 1));
                if (p.Length > 4) d = d.AddDays(int.Parse(p[4], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
                return d;
            }
            case "last":
            {
                int month = int.Parse(p[1], CultureInfo.InvariantCulture);
                var dow = Enum.Parse<DayOfWeek>(p[2], true);
                var d = new DateOnly(year, month, 1).AddMonths(1).AddDays(-1);
                while (d.DayOfWeek != dow) d = d.AddDays(-1);
                return d;
            }
            default:
                throw new FormatException($"Unknown holiday rule '{Rule}' for {Name}.");
        }
    }
}

public sealed class HolidayCalendar
{
    private readonly List<HolidayRule> _rules;
    private readonly Dictionary<int, HashSet<DateOnly>> _byYear = new();

    public HolidayCalendar(List<HolidayRule> rules) => _rules = rules;

    public bool IsHoliday(DateOnly date)
    {
        if (!_byYear.TryGetValue(date.Year, out var set))
        {
            set = new HashSet<DateOnly>();
            // An observed holiday can move across a year boundary (Jan 1 on a Saturday is observed Dec 31).
            for (int y = date.Year - 1; y <= date.Year + 1; y++)
            {
                foreach (var r in _rules)
                {
                    var d = r.Resolve(y);
                    if (d.Year == date.Year) set.Add(d);
                }
            }
            _byYear[date.Year] = set;
        }
        return set.Contains(date);
    }
}

/// <summary>Activity level (0-1) for each weekday (Mon = 0) and hour.</summary>
public sealed class WeeklySchedule
{
    private static readonly string[] DayNames = { "mon", "tue", "wed", "thu", "fri", "sat", "sun" };

    private readonly double[,] _levels = new double[7, 24];

    public WeeklySchedule(IEnumerable<ScheduleWindow> windows, IReadOnlyDictionary<string, double> levels)
    {
        foreach (var w in windows)
        {
            if (!levels.TryGetValue(w.Level, out var level))
            {
                throw new FormatException($"Unknown activity level '{w.Level}'.");
            }
            foreach (var day in ParseDays(w.Days))
            {
                for (int h = Math.Max(0, w.From); h < Math.Min(24, w.To); h++)
                {
                    _levels[day, h] = level;
                }
            }
        }
    }

    public double At(int day, int hour) => _levels[day, hour];

    public static int DayIndex(DateTime t) => ((int)t.DayOfWeek + 6) % 7;

    private static IEnumerable<int> ParseDays(string spec)
    {
        var s = spec.Trim().ToLowerInvariant();
        if (s == "all") return Enumerable.Range(0, 7);
        var result = new List<int>();
        foreach (var part in s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var range = part.Split('-');
            int a = Day(range[0]);
            int b = range.Length > 1 ? Day(range[1]) : a;
            for (int d = a; ; d = (d + 1) % 7)
            {
                result.Add(d);
                if (d == b) break;
            }
        }
        return result;
    }

    private static int Day(string name)
    {
        var key = name.Trim();
        if (key.Length > 3) key = key[..3];
        int i = Array.IndexOf(DayNames, key);
        if (i < 0) throw new FormatException($"Unknown day '{name}'.");
        return i;
    }
}
