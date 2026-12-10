using System.Globalization;
using Tx.Core.Data;

namespace Tx.Core.Generator;

/// <summary>Loads the engine's working state from PostgreSQL and writes its changes back.</summary>
public static class EngineStore
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static int I(string? s) => int.Parse(s!, Inv);

    private static long L(string? s) => long.Parse(s!, Inv);

    private static decimal D(string? s) => decimal.Parse(s!, Inv);

    /// <summary>Loads the engine for the profile's settings and costing method.</summary>
    public static Task<Engine> LoadAsync(IDb db, BusinessProfile profile, CompanyClock clock, CancellationToken ct = default)
        => LoadAsync(db, profile.Settings, profile.Costing, clock, ct);

    public static async Task<Engine> LoadAsync(IDb db, GeneratorSettings settings, CostingMethod costing, CompanyClock clock, CancellationToken ct = default)
    {
        var e = new Engine(settings, clock) { CostingMethod = costing };

        var locations = await db.QueryAsync("select l.id::text, l.code from public.locations l order by l.id", null, ct);
        var products = await db.QueryAsync("select p.id::text, p.sku, p.typical_vendor, p.list_cost::text, p.list_price::text from public.products p order by p.id", null, ct);
        for (int i = 0; i < locations.Count; i++)
        {
            if (I(locations[i][0]) != i + 1) throw new InvalidOperationException("Location ids must run 1, 2, 3, ...");
        }
        var productInfos = products.Select((r, i) =>
        {
            if (I(r[0]) != i + 1) throw new InvalidOperationException("Product ids must run 1, 2, 3, ...");
            return new ProductInfo { Id = I(r[0]), Sku = r[1]!, TypicalVendor = r[2]!, ListCost = D(r[3]), ListPrice = D(r[4]) };
        }).ToArray();
        e.SetReference(locations.Select(r => r[1]!).ToArray(), productInfos);

        var staff = await db.QueryAsync(
            "select u.id::text, u.name, u.job, coalesce(string_agg(ul.location_id::text, ',' order by ul.location_id), '') " +
            "from public.staff_users u left join public.staff_user_locations ul on ul.user_id = u.id group by u.id order by u.id", null, ct);
        foreach (var r in staff)
        {
            e.AddStaff(new StaffInfo
            {
                Id = I(r[0]),
                Name = r[1]!,
                Job = r[2]!,
                Locations = r[3]!.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => (short)I(x)).ToList(),
            });
        }

        foreach (var r in await db.QueryAsync("select c.id::text, c.name, c.payment_habit, c.terms_days::text from public.customers c order by c.id", null, ct))
        {
            e.AddCustomer(new CustomerInfo { Id = I(r[0]), Habit = r[2]!, TermsDays = I(r[3]) }, r[1]!);
        }
        foreach (var r in await db.QueryAsync("select v.id::text, v.name, v.payment_habit, v.terms_days::text from public.vendors v order by v.id", null, ct))
        {
            e.AddVendor(new VendorInfo { Id = I(r[0]), Name = r[1]!, Habit = r[2]!, TermsDays = I(r[3]) });
        }
        for (int i = 0; i < e.Customers.Count; i++)
        {
            if (e.Customers[i].Id != i + 1) throw new InvalidOperationException("Customer ids must run 1, 2, 3, ...");
        }
        for (int i = 0; i < e.Vendors.Count; i++)
        {
            if (e.Vendors[i].Id != i + 1) throw new InvalidOperationException("Vendor ids must run 1, 2, 3, ...");
        }

        foreach (var r in await db.QueryAsync(
            "select location_id::text, product_id::text, on_hand::text, reserved::text, inventory_value::text from public.stock_levels", null, ct))
        {
            var cell = e.Stock[I(r[0]) - 1, I(r[1]) - 1];
            cell.OnHand = I(r[2]);
            cell.Reserved = I(r[3]);
            cell.Value = D(r[4]);
        }

        // FIFO and LIFO: receipt lines with units left, oldest first.
        if (costing.UsesLayers())
        {
            foreach (var r in await db.QueryAsync(
                "select r.location_id::text, l.product_id::text, l.receipt_id::text, l.line_no::text, l.unit_cost::text, l.qty_remaining::text " +
                "from public.receipt_lines l join public.inventory_receipts r on r.id = l.receipt_id " +
                "where l.qty_remaining > 0 order by r.received_at, l.receipt_id, l.line_no", null, ct))
            {
                e.Stock[I(r[0]) - 1, I(r[1]) - 1].Layers.Add(new CostLayer
                {
                    ReceiptId = L(r[2]),
                    LineNo = (short)I(r[3]),
                    UnitCost = D(r[4]),
                    Remaining = I(r[5]),
                });
            }
        }

        // Orders still moving through the workflow, with their lines.
        var orders = new Dictionary<long, OrderInfo>();
        foreach (var r in await db.QueryAsync(
            $"select o.id::text, o.location_id::text, o.customer_id::text, o.status, o.total::text, {clock.LocalText("o.ordered_at")}, o.entered_by::text, {clock.LocalText("o.shipped_at")}, o.shipped_by::text " +
            "from public.customer_orders o where o.status in ('Open','Backordered','Shipped') order by o.id", null, ct))
        {
            var o = new OrderInfo
            {
                Id = L(r[0]),
                Loc = (short)I(r[1]),
                CustomerId = I(r[2]),
                Status = r[3]!,
                Total = D(r[4]),
                OrderedAt = CompanyClock.ParseLocal(r[5]!),
                EnteredBy = I(r[6]),
                ShippedAt = r[7] == null ? null : CompanyClock.ParseLocal(r[7]!),
                ShippedBy = r[8] == null ? null : I(r[8]),
            };
            orders[o.Id] = o;
        }
        foreach (var r in await db.QueryAsync(
            "select l.order_id::text, l.product_id::text, l.quantity::text, l.unit_price::text, l.line_no::text from public.order_lines l " +
            "join public.customer_orders o on o.id = l.order_id where o.status in ('Open','Backordered','Shipped') order by l.order_id, l.line_no", null, ct))
        {
            orders[L(r[0])].Lines.Add(new OrderLine { LineNo = (short)I(r[4]), ProductId = I(r[1]), Quantity = I(r[2]), UnitPrice = D(r[3]) });
        }
        foreach (var o in orders.Values) e.AddActiveOrder(o);

        var counters = (await db.QueryAsync(
            "select (select coalesce(max(id), 0) from public.customer_orders)::text, " +
            "(select coalesce(max(id), 0) from public.inventory_receipts)::text, " +
            "(select coalesce(max(id), 0) from public.customer_invoices)::text, " +
            "(select coalesce(max(id), 0) from public.customer_payments)::text, " +
            "(select coalesce(max(id), 0) from public.supplier_payments)::text, " +
            "(select coalesce(max(id), 0) from public.product_price_history)::text", null, ct))[0];
        e.LastOrderId = L(counters[0]);
        e.LastReceiptId = L(counters[1]);
        e.LastInvoiceId = L(counters[2]);
        e.LastCustomerPaymentId = L(counters[3]);
        e.LastSupplierPaymentId = L(counters[4]);
        e.LastPriceChangeId = L(counters[5]);

        var state = (await db.QueryAsync(
            $"select rate::text, {clock.LocalText("sim_clock")}, seed_value from app.generator_state where id = 1", null, ct))[0];
        e.FinishLoad(state[2], state[1] == null ? null : CompanyClock.ParseLocal(state[1]!), I(state[0]));

        // Unpaid invoices and receipts are scheduled from the customer's or vendor's habit.
        foreach (var r in await db.QueryAsync(
            $"select i.id::text, i.customer_id::text, i.location_id::text, i.order_id::text, i.invoiced_by::text, {clock.LocalText("i.invoice_date")}, " +
            "to_char(i.due_date, 'YYYY-MM-DD'), i.total::text, i.amount_paid::text, i.left_out_of_payment::text " +
            "from public.customer_invoices i where i.payment_status <> 'Paid' order by i.id", null, ct))
        {
            e.AddOpenInvoice(ReadDoc(r));
        }
        foreach (var r in await db.QueryAsync(
            $"select r.id::text, r.vendor_id::text, r.location_id::text, '0', r.received_by::text, {clock.LocalText("r.received_at")}, " +
            "to_char(r.due_date, 'YYYY-MM-DD'), r.total::text, r.amount_paid::text, r.left_out_of_payment::text " +
            "from public.inventory_receipts r where r.payment_status <> 'Paid' order by r.id", null, ct))
        {
            e.AddOpenReceipt(ReadDoc(r));
        }
        return e;
    }

    private static Doc ReadDoc(string?[] r) => new()
    {
        Id = L(r[0]),
        PartyId = I(r[1]),
        Loc = (short)I(r[2]),
        OrderId = L(r[3]),
        ByUser = I(r[4]),
        Date = CompanyClock.ParseLocal(r[5]!),
        Due = CompanyClock.ParseDate(r[6]!),
        Total = D(r[7]),
        Paid = D(r[8]),
        LeftOut = r[9] == "true",
    };

    /// <summary>Writes everything the engine changed since the last flush, in one transaction.</summary>
    public static async Task FlushAsync(IDb db, Engine e, CancellationToken ct = default, string? leaseOwner = null)
    {
        var batch = e.Pending.ToBatch(e.Clock, e.SimClock);
        if (leaseOwner != null)
        {
            batch.Add(GeneratorLease.RenewSql, new Args { ["owner"] = leaseOwner });
        }
        await db.RunBatchAsync(batch, ct);
        e.Pending.Committed();
    }

    /// <summary>Records the start of a new history: seed value, start time and the business profile it uses.</summary>
    public static Task SaveSeedStartAsync(IDb db, Engine e, DateTime start, BusinessProfile profile, CancellationToken ct = default)
    {
        var from = e.Clock.Ts(start);
        return db.RunBatchAsync(new SqlBatch()
            .Add("update app.generator_state set seed_value = @seed, history_from = @from::timestamptz, sim_clock = @from::timestamptz, " +
                 "profile_id = @profile where id = 1",
                new Args { ["seed"] = e.SeedValue, ["from"] = from, ["profile"] = profile.Id })
            .Add(ProfileStore.CompanySql, ProfileStore.CompanyArgs(profile, from)), ct);
    }

    public static async Task<bool> HasGeneratedDataAsync(IDb db, CancellationToken ct = default)
        => await db.ScalarAsync(
            "select (exists (select 1 from public.staff_users) or exists (select 1 from public.customer_orders) " +
            "or exists (select 1 from public.inventory_receipts))::text", null, ct) == "true";

    /// <summary>Removes generated data and staff, restores list prices, clears the change log and the data's business profile.</summary>
    public static Task ResetAsync(IDb db, CancellationToken ct = default)
        => db.RunBatchAsync(new SqlBatch()
            .Add("truncate table public.change_log, public.customer_payment_lines, public.customer_payments, " +
                 "public.supplier_payment_lines, public.supplier_payments, public.customer_invoices, public.order_line_costs, public.order_lines, " +
                 "public.customer_orders, public.receipt_lines, public.inventory_receipts, public.product_price_history, " +
                 "public.customers, public.vendors, public.staff_user_data_types, public.staff_user_locations, public.staff_users, " +
                 "public.company restart identity")
            .Add("update public.stock_levels set on_hand = 0, reserved = 0, inventory_value = 0")
            .Add("update public.products set list_cost = initial_list_cost, list_price = initial_list_price")
            .Add("update app.generator_state set sim_clock = null, seed_value = null, history_from = null, profile_id = null where id = 1"), ct);
}

