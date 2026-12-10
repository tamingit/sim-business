using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tx.Core;
using Tx.Core.Data;
using Tx.Core.Generator;

namespace Tx.Server;

public enum ServerMode
{
    /// <summary>Docker/web: connection from configuration, admin sign-in.</summary>
    Web,

    /// <summary>Windows app: the user enters the connection; no sign-in (a launch token proves the request comes from the app window).</summary>
    Desktop,
}

public sealed class TxServerOptions
{
    public ServerMode Mode { get; init; } = ServerMode.Web;

    /// <summary>Creates the database driver for a connection string (Npgsql in production).</summary>
    public required Func<string, IDb> DbFactory { get; init; }

    /// <summary>Web mode: the database connection string.</summary>
    public string? ConnectionString { get; init; }

    /// <summary>Web mode: the schema for the sample data (internals go in &lt;schema&gt;_app). Blank or public uses public + app.</summary>
    public string? Schema { get; init; }

    /// <summary>Web mode: the read-only MCP login.</summary>
    public string McpRole { get; init; } = "mcp_reader";

    public string? McpPassword { get; init; }

    /// <summary>Desktop mode: where settings.json lives.</summary>
    public string? SettingsDirectory { get; init; }

    public ISecretProtector Protector { get; init; } = new PlainTextProtector();

    /// <summary>Desktop mode: secret the app window passes once (?launch=...) to get its session cookie.</summary>
    public string? LaunchToken { get; init; }

    /// <summary>Serve the React build from this assembly's embedded resources instead of a wwwroot folder.</summary>
    public Assembly? WebAssetsAssembly { get; init; }

    public string? Urls { get; init; }

    public string? ContentRoot { get; init; }

    public string? GeneratorSettingsFile { get; init; }

    /// <summary>Last-chance changes to the host builder (logging, for example) before the app is built.</summary>
    public Action<WebApplicationBuilder>? ConfigureBuilder { get; init; }
}

public static partial class TxServer
{
    private static readonly string[] SslModes = { "Disable", "Prefer", "Require", "VerifyCA", "VerifyFull" };

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex RoleName();

