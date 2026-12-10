namespace Tx.Core.Data;

/// <summary>Named SQL parameters. Use @name in SQL; pass strings, ints, longs, decimals or bools,
/// and cast in SQL where a type is needed (e.g. @at::timestamptz).</summary>
public sealed class Args : Dictionary<string, object?>
{
}

/// <summary>
/// The only way the app talks to PostgreSQL. Every query returns its columns as text
/// (select col::text or a to_char expression), so all implementations behave the same.
/// </summary>
public interface IDb
{
    Task ExecuteAsync(string sql, Args? args = null, CancellationToken ct = default);

    Task<List<string?[]>> QueryAsync(string sql, Args? args = null, CancellationToken ct = default);

    /// <summary>Runs all steps in one transaction.</summary>
    Task RunBatchAsync(SqlBatch batch, CancellationToken ct = default);
}

/// <summary>A list of statements and COPY loads that run together in one transaction.</summary>
public sealed class SqlBatch
{
    public abstract record Step;

    public sealed record Exec(string Sql, Args? Args) : Step;

    public sealed record Copy(string Table, string[] Columns, List<string?[]> Rows) : Step;

    public List<Step> Steps { get; } = new();

    public bool IsEmpty => Steps.Count == 0;

    public SqlBatch Add(string sql, Args? args = null)
    {
        Steps.Add(new Exec(sql, args));
        return this;
    }

    public SqlBatch AddCopy(string table, string[] columns, List<string?[]> rows)
    {
        if (rows.Count > 0)
        {
            Steps.Add(new Copy(table, columns, rows));
        }
        return this;
    }
}

public static class DbExtensions
{
    public static async Task<string?> ScalarAsync(this IDb db, string sql, Args? args = null, CancellationToken ct = default)
    {
        var rows = await db.QueryAsync(sql, args, ct);
        return rows.Count == 0 ? null : rows[0][0];
    }

    public static async Task<long> LongAsync(this IDb db, string sql, Args? args = null, CancellationToken ct = default)
    {
        var s = await db.ScalarAsync(sql, args, ct);
        return s == null ? 0 : long.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    }
}
