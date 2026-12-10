using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Tx.Core.Data;

namespace Tx.Data.Psql;

/// <summary>
/// IDb over the psql command-line client, for development and tests where the Npgsql
/// package isn't available. Parameters are inlined as quoted literals; queries come back
/// through COPY ... TO STDOUT (FORMAT csv). Slow, but exercises the same SQL as production.
/// </summary>
public sealed partial class PsqlDb : IDb
{
    private readonly Dictionary<string, string> _env = new();
    private readonly SemaphoreSlim _gate = new(4);

    public PsqlDb(string connectionString)
    {
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            var value = kv[1].Trim();
            switch (kv[0].Trim().ToLowerInvariant())
            {
                case "host": case "server": _env["PGHOST"] = value; break;
                case "port": _env["PGPORT"] = value; break;
                case "database": case "db": _env["PGDATABASE"] = value; break;
                case "username": case "user id": case "user": _env["PGUSER"] = value; break;
                case "password": _env["PGPASSWORD"] = value; break;
            }
        }
    }

    public async Task ExecuteAsync(string sql, Args? args = null, CancellationToken ct = default)
        => await RunAsync(Inline(sql, args) + ";\n", ct);

    public async Task<List<string?[]>> QueryAsync(string sql, Args? args = null, CancellationToken ct = default)
    {
        var output = await RunAsync($"copy ({Inline(sql, args)}) to stdout with (format csv);\n", ct);
        return ParseCsv(output);
    }

    public async Task RunBatchAsync(SqlBatch batch, CancellationToken ct = default)
    {
        var sb = new StringBuilder("begin;\n");
        foreach (var step in batch.Steps)
        {
            switch (step)
            {
                case SqlBatch.Exec e:
                    sb.Append(Inline(e.Sql, e.Args)).Append(";\n");
                    break;
                case SqlBatch.Copy c:
                    sb.Append($"copy {c.Table} ({string.Join(", ", c.Columns)}) from stdin;\n");
                    foreach (var row in c.Rows) sb.Append(CopyText.Line(row));
                    sb.Append("\\.\n");
                    break;
            }
        }
        sb.Append("commit;\n");
        await RunAsync(sb.ToString(), ct);
    }

    [GeneratedRegex(@"(?<![:@\w])@([A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex ParamRegex();

    private static string Inline(string sql, Args? args)
    {
        if (args == null || args.Count == 0) return sql;
        return ParamRegex().Replace(sql, m =>
        {
            var name = m.Groups[1].Value;
            if (!args.TryGetValue(name, out var v)) throw new ArgumentException($"Missing parameter @{name}");
            return Literal(v);
        });
    }

    private static string Literal(object? v) => v switch
    {
        null => "null",
        string s => "'" + s.Replace("'", "''") + "'",
        bool b => b ? "true" : "false",
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        short sh => sh.ToString(CultureInfo.InvariantCulture),
        decimal d => d.ToString(CultureInfo.InvariantCulture),
        double db => db.ToString("R", CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"Unsupported parameter type {v.GetType().Name}"),
    };

    private async Task<string> RunAsync(string script, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var psi = new ProcessStartInfo("psql", "-X -q -v ON_ERROR_STOP=1 -f -")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var (k, v) in _env) psi.Environment[k] = v;
            psi.Environment["PGCLIENTENCODING"] = "UTF8";
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start psql.");
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            var stderr = p.StandardError.ReadToEndAsync(ct);
            await p.StandardInput.WriteAsync(script);
            p.StandardInput.Close();
            await p.WaitForExitAsync(ct);
            var err = await stderr;
            if (p.ExitCode != 0)
            {
                throw new InvalidOperationException("psql failed: " + err.Trim());
            }
            return await stdout;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Parses PostgreSQL CSV output; an unquoted empty field is NULL, a quoted one is an empty string.</summary>
    private static List<string?[]> ParseCsv(string text)
    {
        var rows = new List<string?[]>();
        var row = new List<string?>();
        var field = new StringBuilder();
        bool quoted = false, wasQuoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(ch);
                continue;
            }
            switch (ch)
            {
                case '"':
                    quoted = true;
                    wasQuoted = true;
                    break;
                case ',':
                    row.Add(EndField(field, wasQuoted));
                    wasQuoted = false;
                    break;
                case '\n':
                    row.Add(EndField(field, wasQuoted));
                    wasQuoted = false;
                    rows.Add(row.ToArray());
                    row.Clear();
                    break;
                case '\r':
                    break;
                default:
                    field.Append(ch);
                    break;
            }
        }
        if (field.Length > 0 || row.Count > 0 || wasQuoted)
        {
            row.Add(EndField(field, wasQuoted));
            rows.Add(row.ToArray());
        }
        return rows;
    }

    private static string? EndField(StringBuilder field, bool wasQuoted)
    {
        var s = field.ToString();
        field.Clear();
        return s.Length == 0 && !wasQuoted ? null : s;
    }
}
