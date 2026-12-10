using Tx.Core.Data;
using Tx.Server;
#if USE_PSQL
using Tx.Data.Psql;
#else
using Tx.Data.Npgsql;
#endif

// The Docker/web host. Settings come from configuration (appsettings.json or environment variables).
// TX_DESKTOP_MODE=true runs the desktop flavor (connection screen, no sign-in) for testing outside Windows.

var config = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables()
    .AddCommandLine(args)
    .Build();

#if USE_PSQL
static IDb CreateDb(string cs) => new PsqlDb(cs);
#else
static IDb CreateDb(string cs) => new NpgsqlDb(cs);
#endif

bool desktop = string.Equals(Environment.GetEnvironmentVariable("TX_DESKTOP_MODE"), "true", StringComparison.OrdinalIgnoreCase);

var options = new TxServerOptions
{
    Mode = desktop ? ServerMode.Desktop : ServerMode.Web,
    DbFactory = CreateDb,
    ConnectionString = config.GetConnectionString("Main"),
    Schema = config["Database:Schema"],
    McpRole = config["Mcp:ReaderUser"] ?? "mcp_reader",
    McpPassword = config["Mcp:ReaderPassword"],
    SettingsDirectory = Environment.GetEnvironmentVariable("TX_SETTINGS_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SimBusiness"),
    LaunchToken = Environment.GetEnvironmentVariable("TX_LAUNCH_TOKEN"),
};

var app = await TxServer.BuildAsync(args, options);
await app.RunAsync();
