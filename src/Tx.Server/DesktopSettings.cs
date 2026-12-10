using System.Data.Common;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tx.Core.Data;

namespace Tx.Server;

/// <summary>Protects stored passwords. The Windows app uses DPAPI (per Windows user).</summary>
public interface ISecretProtector
{
    string Protect(string plain);

    string Unprotect(string stored);
}

/// <summary>No real protection (base64 only). Used outside Windows, for development and tests.</summary>
public sealed class PlainTextProtector : ISecretProtector
{
    public string Protect(string plain) => "plain:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));

    public string Unprotect(string stored) => stored.StartsWith("plain:", StringComparison.Ordinal)
        ? Encoding.UTF8.GetString(Convert.FromBase64String(stored[6..]))
        : stored;
}

public sealed class ConnectionSettings
{
    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 5432;

    public string Database { get; set; } = "sim_business";

    /// <summary>Schema for the sample data (internals go in &lt;schema&gt;_app). Blank or public uses public + app.</summary>
    public string Schema { get; set; } = DbSchemas.DefaultData;

    public string Username { get; set; } = "";

    public string ProtectedPassword { get; set; } = "";

    /// <summary>Disable, Prefer, Require, VerifyCA or VerifyFull.</summary>
    public string SslMode { get; set; } = "Prefer";

    public string McpRole { get; set; } = "mcp_reader";

    public string ProtectedMcpPassword { get; set; } = "";

    [JsonIgnore]
    public DbSchemas Schemas => DbSchemas.For(Schema);

    /// <summary>An Npgsql-style connection string (quoting handled by DbConnectionStringBuilder).</summary>
    public string ToConnectionString(string password)
    {
        var b = new DbConnectionStringBuilder
        {
            ["Host"] = Host,
            ["Port"] = Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Database"] = Database,
            ["Username"] = Username,
            ["Password"] = password,
            ["SSL Mode"] = SslMode,
            ["Timeout"] = "15",
        };
        return b.ConnectionString;
    }
}

public sealed class DesktopSettings
{
    public ConnectionSettings? Connection { get; set; }

    /// <summary>What closing the window does while the generator runs: ask, tray or stop.</summary>
    public string CloseBehavior { get; set; } = "ask";
}

/// <summary>Reads and writes the desktop app's settings.json (in %APPDATA%\SimBusiness on Windows).</summary>
public sealed class DesktopSettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _path;
    private readonly object _lock = new();

    public DesktopSettingsStore(string directory, ISecretProtector protector)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "settings.json");
        Protector = protector;
    }

    public ISecretProtector Protector { get; }

    public string FilePath => _path;

    public DesktopSettings Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_path)) return new DesktopSettings();
            try
            {
                return JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(_path), Json) ?? new DesktopSettings();
            }
            catch (JsonException)
            {
                return new DesktopSettings();
            }
        }
    }

    public void Save(DesktopSettings settings)
    {
        lock (_lock)
        {
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Json));
            File.Move(tmp, _path, true);
        }
    }

    public void Update(Action<DesktopSettings> change)
    {
        lock (_lock)
        {
            var s = Load();
            change(s);
            Save(s);
        }
    }
}