    /// <summary>Builds the configured app (connected and migrated in web mode), ready to run.</summary>
    public static async Task<WebApplication> BuildAsync(string[] args, TxServerOptions o)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = o.ContentRoot,
        });
        if (o.Urls != null) builder.WebHost.UseUrls(o.Urls);
        o.ConfigureBuilder?.Invoke(builder);

        var settingsFile = o.GeneratorSettingsFile
            ?? builder.Configuration["Generator:SettingsFile"]
            ?? Path.Combine(builder.Environment.ContentRootPath, "generator-settings.json");
        var settings = GeneratorSettings.Load(settingsFile);
        var clock = new CompanyClock(settings.TimeZone);
        var db = new SwitchableDb();

        builder.Services.AddSingleton(o);
        builder.Services.AddSingleton(db);
        builder.Services.AddSingleton<IDb>(db);
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(clock);
        builder.Services.AddSingleton<GeneratorService>();
        builder.Services.AddSingleton<DatabaseConnector>();
        builder.Services.AddSingleton<AdminAccounts>();
        builder.Services.AddSingleton<BrowseService>();
        builder.Services.AddSingleton<StaffService>();
        if (o.Mode == ServerMode.Desktop)
        {
            builder.Services.AddSingleton(new DesktopSettingsStore(
                o.SettingsDirectory ?? throw new InvalidOperationException("Desktop mode needs a settings directory."), o.Protector));
        }

        if (o.Mode == ServerMode.Desktop)
        {
            // Session cookies die with the process; each launch signs in again with its launch token.
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        }

        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(c =>
            {
                c.Cookie.Name = o.Mode == ServerMode.Desktop ? "tx_desktop" : "tx_admin";
                c.Cookie.HttpOnly = true;
                c.Cookie.SameSite = SameSiteMode.Strict;
                c.SlidingExpiration = true;
                c.ExpireTimeSpan = TimeSpan.FromHours(12);
                c.Events.OnRedirectToLogin = ctx =>
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
            });
        builder.Services.AddAuthorization();

        var app = builder.Build();
        var connector = app.Services.GetRequiredService<DatabaseConnector>();
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Tx.Server");

        if (o.Mode == ServerMode.Web)
        {
            var schemaError = DbSchemas.Validate(o.Schema);
            if (schemaError != null) throw new InvalidOperationException("Database__Schema: " + schemaError);
            var error = await connector.ConnectAsync(
                o.ConnectionString ?? throw new InvalidOperationException("Set ConnectionStrings__Main."),
                DbSchemas.For(o.Schema), o.McpRole, o.McpPassword, attempts: 30);
            if (error != null) throw new InvalidOperationException("Could not connect to the database: " + error);
            if (connector.Warning != null) log.LogWarning("{Warning}", connector.Warning);
        }
        else
        {
            var store = app.Services.GetRequiredService<DesktopSettingsStore>();
            var saved = store.Load().Connection;
            var schemaError = saved == null ? null : DbSchemas.Validate(saved.Schema);
            if (schemaError != null)
            {
                log.LogWarning("Saved connection has an invalid schema: {Error}", schemaError);
            }
            else if (saved != null)
            {
                var error = await connector.ConnectAsync(
                    saved.ToConnectionString(Unprotect(store, saved.ProtectedPassword)),
                    saved.Schemas, saved.McpRole, Unprotect(store, saved.ProtectedMcpPassword));
                if (error != null) log.LogWarning("Saved connection failed: {Error}", error);
            }
        }

        Configure(app, o);
        return app;
    }

    private static string Unprotect(DesktopSettingsStore store, string value)
        => string.IsNullOrEmpty(value) ? "" : store.Protector.Unprotect(value);

    private static void Configure(WebApplication app, TxServerOptions o)
    {
        bool desktop = o.Mode == ServerMode.Desktop;

        // API errors come back as { error } JSON.
        app.Use(async (ctx, next) =>
        {
            try
            {
                await next();
            }
            catch (NotConnectedException ex) when (!ctx.Response.HasStarted)
            {
                ctx.Response.StatusCode = StatusCodes.Status409Conflict;
                await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
            }
            catch (Exception ex) when (!ctx.Response.HasStarted && ctx.Request.Path.StartsWithSegments("/api"))
            {
                app.Logger.LogError(ex, "Request failed: {Path}", ctx.Request.Path);
                ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
            }
        });

        app.UseAuthentication();

        if (desktop)
        {
            // The app window opens /?launch=<token> once; that becomes the session cookie.
            app.Use(async (ctx, next) =>
            {
                var token = ctx.Request.Query["launch"].ToString();
                if (token.Length > 0 && o.LaunchToken != null &&
                    System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                        System.Text.Encoding.UTF8.GetBytes(token), System.Text.Encoding.UTF8.GetBytes(o.LaunchToken)))
                {
                    await SignInAsync(ctx, "desktop");
                    ctx.Response.Redirect("/");
                    return;
                }
                await next();
            });
        }

        app.UseAuthorization();

        if (o.WebAssetsAssembly != null)
        {
            app.UseEmbeddedWebAssets(o.WebAssetsAssembly);
        }
        else
        {
            app.UseDefaultFiles();
            app.UseStaticFiles();
        }

        MapApi(app, o);
        app.MapFallback("/api/{**rest}", () => Results.NotFound(new { error = "Not found." }));

        if (o.WebAssetsAssembly == null)
        {
            app.MapFallbackToFile("index.html");
        }

        var generator = app.Services.GetRequiredService<GeneratorService>();
        app.Lifetime.ApplicationStopping.Register(() => generator.StopAsync().GetAwaiter().GetResult());
    }

    private static async Task SignInAsync(HttpContext ctx, string email)
    {
        var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Email, email), new Claim(ClaimTypes.Role, "Admin") },
            CookieAuthenticationDefaults.AuthenticationScheme);
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    }

    private static void MapApi(WebApplication app, TxServerOptions o)
    {
        bool desktop = o.Mode == ServerMode.Desktop;
        var clock = app.Services.GetRequiredService<CompanyClock>();
        var api = app.MapGroup("/api");
        var secured = api.MapGroup("").RequireAuthorization();
        MapProfiles(secured);

        // --- Status, setup and sign-in ---------------------------------------------------

        api.MapGet("/status", async (HttpContext ctx, AdminAccounts admins, DatabaseConnector connector) =>
        {
            bool signedIn = ctx.User.Identity?.IsAuthenticated == true;
            if (desktop)
            {
                return Results.Ok(new
                {
                    mode = "desktop",
                    needsSetup = false,
                    needsConnection = !connector.IsConnected,
                    signedIn,
                    email = (string?)null,
                    database = connector.Display,
                });
            }
            return Results.Ok(new
            {
                mode = "web",
                needsSetup = !await admins.AnyAsync(),
                needsConnection = false,
                signedIn,
                email = ctx.User.FindFirstValue(ClaimTypes.Email),
                database = connector.Display,
            });
        });

        if (!desktop)
        {
            api.MapPost("/setup", async (HttpContext ctx, AdminAccounts admins, Credentials body) =>
            {
                var error = await admins.CreateFirstAsync(body.Email ?? "", body.Password ?? "");
                if (error != null) return Results.BadRequest(new { error });
                await SignInAsync(ctx, body.Email!.Trim());
                return Results.Ok();
            });

            api.MapPost("/login", async (HttpContext ctx, AdminAccounts admins, Credentials body) =>
            {
                var email = await admins.VerifyAsync(body.Email ?? "", body.Password ?? "");
                if (email == null) return Results.BadRequest(new { error = "That email and password don't match an admin account." });
                await SignInAsync(ctx, email);
                return Results.Ok();
            });

            api.MapPost("/logout", async (HttpContext ctx) =>
            {
                await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.Ok();
            });

            secured.MapPost("/password", async (HttpContext ctx, AdminAccounts admins, PasswordChange body) =>
            {
                var error = await admins.ChangePasswordAsync(ctx.User.FindFirstValue(ClaimTypes.Email)!, body.Current ?? "", body.Next ?? "");
                return error == null ? Results.Ok() : Results.BadRequest(new { error });
            });
        }

        // --- Desktop: database connection and window behavior ---------------------------------

        if (desktop)
        {
            secured.MapGet("/connection", (DatabaseConnector connector, DesktopSettingsStore store) =>
            {
                var s = store.Load();
                var c = s.Connection ?? new ConnectionSettings();
                return Results.Ok(new
                {
                    host = c.Host,
                    port = c.Port,
                    database = c.Database,
                    schema = c.Schema,
                    username = c.Username,
                    sslMode = c.SslMode,
                    mcpRole = c.McpRole,
                    hasPassword = c.ProtectedPassword.Length > 0,
                    hasMcpPassword = c.ProtectedMcpPassword.Length > 0,
                    saved = s.Connection != null,
                    connected = connector.IsConnected,
                    display = connector.Display,
                    error = connector.Error,
                    warning = connector.Warning,
                    closeBehavior = s.CloseBehavior,
                    settingsFile = store.FilePath,
                });
            });

            secured.MapPost("/connection/test", async (DatabaseConnector connector, DesktopSettingsStore store, ConnectionForm body) =>
            {
                var (settings, password, _, error) = FromForm(store, body);
                if (error != null) return Results.BadRequest(new { error });
                return Results.Ok(await connector.TestAsync(settings!.ToConnectionString(password!), settings.Schemas));
            });

            secured.MapPut("/connection", async (DatabaseConnector connector, DesktopSettingsStore store, ConnectionForm body) =>
            {
                var (settings, password, mcpPassword, error) = FromForm(store, body);
                if (error != null) return Results.BadRequest(new { error });
                error = await connector.ConnectAsync(settings!.ToConnectionString(password!), settings.Schemas, settings.McpRole, mcpPassword);
                if (error != null) return Results.BadRequest(new { error });
                store.Update(s => s.Connection = settings);
                return Results.Ok(new { display = connector.Display, warning = connector.Warning });
            });

            secured.MapPut("/desktop/close-behavior", (DesktopSettingsStore store, CloseBehaviorChange body) =>
            {
                if (body.Value is not ("ask" or "tray" or "stop")) return Results.BadRequest(new { error = "Pick ask, tray or stop." });
                store.Update(s => s.CloseBehavior = body.Value!);
                return Results.Ok();
            });
        }

        // --- Reference info ---------------------------------------------------------------------

        secured.MapGet("/meta", async (IDb database, GeneratorSettings s, DatabaseConnector connector) =>
        {
            var locations = await database.QueryAsync("select l.code, l.name from public.locations l order by l.id");
            return Results.Ok(new
            {
                mode = desktop ? "desktop" : "web",
                locations = locations.Select(r => new { code = r[0], name = r[1] }),
                jobs = Engine.Jobs,
                dataTypes = Engine.DataTypes,
                jobAccess = Engine.Jobs.ToDictionary(j => j, j => new { dataTypes = Engine.DataTypesFor(j), allLocations = Engine.AllLocationsFor(j) }),
                defaultStaff = s.StaffCounts,
                maxRate = GeneratorService.MaxRate,
                timeZone = clock.ZoneId,
                mcp = new
                {
                    role = connector.McpRole,
                    password = connector.McpPassword,
                    host = connector.Host,
                    database = connector.Database,
                    schema = connector.Schemas.Data,
                    port = connector.Port,
                },
            });
        });

        // --- Browse --------------------------------------------------------------------------------

        secured.MapGet("/tables", async (BrowseService browse) => Results.Ok(await browse.ListAsync()));

        secured.MapGet("/tables/{name}", async (BrowseService browse, string name, int? page) =>
        {
            var result = await browse.PageAsync(name, page ?? 1);
            return result == null ? Results.NotFound(new { error = "No such table." }) : Results.Ok(result);
        });

        // --- Generator -------------------------------------------------------------------------------

        secured.MapGet("/generator", (GeneratorService g) => Results.Ok(g.GetStatus()));

        secured.MapPost("/generator/start", async (GeneratorService g) =>
        {
            var error = await g.StartAsync();
            return error == null ? Results.Ok(g.GetStatus()) : Results.BadRequest(new { error });
        });

        secured.MapPost("/generator/stop", async (GeneratorService g) =>
        {
            await g.StopAsync();
            return Results.Ok(g.GetStatus());
        });

        secured.MapPut("/generator/rate", async (GeneratorService g, RateChange body) =>
        {
            var error = await g.SetRateAsync(body.Rate);
            return error == null ? Results.Ok(g.GetStatus()) : Results.BadRequest(new { error });
        });

        // --- Seed and reset ------------------------------------------------------------------------------

        secured.MapGet("/summary", async (IDb database) =>
        {
            var r = (await database.QueryAsync(
                "select (select count(*) from public.customer_orders)::text, (select count(*) from public.inventory_receipts)::text, " +
                "(select count(*) from public.customer_invoices)::text, (select count(*) from public.customer_payments)::text, " +
                "(select count(*) from public.supplier_payments)::text, (select count(*) from public.staff_users)::text, " +
                "(select count(*) from public.customers)::text, (select count(*) from public.vendors)::text, " +
                $"{clock.LocalText("g.history_from")}, {clock.LocalText("g.sim_clock")}, g.seed_value, g.rate::text, " +
                "p.id::text, p.name, p.company_name, p.costing_method " +
                "from app.generator_state g left join app.business_profiles p on p.id = g.profile_id where g.id = 1"))[0];
            long N(int i) => long.Parse(r[i]!, CultureInfo.InvariantCulture);
            return Results.Ok(new
            {
                transactions = N(0) + N(1) + N(2) + N(3) + N(4),
                orders = N(0),
                receipts = N(1),
                invoices = N(2),
                customerPayments = N(3),
                supplierPayments = N(4),
                staff = N(5),
                customers = N(6),
                vendors = N(7),
                historyFrom = r[8],
                simClock = r[9],
                seedValue = r[10],
                rate = N(11),
                profile = r[12] == null ? null : new { id = N(12), name = r[13], companyName = r[14], costingMethod = r[15] },
            });
        });

        secured.MapPost("/seed", async (GeneratorService g, SeedRequest body) =>
        {
            var error = await g.SeedAsync(body);
            return error == null ? Results.Ok(g.GetStatus()) : Results.BadRequest(new { error });
        });

        secured.MapPost("/reset", async (GeneratorService g, ResetRequest body) =>
        {
            if (body.Confirm != "RESET") return Results.BadRequest(new { error = "Type RESET to confirm." });
            var error = await g.ResetAsync();
            return error == null ? Results.Ok(g.GetStatus()) : Results.BadRequest(new { error });
        });

        // --- Staff ----------------------------------------------------------------------------------------

        secured.MapGet("/staff", async (StaffService staff) => Results.Ok(await staff.ListAsync()));

        secured.MapPut("/staff/{id:int}", async (StaffService staff, int id, StaffUpdate body) =>
        {
            var error = await staff.UpdateAsync(id, body);
            return error == null ? Results.Ok() : Results.BadRequest(new { error });
        });
    }

    /// <summary>Validates the connection form; a blank password keeps the saved one.</summary>
    private static (ConnectionSettings? Settings, string? Password, string? McpPassword, string? Error) FromForm(DesktopSettingsStore store, ConnectionForm f)
    {
        var host = (f.Host ?? "").Trim();
        var database = (f.Database ?? "").Trim();
        var username = (f.Username ?? "").Trim();
        var schema = string.IsNullOrWhiteSpace(f.Schema) ? DbSchemas.DefaultData : f.Schema.Trim();
        var role = string.IsNullOrWhiteSpace(f.McpRole) ? "mcp_reader" : f.McpRole.Trim();
        var ssl = string.IsNullOrWhiteSpace(f.SslMode) ? "Prefer" : f.SslMode.Trim();
        if (host.Length == 0) return (null, null, null, "Enter the server host.");
        if (f.Port is < 1 or > 65535) return (null, null, null, "Enter a port from 1 to 65535.");
        if (database.Length == 0) return (null, null, null, "Enter the database name.");
        if (DbSchemas.Validate(schema) is { } schemaError) return (null, null, null, schemaError);
        if (username.Length == 0) return (null, null, null, "Enter the user name.");
        if (!SslModes.Contains(ssl)) return (null, null, null, "Pick an SSL mode.");
        if (!RoleName().IsMatch(role)) return (null, null, null, "The MCP login name must be lowercase letters, digits and underscores.");

        var saved = store.Load().Connection;
        var password = f.Password;
        if (string.IsNullOrEmpty(password) && saved != null && saved.ProtectedPassword.Length > 0)
        {
            password = store.Protector.Unprotect(saved.ProtectedPassword);
        }
        var mcpPassword = f.McpPassword;
        if (string.IsNullOrEmpty(mcpPassword) && saved != null && saved.ProtectedMcpPassword.Length > 0)
        {
            mcpPassword = store.Protector.Unprotect(saved.ProtectedMcpPassword);
        }

        var settings = new ConnectionSettings
        {
            Host = host,
            Port = f.Port,
            Database = database,
            Schema = schema,
            Username = username,
            SslMode = ssl,
            McpRole = role,
            ProtectedPassword = string.IsNullOrEmpty(password) ? "" : store.Protector.Protect(password),
            ProtectedMcpPassword = string.IsNullOrEmpty(mcpPassword) ? "" : store.Protector.Protect(mcpPassword),
        };
        return (settings, password ?? "", string.IsNullOrEmpty(mcpPassword) ? null : mcpPassword, null);
    }
}

public sealed record Credentials(string? Email, string? Password);

public sealed record PasswordChange(string? Current, string? Next);

public sealed record RateChange(int Rate);

public sealed record ResetRequest(string? Confirm);

public sealed record CloseBehaviorChange(string? Value);

public sealed record ConnectionForm(string? Host, int Port, string? Database, string? Schema, string? Username, string? Password, string? SslMode, string? McpRole, string? McpPassword);