/// <summary>
/// Only one app instance may run the generator, seed or reset a database at a time.
/// The holder renews the lease on every flush; an abandoned lease expires after two minutes.
/// </summary>
public static class GeneratorLease
{
    public const string RenewSql =
        "update app.generator_state set lease_until = now() + interval '2 minutes' where id = 1 and lease_owner = @owner";

    /// <summary>Takes the lease; returns null on success or a message naming the current holder.</summary>
    public static async Task<string?> ClaimAsync(IDb db, CompanyClock clock, string owner, CancellationToken ct = default)
    {
        var rows = await db.QueryAsync(
            "update app.generator_state set lease_owner = @owner, lease_until = now() + interval '2 minutes' " +
            "where id = 1 and (lease_owner is null or lease_owner = @owner or lease_until < now()) returning lease_owner",
            new Args { ["owner"] = owner }, ct);
        if (rows.Count > 0) return null;
        var holder = (await db.QueryAsync(
            $"select g.lease_owner, to_char(g.lease_until at time zone '{clock.ZoneId}', 'HH12:MI:SS AM') from app.generator_state g where g.id = 1",
            null, ct))[0];
        return $"Another copy of Sim Business ({holder[0]}) is running the generator on this database. " +
               $"Stop it there first. If that copy was closed without stopping, try again after {holder[1]}.";
    }

    public static Task ReleaseAsync(IDb db, string owner, CancellationToken ct = default)
        => db.ExecuteAsync("update app.generator_state set lease_owner = null, lease_until = null where id = 1 and lease_owner = @owner",
            new Args { ["owner"] = owner }, ct);
}
