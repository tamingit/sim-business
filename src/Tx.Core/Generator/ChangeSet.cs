using Tx.Core.Data;
using static Tx.Core.Data.CopyText;

namespace Tx.Core.Generator;

/// <summary>
/// Everything the engine changed since the last flush. ToBatch turns it into one transaction:
/// inserts (COPY) in foreign-key order, then updates through temp tables, then the change log.
/// </summary>
internal sealed class ChangeSet
{
    public readonly List<string?[]> StaffUsers = new();
    public readonly List<string?[]> StaffLocations = new();
    public readonly List<string?[]> StaffDataTypes = new();
    public readonly List<string?[]> Customers = new();
    public readonly List<string?[]> Vendors = new();
    public readonly List<string?[]> ReceiptLines = new();
    public readonly List<string?[]> OrderLines = new();
    public readonly List<string?[]> CustomerPayments = new();
    public readonly List<string?[]> CustomerPaymentLines = new();
    public readonly List<string?[]> SupplierPayments = new();
    public readonly List<string?[]> SupplierPaymentLines = new();
    public readonly List<string?[]> PriceHistory = new();
    public readonly List<string?[]> ChangeLog = new();

    /// <summary>FIFO and LIFO: (order_id, line_no, receipt_id, receipt_line_no, quantity, unit_cost) for shipped lines.</summary>
    public readonly List<string?[]> OrderLineCosts = new();

    /// <summary>(order_id, line_no, unit_cost, cost) for lines that shipped.</summary>
    public readonly List<string?[]> LineCosts = new();

    /// <summary>Cost layers whose remaining quantity changed.</summary>
    public readonly HashSet<CostLayer> Layers = new();

    public readonly HashSet<OrderInfo> Orders = new();
    public readonly HashSet<Doc> Invoices = new();
    public readonly HashSet<Doc> Receipts = new();
    public readonly List<(short Loc, int Product, StockCell Cell)> Stock = new();
    public readonly HashSet<ProductInfo> Products = new();

    public bool HasChanges =>
        StaffUsers.Count > 0 || Customers.Count > 0 || Vendors.Count > 0 || ReceiptLines.Count > 0 ||
        OrderLines.Count > 0 || CustomerPayments.Count > 0 || SupplierPayments.Count > 0 || PriceHistory.Count > 0 ||
        ChangeLog.Count > 0 || Orders.Count > 0 || Invoices.Count > 0 || Receipts.Count > 0 || Stock.Count > 0 || Products.Count > 0 ||
        OrderLineCosts.Count > 0 || LineCosts.Count > 0 || Layers.Count > 0;

