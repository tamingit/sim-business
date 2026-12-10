using System.Globalization;
using Tx.Core;
using Tx.Core.Data;

namespace Tx.Server;

public sealed record TableInfoDto(string Name, string Area, long Rows, string? Comment);

public sealed record ColumnDto(string Name, string Type, string? Comment);

public sealed record TablePageDto(string Name, string Area, string? Comment, long TotalRows, bool RowsEstimated, int Page, int PageSize,
    IReadOnlyList<ColumnDto> Columns, IReadOnlyList<string?[]> Rows);

/// <summary>Read-only browsing of the sample-data tables, newest rows first, 50 per page.</summary>
public sealed class BrowseService
{
    public const int PageSize = 50;

    private static readonly Dictionary<string, string> Areas = new()
    {
        ["locations"] = "Inventory",
        ["products"] = "Inventory",
        ["product_price_history"] = "Inventory",
        ["stock_levels"] = "Inventory",
        ["inventory_receipts"] = "Inventory",
        ["receipt_lines"] = "Inventory",
        ["customer_orders"] = "Invoicing",
        ["order_lines"] = "Invoicing",
        ["customer_invoices"] = "Invoicing",
        ["order_line_costs"] = "Invoicing",
        ["company"] = "System",
        ["customers"] = "Customer payments",
        ["customer_payments"] = "Customer payments",
        ["customer_payment_lines"] = "Customer payments",
        ["vendors"] = "Vendor payments",
        ["supplier_payments"] = "Vendor payments",
        ["supplier_payment_lines"] = "Vendor payments",
        ["staff_users"] = "Staff",
        ["staff_user_locations"] = "Staff",
        ["staff_user_data_types"] = "Staff",
        ["change_log"] = "System",
    };

    private static readonly HashSet<string> HiddenColumns = new() { "password_hash" };

    private readonly IDb _db;
    private readonly CompanyClock _clock;
    private readonly DatabaseConnector _connector;

    public BrowseService(IDb db, CompanyClock clock, DatabaseConnector connector)
    {
        _db = db;
        _clock = clock;
        _connector = connector;
    }

    /// <summary>The connected database's sample-data schema (public.x in the SQL below is pointed there by SchemaDb).</summary>
    private Args WithSchema(Args? args = null)
    {
        args ??= new Args();
        args["schema"] = _connector.Schemas.Data;
        return args;
    }

    private static string AreaOf(string table) => Areas.TryGetValue(table, out var a) ? a : "Other";

    public async Task<List<TableInfoDto>> ListAsync()
    {
        var rows = await _db.QueryAsync(
            "select c.relname, greatest(coalesce(s.n_live_tup, 0), c.reltuples::bigint, 0)::text, obj_description(c.oid, 'pg_class') " +
            "from pg_class c join pg_namespace n on n.oid = c.relnamespace " +
            "left join pg_stat_user_tables s on s.relid = c.oid " +
            "where n.nspname = @schema and c.relkind = 'r' order by c.relname", WithSchema());
        return rows.Select(r => new TableInfoDto(r[0]!, AreaOf(r[0]!), long.Parse(r[1]!, CultureInfo.InvariantCulture), r[2])).ToList();
    }

    public async Task<TablePageDto?> PageAsync(string table, int page)
    {
        var info = (await ListAsync()).FirstOrDefault(t => t.Name == table);
        if (info == null) return null;
        page = Math.Max(1, page);

        var columns = (await _db.QueryAsync(
            "select a.attname, format_type(a.atttypid, a.atttypmod), col_description(a.attrelid, a.attnum) " +
            "from pg_attribute a where a.attrelid = (quote_ident(@schema) || '.' || quote_ident(@t))::regclass and a.attnum > 0 and not a.attisdropped " +
            "order by a.attnum", WithSchema(new Args { ["t"] = table })))
            .Where(r => !HiddenColumns.Contains(r[0]!))
            .Select(r => new ColumnDto(r[0]!, r[1]!, r[2]))
            .ToList();

        var keys = (await _db.QueryAsync(
            "select a.attname from pg_index i join pg_attribute a on a.attrelid = i.indrelid and a.attnum = any(i.indkey) " +
            "where i.indrelid = (quote_ident(@schema) || '.' || quote_ident(@t))::regclass and i.indisprimary order by array_position(i.indkey, a.attnum)",
            WithSchema(new Args { ["t"] = table }))).Select(r => r[0]!).ToList();

        // Exact counts are cheap for small tables; very large ones use the planner's estimate.
        long total = info.Rows;
        bool estimated = true;
        if (info.Rows < 2_000_000)
        {
            total = await _db.LongAsync($"select count(*)::text from public.{Q(table)}");
            estimated = false;
        }

        var select = string.Join(", ", columns.Select(c => c.Type.StartsWith("timestamp", StringComparison.Ordinal)
            ? _clock.LocalText("x." + Q(c.Name))
            : $"x.{Q(c.Name)}::text"));
        var order = keys.Count > 0 ? string.Join(", ", keys.Select(k => $"x.{Q(k)} desc")) : "1";
        var rows = await _db.QueryAsync(
            $"select {select} from public.{Q(table)} x order by {order} limit {PageSize} offset {(page - 1) * PageSize}");

        return new TablePageDto(table, info.Area, info.Comment, total, estimated, page, PageSize, columns, rows);
    }

    private static string Q(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}
