using System.Diagnostics;
using Tx.Core;
using Tx.Core.Data;
using Tx.Core.Generator;
using Tx.Data.Psql;

// Usage: Tx.DevCheck [--schema=<name>] [--costing=<method>] <connection string> <days of history> [seed] [extra days after reload]
//        Tx.DevCheck --emit-docs <folder>   writes generator-settings.example.json and mcp-reader.sql
// --schema puts the sample data in <name> and the app's own tables in <name>_app (default: public and app).
// --costing is Moving average (default), FIFO or LIFO; the data is seeded with a "DevCheck <method>" business profile.
string? Option(string name)
{
    var arg = args.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.Ordinal));
    if (arg == null) return null;
    args = args.Where(a => a != arg).ToArray();
    return arg[(name.Length + 1)..];
}
var schemas = DbSchemas.For(Option("--schema"));
var costing = Costing.Parse(Option("--costing") ?? Costing.MovingAverageName);

if (args.Length == 2 && args[0] == "--emit-docs")
{
    File.WriteAllText(Path.Combine(args[1], "generator-settings.example.json"), new GeneratorSettings().ToJson() + "\n");
    File.WriteAllText(Path.Combine(args[1], "mcp-reader.sql"),
        "-- Creates the read-only login MCP servers use. The app runs this at startup when Mcp__ReaderPassword is set;\n" +
        "-- run it yourself (as the database owner) if the app's database user can't create roles.\n" +
        "-- Change the password first.\n\n" + McpAccess.BuildSql("mcp_reader", "change-me") + "\n");
    Console.WriteLine("docs written");
    return;
}
var cs = args.Length > 0 ? args[0] : "Host=localhost;Port=5432;Database=sim_business;Username=tx_app;Password=tx-dev";
int days = args.Length > 1 ? int.Parse(args[1]) : 14;
string seed = args.Length > 2 ? args[2] : "devcheck";
int extraDays = args.Length > 3 ? int.Parse(args[3]) : 3;

var db = SchemaDb.Wrap(new PsqlDb(cs), schemas);
var settings = new GeneratorSettings();
var clock = new CompanyClock(settings.TimeZone);

Console.WriteLine($"schemas: {schemas.Data}, {schemas.App}");
Console.WriteLine("migrations: " + string.Join(", ", await Migrator.MigrateAsync(db, schemas)));
await McpAccess.EnsureAsync(db, "mcp_reader", "mcp-dev");
await EngineStore.ResetAsync(db);

var profileName = "DevCheck " + Costing.Name(costing);
var profile = (await ProfileStore.ListAsync(db)).FirstOrDefault(p => p.Name == profileName);
if (profile == null)
{
    profile = new BusinessProfile { Name = profileName, CompanyName = "DevCheck Supply", Costing = costing, Settings = settings };
    await ProfileStore.CreateAsync(db, profile);
}
Console.WriteLine($"profile: {profile.Name} ({Costing.Name(profile.Costing)})");

var end = new DateTime(2026, 12, 9, 12, 0, 0);
var start = end.AddDays(-days);
var sw = Stopwatch.StartNew();

var engine = await EngineStore.LoadAsync(db, profile, clock);
engine.BeginSeed(seed, start, 10, settings.StaffCounts);
await EngineStore.SaveSeedStartAsync(db, engine, start, profile);
int flushes = 0;
while (engine.SimClock < end)
{
    var next = engine.SimClock.Date.AddHours(engine.SimClock.Hour + 1);
    if (next > end) next = end;
    engine.AdvanceTo(next);
    if (engine.HasPendingChanges)
    {
        await EngineStore.FlushAsync(db, engine);
        flushes++;
    }
}
Console.WriteLine($"seeded {days} days in {sw.Elapsed.TotalSeconds:0.0}s with {flushes} flushes");
foreach (var (k, v) in engine.Feed.Snapshot().Counts.OrderBy(k => k.Key)) Console.WriteLine($"  {k}: {v}");

// Reload from the database and continue, like a restart followed by catch-up.
sw.Restart();
var reloaded = await EngineStore.LoadAsync(db, (await ProfileStore.ActiveAsync(db))!, clock);
Console.WriteLine($"reloaded at {reloaded.SimClock:yyyy-MM-dd HH:mm} with {reloaded.StaffCount} staff in {sw.Elapsed.TotalSeconds:0.0}s");
var end2 = end.AddDays(extraDays);
while (reloaded.SimClock < end2)
{
    var next = reloaded.SimClock.Date.AddHours(reloaded.SimClock.Hour + 1);
    if (next > end2) next = end2;
    reloaded.AdvanceTo(next);
    if (reloaded.HasPendingChanges) await EngineStore.FlushAsync(db, reloaded);
}
Console.WriteLine($"continued {extraDays} more days");
foreach (var (k, v) in reloaded.Feed.Snapshot().Counts.OrderBy(k => k.Key)) Console.WriteLine($"  {k}: {v}");