    public SqlBatch ToBatch(CompanyClock clock, DateTime simClock)
    {
        string? Ts(DateTime? t) => t.HasValue ? clock.Ts(t.Value) : null;
        string? N(int? v) => v.HasValue ? Num(v.Value) : null;

        var b = new SqlBatch();

        if (StaffUsers.Count > 0)
        {
            b.Add("create temp table tmp_staff (id int, name text, email text, job text, password text, created_at timestamptz) on commit drop");
            b.AddCopy("tmp_staff", new[] { "id", "name", "email", "job", "password", "created_at" }, StaffUsers);
            b.Add("insert into public.staff_users (id, name, email, job, password, password_hash, created_at) " +
                  "select id, name, email, job, password, crypt(password, gen_salt('bf', 8)), created_at from tmp_staff order by id");
            b.AddCopy("public.staff_user_locations", new[] { "user_id", "location_id" }, StaffLocations);
            b.AddCopy("public.staff_user_data_types", new[] { "user_id", "data_type" }, StaffDataTypes);
        }

        b.AddCopy("public.customers", new[] { "id", "name", "terms", "terms_days", "payment_habit", "created_at" }, Customers);
        b.AddCopy("public.vendors", new[] { "id", "name", "terms", "terms_days", "payment_habit", "created_at" }, Vendors);

        var newReceipts = Receipts.Where(d => d.IsNew).OrderBy(d => d.Id).Select(d => new[]
        {
            Num(d.Id), Num(d.Loc), Num(d.PartyId), clock.Ts(d.Date), Num(d.ByUser), Dec(d.Total), Date(d.Due), Dec(d.Paid), d.Status, Bool(d.LeftOut),
        }).ToList<string?[]>();
        b.AddCopy("public.inventory_receipts",
            new[] { "id", "location_id", "vendor_id", "received_at", "received_by", "total", "due_date", "amount_paid", "payment_status", "left_out_of_payment" },
            newReceipts);
        b.AddCopy("public.receipt_lines", new[] { "receipt_id", "line_no", "product_id", "quantity", "unit_cost", "qty_remaining" }, ReceiptLines);

        var newOrders = Orders.Where(o => o.IsNew).OrderBy(o => o.Id).Select(o => new[]
        {
            Num(o.Id), Num(o.Loc), Num(o.CustomerId), clock.Ts(o.OrderedAt), Num(o.EnteredBy), Dec(o.Total), o.Status,
            Ts(o.ShippedAt), N(o.ShippedBy), Ts(o.CanceledAt), N(o.CanceledBy),
        }).ToList();
        b.AddCopy("public.customer_orders",
            new[] { "id", "location_id", "customer_id", "ordered_at", "entered_by", "total", "status", "shipped_at", "shipped_by", "canceled_at", "canceled_by" },
            newOrders);
        b.AddCopy("public.order_lines", new[] { "order_id", "line_no", "product_id", "quantity", "unit_price" }, OrderLines);
        b.AddCopy("public.order_line_costs", new[] { "order_id", "line_no", "receipt_id", "receipt_line_no", "quantity", "unit_cost" }, OrderLineCosts);

        var newInvoices = Invoices.Where(d => d.IsNew).OrderBy(d => d.Id).Select(d => new[]
        {
            Num(d.Id), Num(d.OrderId), Num(d.PartyId), Num(d.Loc), clock.Ts(d.Date), Num(d.ByUser), Dec(d.Total), Date(d.Due), Dec(d.Paid), d.Status, Bool(d.LeftOut),
        }).ToList<string?[]>();
        b.AddCopy("public.customer_invoices",
            new[] { "id", "order_id", "customer_id", "location_id", "invoice_date", "invoiced_by", "total", "due_date", "amount_paid", "payment_status", "left_out_of_payment" },
            newInvoices);

        b.AddCopy("public.customer_payments", new[] { "id", "customer_id", "received_at", "posted_by", "amount" }, CustomerPayments);
        b.AddCopy("public.customer_payment_lines", new[] { "payment_id", "invoice_id", "amount" }, CustomerPaymentLines);
        b.AddCopy("public.supplier_payments", new[] { "id", "vendor_id", "paid_at", "paid_by", "amount" }, SupplierPayments);
        b.AddCopy("public.supplier_payment_lines", new[] { "payment_id", "receipt_id", "amount" }, SupplierPaymentLines);
        b.AddCopy("public.product_price_history", new[] { "id", "product_id", "changed_at", "field", "old_value", "new_value", "change_pct" }, PriceHistory);

        // Updates to rows written in earlier flushes.
        var updOrders = Orders.Where(o => !o.IsNew).Select(o => new[]
        {
            Num(o.Id), o.Status, Ts(o.ShippedAt), N(o.ShippedBy), Ts(o.CanceledAt), N(o.CanceledBy),
        }).ToList();
        if (updOrders.Count > 0)
        {
            b.Add("create temp table tmp_orders (id bigint, status text, shipped_at timestamptz, shipped_by int, canceled_at timestamptz, canceled_by int) on commit drop");
            b.AddCopy("tmp_orders", new[] { "id", "status", "shipped_at", "shipped_by", "canceled_at", "canceled_by" }, updOrders);
            b.Add("update public.customer_orders o set status = t.status, shipped_at = t.shipped_at, shipped_by = t.shipped_by, " +
                  "canceled_at = t.canceled_at, canceled_by = t.canceled_by from tmp_orders t where o.id = t.id");
        }

        AddDocUpdates(b, Invoices, "tmp_invoices", "public.customer_invoices");
        AddDocUpdates(b, Receipts, "tmp_receipts", "public.inventory_receipts");

        if (LineCosts.Count > 0)
        {
            b.Add("create temp table tmp_line_costs (order_id bigint, line_no smallint, unit_cost numeric, cost numeric) on commit drop");
            b.AddCopy("tmp_line_costs", new[] { "order_id", "line_no", "unit_cost", "cost" }, LineCosts);
            b.Add("update public.order_lines l set unit_cost = t.unit_cost, cost = t.cost from tmp_line_costs t " +
                  "where l.order_id = t.order_id and l.line_no = t.line_no");
        }

        if (Layers.Count > 0)
        {
            var rows = Layers.Select(l => new[] { Num(l.ReceiptId), Num(l.LineNo), Num(l.Remaining) }).ToList<string?[]>();
            b.Add("create temp table tmp_layers (receipt_id bigint, line_no smallint, qty_remaining int) on commit drop");
            b.AddCopy("tmp_layers", new[] { "receipt_id", "line_no", "qty_remaining" }, rows);
            b.Add("update public.receipt_lines l set qty_remaining = t.qty_remaining from tmp_layers t " +
                  "where l.receipt_id = t.receipt_id and l.line_no = t.line_no");
        }

        if (Stock.Count > 0)
        {
            var rows = Stock.Select(s => new[] { Num(s.Loc), Num(s.Product), Num(s.Cell.OnHand), Num(s.Cell.Reserved), Dec(s.Cell.Value) }).ToList<string?[]>();
            b.Add("create temp table tmp_stock (location_id smallint, product_id int, on_hand int, reserved int, inventory_value numeric) on commit drop");
            b.AddCopy("tmp_stock", new[] { "location_id", "product_id", "on_hand", "reserved", "inventory_value" }, rows);
            b.Add("update public.stock_levels s set on_hand = t.on_hand, reserved = t.reserved, inventory_value = t.inventory_value from tmp_stock t " +
                  "where s.location_id = t.location_id and s.product_id = t.product_id");
        }

        if (Products.Count > 0)
        {
            var rows = Products.Select(p => new[] { Num(p.Id), Dec(p.ListCost), Dec(p.ListPrice) }).ToList<string?[]>();
            b.Add("create temp table tmp_products (id int, list_cost numeric, list_price numeric) on commit drop");
            b.AddCopy("tmp_products", new[] { "id", "list_cost", "list_price" }, rows);
            b.Add("update public.products p set list_cost = t.list_cost, list_price = t.list_price from tmp_products t where p.id = t.id");
        }

        b.AddCopy("public.change_log", new[] { "changed_at", "table_name", "record_id", "action", "detail" }, ChangeLog);

        b.Add("update app.generator_state set sim_clock = @clock::timestamptz where id = 1", new Args { ["clock"] = clock.Ts(simClock) });
        return b;
    }

