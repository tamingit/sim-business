using System.Text.RegularExpressions;

namespace Tx.Core.Data;

/// <summary>
/// Where the app keeps its tables. The sample data goes in <see cref="Data"/> (readable by the MCP login);
/// admin accounts, generator state and migrations go in <see cref="App"/> (not readable by the MCP login).
/// The default is public + app. A custom schema "sim" uses sim + sim_app, so a whole copy of the app's data
/// can be thrown away with: drop schema sim, sim_app cascade.
/// </summary>
public sealed partial class DbSchemas
{
    public const string DefaultData = "public";
    public const string DefaultApp = "app";

    /// <summary>Longest custom name, leaving room for the "_app" suffix within PostgreSQL's 63 characters.</summary>
    public const int MaxLength = 59;

    public static readonly DbSchemas Default = new(DefaultData);

    [GeneratedRegex("^[a-z_][a-z0-9_]*$")]
    private static partial Regex Name();

    private DbSchemas(string data)
    {
        Data = data;
        App = data == DefaultData ? DefaultApp : data + "_app";
    }

    public string Data { get; }

    public string App { get; }

    public bool IsDefault => Data == DefaultData;

    /// <summary>The data schema as SQL (quoted when it isn't public).</summary>
    public string DataSql => IsDefault ? Data : Quote(Data);

    public string AppSql => IsDefault ? App : Quote(App);

    /// <summary>Returns an error message, or null if the name can be used. Blank means public.</summary>
    public static string? Validate(string? name)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0 || n == DefaultData) return null;
        if (!Name().IsMatch(n)) return "The schema name must be lowercase letters, digits and underscores, starting with a letter or underscore.";
        if (n.Length > MaxLength) return $"The schema name can be at most {MaxLength} characters.";
        if (n.StartsWith("pg_", StringComparison.Ordinal) || n is DefaultApp or "information_schema")
        {
            return $"\"{n}\" is reserved; pick another schema name.";
        }
        if (n.EndsWith("_app", StringComparison.Ordinal)) return "The schema name can't end in _app (the app adds that for its own tables).";
        return null;
    }

    /// <summary>Parses a schema name; blank means public. Throws if the name isn't valid.</summary>
    public static DbSchemas For(string? name)
    {
        var error = Validate(name);
        if (error != null) throw new ArgumentException(error, nameof(name));
        var n = (name ?? "").Trim();
        return n.Length == 0 || n == DefaultData ? Default : new DbSchemas(n);
    }

    private static string Quote(string identifier) => "\"" + identifier + "\"";
}
