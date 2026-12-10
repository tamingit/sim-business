using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tx.Core.Data;
using Tx.Server;

namespace Tx.Desktop;

/// <summary>Where the desktop app keeps its files.</summary>
public sealed record DesktopPaths(string Settings, string LocalData)
{
    /// <summary>Rolling log of the server and generator.</summary>
    public string LogFile => Path.Combine(LocalData, "logs", "app.log");

    /// <summary>The embedded browser's profile (cache, cookies).</summary>
    public string WebViewData => Path.Combine(LocalData, "WebView2");

    public const string FolderName = "SimBusiness";

    /// <summary>The folder name before the app was renamed to Sim Business; its settings are copied over once.</summary>
    private const string OldFolderName = "TransactionalExample";

    /// <summary>%APPDATA%\SimBusiness for settings (TX_SETTINGS_DIR overrides), %LOCALAPPDATA% for the rest.</summary>
    public static DesktopPaths Default()
    {
        var settings = Environment.GetEnvironmentVariable("TX_SETTINGS_DIR");
        if (string.IsNullOrWhiteSpace(settings))
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            settings = Path.Combine(appData, FolderName);
            CopyOldSettings(Path.Combine(appData, OldFolderName), settings);
        }

        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FolderName);
        return new DesktopPaths(settings, local);
    }

    /// <summary>First start after the rename: bring the saved connection and generator settings along.</summary>
    private static void CopyOldSettings(string from, string to)
    {
        try
        {
            if (Directory.Exists(to) || !Directory.Exists(from)) return;
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from))
            {
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            }
        }
        catch (IOException)
        {
            // Not fatal: the app asks for the connection again.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// Runs the app's web server inside the desktop process, on a free port on 127.0.0.1.
/// Only the app's own window can use it: it signs in once with a launch token that is new each run.
/// </summary>
public sealed class ServerHost
{
    private readonly WebApplication _app;
    private readonly string _launchToken;

    private ServerHost(WebApplication app, Uri baseUri, string launchToken)
    {
        _app = app;
        BaseUri = baseUri;
        _launchToken = launchToken;

        // Held directly so they stay usable after the server's service provider is disposed.
        Generator = app.Services.GetRequiredService<GeneratorService>();
        Settings = app.Services.GetRequiredService<DesktopSettingsStore>();
    }

    public Uri BaseUri { get; }

    /// <summary>The first page the window opens; it signs the window in and redirects to the app.</summary>
    public Uri LaunchUri => new(BaseUri, "/?launch=" + Uri.EscapeDataString(_launchToken));

    public GeneratorService Generator { get; }

    public DesktopSettingsStore Settings { get; }

    public static async Task<ServerHost> StartAsync(DesktopPaths paths, ISecretProtector protector, Func<string, IDb> dbFactory)
    {
        Directory.CreateDirectory(paths.Settings);
        Directory.CreateDirectory(paths.LocalData);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        var options = new TxServerOptions
        {
            Mode = ServerMode.Desktop,
            DbFactory = dbFactory,
            SettingsDirectory = paths.Settings,
            Protector = protector,
            LaunchToken = token,
            WebAssetsAssembly = typeof(ServerHost).Assembly,
            Urls = "http://127.0.0.1:0",
            ContentRoot = AppContext.BaseDirectory,
            GeneratorSettingsFile = Path.Combine(paths.Settings, "generator-settings.json"),
            ConfigureBuilder = builder =>
            {
                builder.Logging.ClearProviders();
                builder.Logging.AddProvider(new FileLoggerProvider(paths.LogFile));
                builder.Logging.SetMinimumLevel(LogLevel.Information);
                builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
            },
        };

        var app = await TxServer.BuildAsync(Array.Empty<string>(), options);
        await app.StartAsync();

        // Port 0 means Kestrel picked a free port; it reports the real address once started.
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault()
            ?? throw new InvalidOperationException("The local web server didn't report its address.");
        return new ServerHost(app, new Uri(address.TrimEnd('/') + "/"), token);
    }

    /// <summary>Stops the generator (saving its last hour of work), then the web server.</summary>
    public async Task StopAsync(TimeSpan timeout)
    {
        try
        {
            await Generator.StopAsync().WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            _app.Logger.LogWarning("The generator didn't stop within {Seconds} seconds; quitting anyway.", timeout.TotalSeconds);
        }

        using var cts = new CancellationTokenSource(timeout);
        await _app.StopAsync(cts.Token);
        await _app.DisposeAsync();
    }
}
