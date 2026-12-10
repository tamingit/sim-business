using System.Reflection;

namespace Tx.Core.Data;

/// <summary>Applies the embedded Schema/NNN_*.sql files in order, once each.</summary>
public static class Migrator
{
    /// <summary>
    /// Pass the same schemas the driver was wrapped for (see <see cref="SchemaDb"/>). For a custom schema this also
    /// creates it, and if it has no tables (it was dropped, or dropped and recreated) it drops the matching
    /// _app schema too, so the app sets everything up again instead of trusting stale migration records.
    /// </summary>
    public static async Task<List<string>> MigrateAsync(IDb db, DbSchemas? schemas = null, CancellationToken ct = default)
    {
        schemas ??= DbSchemas.Default;
        if (!schemas.IsDefault)
        {
            var r = (await db.QueryAsync(
                "select (select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace " +
                "where n.nspname = @data and c.relkind in ('r', 'p'))::text, " +
                "exists (select 1 from pg_namespace where nspname = @app)::text",
                new Args { ["data"] = schemas.Data, ["app"] = schemas.App }, ct))[0];
            var batch = new SqlBatch().Add($"create schema if not exists {schemas.DataSql}");
            if (r[0] == "0" && r[1] == "true") batch.Add($"drop schema {schemas.AppSql} cascade");
            await db.RunBatchAsync(batch, ct);
        }

        await db.ExecuteAsync(
            "create schema if not exists app; " +
            "create table if not exists app.schema_migrations (version text primary key, applied_at timestamptz not null default now())",
            null, ct);

        var applied = (await db.QueryAsync("select version from app.schema_migrations", null, ct))
            .Select(r => r[0]!)
            .ToHashSet();

        var asm = typeof(Migrator).Assembly;
        var scripts = asm.GetManifestResourceNames()
            .Where(n => n.StartsWith("Schema.", StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var done = new List<string>();
        foreach (var name in scripts)
        {
            var version = name["Schema.".Length..^".sql".Length];
            if (applied.Contains(version))
            {
                continue;
            }
            var sql = Read(asm, name);
            var batch = new SqlBatch()
                .Add(sql)
                .Add("insert into app.schema_migrations (version) values (@v)", new Args { ["v"] = version });
            await db.RunBatchAsync(batch, ct);
            done.Add(version);
        }
        return done;
    }

    private static string Read(Assembly asm, string name)
    {
        using var stream = asm.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded schema script {name}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
