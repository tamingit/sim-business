using System.Globalization;
using Npgsql;
using Tx.Core.Data;

namespace Tx.Data.Npgsql;

/// <summary>IDb over Npgsql. Every query selects text columns, so values come back as strings.</summary>
public sealed class NpgsqlDb : IDb, IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;

    public NpgsqlDb(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async Task ExecuteAsync(string sql, Args? args = null, CancellationToken ct = default)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = Command(conn, null, sql, args);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<string?[]>> QueryAsync(string sql, Args? args = null, CancellationToken ct = default)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = Command(conn, null, sql, args);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<string?[]>();
        while (await reader.ReadAsync(ct))
        {
            var row = new string?[reader.FieldCount];
            for (int i = 0; i < reader.FieldCount; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
            }
            rows.Add(row);
        }
        return rows;
    }

    public async Task RunBatchAsync(SqlBatch batch, CancellationToken ct = default)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var step in batch.Steps)
        {
            switch (step)
            {
                case SqlBatch.Exec e:
                {
                    await using var cmd = Command(conn, tx, e.Sql, e.Args);
                    await cmd.ExecuteNonQueryAsync(ct);
                    break;
                }
                case SqlBatch.Copy c:
                {
                    var copySql = $"COPY {c.Table} ({string.Join(", ", c.Columns)}) FROM STDIN";
                    await using (var writer = await conn.BeginTextImportAsync(copySql, ct))
                    {
                        foreach (var row in c.Rows)
                        {
                            await writer.WriteAsync(CopyText.Line(row));
                        }
                    }
                    break;
                }
            }
        }
        await tx.CommitAsync(ct);
    }

    private static NpgsqlCommand Command(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, Args? args)
    {
        var cmd = new NpgsqlCommand(sql, conn, tx);
        if (args != null)
        {
            foreach (var (name, value) in args)
            {
                cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }
        }
        return cmd;
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();
}