    private static void AddDocUpdates(SqlBatch b, HashSet<Doc> docs, string temp, string table)
    {
        var rows = docs.Where(d => !d.IsNew).Select(d => new[] { Num(d.Id), Dec(d.Paid), d.Status, Bool(d.LeftOut) }).ToList<string?[]>();
        if (rows.Count == 0) return;
        b.Add($"create temp table {temp} (id bigint, amount_paid numeric, payment_status text, left_out_of_payment boolean) on commit drop");
        b.AddCopy(temp, new[] { "id", "amount_paid", "payment_status", "left_out_of_payment" }, rows);
        b.Add($"update {table} x set amount_paid = t.amount_paid, payment_status = t.payment_status, " +
              $"left_out_of_payment = t.left_out_of_payment from {temp} t where x.id = t.id");
    }

    /// <summary>Call after the batch committed.</summary>
    public void Committed()
    {
        foreach (var o in Orders) o.IsNew = false;
        foreach (var d in Invoices) d.IsNew = false;
        foreach (var d in Receipts) d.IsNew = false;
        foreach (var s in Stock) s.Cell.Dirty = false;
        foreach (var p in Products) p.Dirty = false;
        foreach (var l in Layers) l.Dirty = false;
        OrderLineCosts.Clear();
        LineCosts.Clear();
        Layers.Clear();

        StaffUsers.Clear();
        StaffLocations.Clear();
        StaffDataTypes.Clear();
        Customers.Clear();
        Vendors.Clear();
        ReceiptLines.Clear();
        OrderLines.Clear();
        CustomerPayments.Clear();
        CustomerPaymentLines.Clear();
        SupplierPayments.Clear();
        SupplierPaymentLines.Clear();
        PriceHistory.Clear();
        ChangeLog.Clear();
        Orders.Clear();
        Invoices.Clear();
        Receipts.Clear();
        Stock.Clear();
        Products.Clear();
    }
}
