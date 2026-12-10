using System.Data.Common;
using Microsoft.Extensions.Logging;
using Tx.Core.Data;

namespace Tx.Server;

public sealed record ConnectionTestResult(
    bool Ok, string? Error, string? ServerVersion, string? User, bool CanCreateRoles, bool HasAppSchema, bool CanCreateSchema);

/// <summary>
/// Connects the app to a PostgreSQL database: tests it, applies migrations, sets up the MCP login
/// and swaps it in. The desktop app uses this whenever the user saves a new connection.
/// </summary>
public sealed class DatabaseConnector
{
    private readonly SwitchableDb _db;
    private readonly Func<string, IDb> _factory;
    private readonly GeneratorService _generator;
    private readonly ILogger<DatabaseConnector> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DatabaseConnector(SwitchableDb db, TxServerOptions options, GeneratorService generator, ILogger<DatabaseConnector> log)
    {
        _db = db;
        _factory = options.DbFactory;
        _generator = generator;
        _log = log;
    }

    public bool IsConnected => _db.IsConnected;

    public string? Host { get; private set; }

    public string? Port { get; private set; }

    public string? Database { get; private set; }

    public string? Display { get; private set; }

    public string McpRole { get; private set; } = "mcp_reader";

    public string? McpPassword { get; private set; }

    /// <summary>Why the last connection attempt failed.</summary>
    public string? Error { get; private set; }

    /// <summary>A non-fatal problem, e.g. the MCP login couldn't be created.</summary>
    public string? Warning { get; private set; }

    /// <summary>The schemas the connected database uses.</summary>
    public DbSchemas Schemas { get; private set; } = DbSchemas.Default;

    public async Task<ConnectionTestResult> TestAsync(string connectionString, DbSchemas schemas)
    {
        var db = _factory(connectionString);
        try
        {
            var r = (await db.QueryAsync(
                "select current_setting('server_version'), current_user::text, " +
                "(select (rolsuper or rolcreaterole)::text from pg_roles where rolname = current_user), " +
                "(exists (select 1 from pg_tables where schemaname = @app and tablename = 'schema_migrations') " +
                "and exists (select 1 from pg_tables where schemaname = @data))::text, " +
                "has_database_privilege(current_database(), 'CREATE')::text",
                new Args { ["app"] = schemas.App, ["data"] = schemas.Data }))[0];
            return new ConnectionTestResult(true, null, r[0], r[1], r[2] == "true", r[3] == "true", r[4] == "true");
        }
        catch (Exception ex)
        {
            return new ConnectionTestResult(false, Clean(ex), null, null, false, false, false);
        }
        finally
        {
            if (db is IAsyncDisposable d) await d.DisposeAsync();
        }
    }

    /// <summary>Connects, migrates and switches the app to this database. Returns an error message or null.</summary>
    public async Task<string?> ConnectAsync(string connectionString, DbSchemas schemas, string mcpRole, string? mcpPassword, int attempts = 1)
    {
        await _gate.WaitAsync();
        try
        {
            var inner = SchemaDb.Wrap(_factory(connectionString), schemas);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    var applied = await Migrator.MigrateAsync(inner, schemas);
                    if (applied.Count > 0) _log.LogInformation("Applied migrations: {Migrations}", string.Join(", ", applied));
                    break;
                }
                catch (Exception ex) when (attempt < attempts)
                {
                    _log.LogWarning("Database not ready ({Message}); retrying in 2s", ex.Message);
                    await Task.Delay(2000);
                }
                catch (Exception ex)
                {
                    Error = Clean(ex);
                    if (inner is IAsyncDisposable d) await d.DisposeAsync();
                    return Error;
                }
            }

            Warning = null;
            if (!string.IsNullOrEmpty(mcpPassword))
            {
                try
                {
                    await McpAccess.EnsureAsync(inner, mcpRole, mcpPassword);
                    _log.LogInformation("Read-only MCP login '{Role}' is ready", mcpRole);
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Could not set up the MCP login '{Role}'", mcpRole);
                    Warning = $"Connected, but the read-only MCP login '{mcpRole}' couldn't be set up ({Clean(ex)}). " +
                              "Ask a superuser to run docs/mcp-reader.sql.";
                }
            }

            await _generator.StopAsync();
            _db.Swap(inner);
            await _generator.InitializeAsync(CancellationToken.None);

            var b = new DbConnectionStringBuilder { ConnectionString = connectionString };
            Host = Get(b, "host") ?? Get(b, "server") ?? "localhost";
            Port = Get(b, "port") ?? "5432";
            Database = Get(b, "database");
            Display = schemas.IsDefault ? $"{Database} on {Host}:{Port}" : $"{Database} (schema {schemas.Data}) on {Host}:{Port}";
            Schemas = schemas;
            McpRole = mcpRole;
            McpPassword = string.IsNullOrEmpty(mcpPassword) ? null : mcpPassword;
            Error = null;
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string? Get(DbConnectionStringBuilder b, string key) => b.TryGetValue(key, out var v) ? v?.ToString() : null;

    private static string Clean(Exception ex)
    {
        var m = ex.Message.Trim();
        if (m.StartsWith("psql failed: ", StringComparison.Ordinal)) m = m["psql failed: ".Length..];
        return m.Replace("psql: error: ", "", StringComparison.Ordinal);
    }
}
