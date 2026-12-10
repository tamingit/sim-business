using System.Text.RegularExpressions;

namespace Tx.Core.Data;

/// <summary>
/// Points the app's SQL at a custom schema. All SQL in the app names its tables as public.x (sample data)
/// or app.x (internals); this wraps a driver and rewrites those prefixes, and "schema public" / "schema app",
/// to the chosen schemas. With the default schemas it passes everything through unchanged.
/// </summary>
public sealed partial class SchemaDb : IDb, IAsyncDisposable
{
    private readonly IDb _inner;

    private SchemaDb(IDb inner, DbSchemas schemas)
    {
        _inner = inner;
        Schemas = schemas;
    }

    public DbSchemas Schemas { get; }

    /// <summary>Wraps a driver for these schemas (returns it as is for the default schemas).</summary>
    public static IDb Wrap(IDb inner, DbSchemas schemas) => schemas.IsDefault ? inner : new SchemaDb(inner, schemas);

    // public.x / app.x, not when part of a longer name (x.public.y, my_app.y) and not "public. " in prose.
    [GeneratedRegex("""(?<![\w."])(public|app)\.(?=[A-Za-z_"])""")]
    private static partial Regex Qualified();

    // create schema [if not exists] app, comment on schema public, grant ... on schema public, in schema public
    [GeneratedRegex("""(?<=\bschema\s+(?:if\s+not\s+exists\s+)?)(public|app)\b(?![.\w])""", RegexOptions.IgnoreCase)]
    private static partial Regex SchemaClause();

    public string Rewrite(string sql)
    {
        sql = SchemaClause().Replace(sql, m => Name(m.Groups[1].Value));
        return Qualified().Replace(sql, m => Name(m.Groups[1].Value) + ".");
    }

    private string Name(string which) => which == DbSchemas.DefaultData ? Schemas.DataSql : Schemas.AppSql;

    public Task ExecuteAsync(string sql, Args? args = null, CancellationToken ct = default)
        => _inner.ExecuteAsync(Rewrite(sql), args, ct);

    public Task<List<string?[]>> QueryAsync(string sql, Args? args = null, CancellationToken ct = default)
        => _inner.QueryAsync(Rewrite(sql), args, ct);

    public Task RunBatchAsync(SqlBatch batch, CancellationToken ct = default)
    {
        var rewritten = new SqlBatch();
        foreach (var step in batch.Steps)
        {
            rewritten.Steps.Add(step switch
            {
                SqlBatch.Exec e => e with { Sql = Rewrite(e.Sql) },
                SqlBatch.Copy c => c with { Table = Rewrite(c.Table) },
                _ => step,
            });
        }
        return _inner.RunBatchAsync(rewritten, ct);
    }

    public ValueTask DisposeAsync() => _inner is IAsyncDisposable d ? d.DisposeAsync() : ValueTask.CompletedTask;
}
