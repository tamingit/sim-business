using Tx.Core.Data;
using static Tx.Core.Data.CopyText;

namespace Tx.Core.Generator;

public sealed partial class Engine
{
    // ------------------------------------------------------------------
    // Customer order: Sales user at a location; Open with stock reserved, or Backordered
    // ------------------------------------------------------------------

    private bool DoOrder(DateTime t)
    {
        short loc = PickLocation();
        var by = PickStaff("Sales", loc);
        if (by == null) return false;
        var customer = PickOrCreateCustomer(t);

        double x = _r.NextDouble();
        int lineCount = x < 0.5 ? 1 : x < 0.75 ? 2 : x < 0.9 ? 3 : 4;
        var products = new List<int>();
        while (products.Count < lineCount)
        {
            int id = PickProduct().Id;
            if (!products.Contains(id)) products.Add(id);
        }

        var o = new OrderInfo { Id = ++LastOrderId, Loc = loc, CustomerId = customer.Id, OrderedAt = t, EnteredBy = by.Id, IsNew = true };
        short lineNo = 0;
        foreach (var pid in products)
        {
            double q = _r.NextDouble();
            int qty = q < 0.55 ? 1 : q < 0.8 ? 2 : q < 0.92 ? 3 : 4 + _r.Next(3);
            var price = Vary(Products[pid - 1].ListPrice);
            o.Lines.Add(new OrderLine { LineNo = ++lineNo, ProductId = pid, Quantity = qty, UnitPrice = price });
            o.Total += qty * price;
            Pending.OrderLines.Add(new string?[] { Num(o.Id), Num(lineNo), Num(pid), Num(qty), Dec(price) });
        }

        if (CanReserve(o))
        {
            Reserve(o);
            o.Status = "Open";
            _openOrders.Add(o.Id);
        }
        else
        {
            o.Status = "Backordered";
            _backorders[loc - 1].Add(o.Id);
            foreach (var l in o.Lines) _backorderQty[loc - 1, l.ProductId - 1] += l.Quantity;
        }
        _cancelable.Add(o.Id);
        ActiveOrders[o.Id] = o;
        Pending.Orders.Add(o);

        Log(t, "customer_orders", "SO-" + o.Id, "Insert", $"{o.Lines.Count} line(s), {Fmt(o.Total)}, {o.Status} at {Loc(loc)}, entered by {by.Name}");
        Feed.Add(new FeedItem(t, "Customer order", "SO-" + o.Id, Loc(loc), Fmt(o.Total)));
        return true;
    }

    private bool CanReserve(OrderInfo o)
    {
        foreach (var l in o.Lines)
        {
            if (Stock[o.Loc - 1, l.ProductId - 1].Available < l.Quantity) return false;
        }
        return true;
    }

    private void Reserve(OrderInfo o)
    {
        foreach (var l in o.Lines)
        {
            Stock[o.Loc - 1, l.ProductId - 1].Reserved += l.Quantity;
            MarkStock(o.Loc, l.ProductId);
        }
    }

    private CustomerInfo PickOrCreateCustomer(DateTime t)
    {
        int cap = Math.Max(1, _s.CustomerCap);
        if (Customers.Count < cap && (Customers.Count == 0 || _r.NextDouble() < 1.0 - (double)Customers.Count / cap))
        {
            return CreateCustomer(t);
        }
        return Customers[_r.Next(Customers.Count)];
    }

    private CustomerInfo CreateCustomer(DateTime t)
    {
        var c = new CustomerInfo { Id = Customers.Count + 1 };
        string name = "";
        for (int tries = 0; tries < 25; tries++)
        {
            name = Pick(Names.CustomerFirst) + " " + Pick(Names.CustomerLast);
            if (!_customerNames.Contains(name)) break;
        }
        if (_customerNames.Contains(name)) name += " " + c.Id;

        var terms = PickTerms();
        c.TermsDays = terms.Days;
        var h = _s.CustomerHabits;
        double x = _r.NextDouble() * (h.OnTimePct + h.LatePct + h.NeverPct);
        c.Habit = x < h.OnTimePct ? "On time" : x < h.OnTimePct + h.LatePct ? "Late" : "Never";

        AddCustomer(c, name);
        Pending.Customers.Add(new string?[] { Num(c.Id), name, terms.Name, Num(terms.Days), c.Habit, _clock.Ts(t) });
        Log(t, "customers", "C-" + c.Id, "Insert", $"{name}, {terms.Name}, pays {c.Habit.ToLowerInvariant()}");
        return c;
    }

    // ------------------------------------------------------------------
    // Ship: oldest Open order (with a chance of passing over it), by a Warehouse user there
    // ------------------------------------------------------------------

    private long PickOldest(SortedSet<long> set)
    {
        foreach (var id in set)
        {
            if (Chance(_s.PassOverPct)) continue;
            return id;
        }
        return 0;
    }

    private bool DoShip(DateTime t)
    {
        long id = PickOldest(_openOrders);
        if (id == 0) return false;
        var o = ActiveOrders[id];
        var by = PickStaff("Warehouse", o.Loc);
        if (by == null) return false;

        decimal orderCost = 0;
        foreach (var l in o.Lines)
        {
            var cell = Stock[o.Loc - 1, l.ProductId - 1];
            var cost = TakeCost(o, l, cell);
            orderCost += cost;
            cell.OnHand -= l.Quantity;
            cell.Reserved -= l.Quantity;
            MarkStock(o.Loc, l.ProductId);
            Pending.LineCosts.Add(new string?[] { Num(o.Id), Num(l.LineNo), UnitCost(cost, l.Quantity), Dec(cost) });
        }
        o.Status = "Shipped";
        o.ShippedAt = t;
        o.ShippedBy = by.Id;
        _openOrders.Remove(id);
        _cancelable.Remove(id);
        _shippedOrders.Add(id);
        Pending.Orders.Add(o);

        Log(t, "customer_orders", "SO-" + id, "Update", $"status Open → Shipped by {by.Name}, cost {Fmt(orderCost)} ({Costing.Name(CostingMethod)})");
        Feed.Add(new FeedItem(t, "Ship order", "SO-" + id, Loc(o.Loc), Fmt(orderCost)));
        return true;
    }

    /// <summary>
    /// Takes a shipped line's units out of the cell's cost and returns their cost. Moving average uses the cell's
    /// average; FIFO and LIFO use up receipt lines oldest-first or newest-first and record which ones.
    /// </summary>
    private decimal TakeCost(OrderInfo o, OrderLine l, StockCell cell)
    {
        decimal cost = 0;
        int needed = l.Quantity;
        if (CostingMethod.UsesLayers())
        {
            while (needed > 0 && cell.Layers.Count > 0)
            {
                int i = CostingMethod == CostingMethod.Fifo ? 0 : cell.Layers.Count - 1;
                var layer = cell.Layers[i];
                int take = Math.Min(needed, layer.Remaining);
                layer.Remaining -= take;
                needed -= take;
                cost += take * layer.UnitCost;
                Pending.OrderLineCosts.Add(new string?[] { Num(o.Id), Num(l.LineNo), Num(layer.ReceiptId), Num(layer.LineNo), Num(take), Dec(layer.UnitCost) });
                if (!layer.Dirty)
                {
                    layer.Dirty = true;
                    Pending.Layers.Add(layer);
                }
                if (layer.Remaining == 0) cell.Layers.RemoveAt(i);
            }
            if (needed > 0)
            {
                // Units without a layer can only be stock from before costing existed: value them at their average.
                int layerUnits = cell.Layers.Sum(x => x.Remaining);
                decimal layerValue = cell.Layers.Sum(x => x.Remaining * x.UnitCost);
                var rest = new StockCell { Value = cell.Value - cost - layerValue };
                cost += AverageCost(rest, needed, cell.OnHand - (l.Quantity - needed) - layerUnits);
            }
        }
        else
        {
            cost = AverageCost(cell, needed, cell.OnHand);
        }
        cell.Value = Math.Max(0, cell.Value - cost);
        if (cell.OnHand == l.Quantity) cell.Value = 0;
        return cost;
    }

    /// <summary>Cost of qty units at the cell's average (all of the value when they are the last units).</summary>
    private static decimal AverageCost(StockCell cell, int qty, int onHand)
    {
        if (onHand <= 0 || qty >= onHand) return Math.Max(0, cell.Value);
        return Math.Round(cell.Value * qty / onHand, 2, MidpointRounding.AwayFromZero);
    }

    private static string UnitCost(decimal cost, int qty)
        => Math.Round(cost / qty, 4, MidpointRounding.AwayFromZero).ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------
    // Invoice: oldest Shipped order (with a chance of passing over it); sets it to Billed
    // ------------------------------------------------------------------

    private bool DoInvoice(DateTime t)
    {
        long id = PickOldest(_shippedOrders);
        if (id == 0) return false;
        var o = ActiveOrders[id];
        var by = PickStaff("Billing", o.Loc);
        if (by == null) return false;
        var c = Customers[o.CustomerId - 1];

        var d = new Doc
        {
            Id = ++LastInvoiceId,
            PartyId = c.Id,
            Loc = o.Loc,
            OrderId = o.Id,
            ByUser = by.Id,
            Date = t,
            Due = DateOnly.FromDateTime(t).AddDays(c.TermsDays),
            Total = o.Total,
            IsNew = true,
        };
        ScheduleInvoice(d, c);
        Pending.Invoices.Add(d);

        o.Status = "Billed";
        _shippedOrders.Remove(id);
        ActiveOrders.Remove(id);
        Pending.Orders.Add(o);

        Log(t, "customer_invoices", "INV-" + d.Id, "Insert", $"for SO-{o.Id}, {Fmt(d.Total)}, due {Date(d.Due)}, by {by.Name}");
        Log(t, "customer_orders", "SO-" + o.Id, "Update", $"status Shipped → Billed (INV-{d.Id})");
        Feed.Add(new FeedItem(t, "Invoice order", "INV-" + d.Id, Loc(o.Loc), Fmt(d.Total)));
        return true;
    }

    // ------------------------------------------------------------------
    // Cancel: a random Open or Backordered order; releases its reservation
    // ------------------------------------------------------------------

    private bool DoCancel(DateTime t)
    {
        if (_cancelable.Count == 0) return false;
        long id = _cancelable.Pick(_r);
        var o = ActiveOrders[id];
        var by = PickStaff("Sales", o.Loc);
        if (by == null) return false;

        var before = o.Status;
        if (o.Status == "Open")
        {
            foreach (var l in o.Lines)
            {
                Stock[o.Loc - 1, l.ProductId - 1].Reserved -= l.Quantity;
                MarkStock(o.Loc, l.ProductId);
            }
            _openOrders.Remove(id);
        }
        else
        {
            _backorders[o.Loc - 1].Remove(id);
            foreach (var l in o.Lines) _backorderQty[o.Loc - 1, l.ProductId - 1] -= l.Quantity;
        }
        o.Status = "Canceled";
        o.CanceledAt = t;
        o.CanceledBy = by.Id;
        _cancelable.Remove(id);
        ActiveOrders.Remove(id);
        Pending.Orders.Add(o);

        Log(t, "customer_orders", "SO-" + id, "Update", $"status {before} → Canceled by {by.Name}");
        Feed.Add(new FeedItem(t, "Cancel order", "SO-" + id, Loc(o.Loc), Fmt(o.Total)));
        return true;
    }

    // ------------------------------------------------------------------
    // Customer payment: one customer pays all invoices that are due by their habit
    // ------------------------------------------------------------------

    private bool DoCustomerPayment(DateTime t)
    {
        if (_eligibleCustomers.Count == 0) return false;
        int customerId = _eligibleCustomers.Pick(_r);
        var list = _eligibleInvoices[customerId];
        var by = PickStaff("Billing", list[0].Loc);
        if (by == null) return false;

        var batch = new List<Doc>(list);
        if (batch.Count >= 2 && Chance(_s.LeftOutInvoicePct))
        {
            var skipped = batch[_r.Next(batch.Count)];
            batch.Remove(skipped);
            list.Remove(skipped);
            skipped.LeftOut = true;
            ScheduleInvoice(skipped, Customers[customerId - 1]);
            Pending.Invoices.Add(skipped);
            Log(t, "customer_invoices", "INV-" + skipped.Id, "Update", "left out of a batch payment; to be paid later on its own");
        }

        long paymentId = ++LastCustomerPaymentId;
        decimal amount = 0;
        for (int i = 0; i < batch.Count; i++)
        {
            var d = batch[i];
            decimal pay = d.Remaining;
            if (i == batch.Count - 1 && pay >= 2m && Chance(_s.PartialPaymentPct))
            {
                pay = Math.Round(pay * (decimal)(0.4 + _r.NextDouble() * 0.5), 2);
            }
            var before = d.Status;
            d.Paid += pay;
            amount += pay;
            Pending.CustomerPaymentLines.Add(new string?[] { Num(paymentId), Num(d.Id), Dec(pay) });
            Pending.Invoices.Add(d);
            Log(t, "customer_invoices", "INV-" + d.Id, "Update", $"payment_status {before} → {d.Status} ({Fmt(pay)} from CP-{paymentId})");
            if (d.Paid >= d.Total) list.Remove(d);
        }
        if (list.Count == 0)
        {
            _eligibleInvoices.Remove(customerId);
            _eligibleCustomers.Remove(customerId);
        }

        Pending.CustomerPayments.Add(new string?[] { Num(paymentId), Num(customerId), _clock.Ts(t), Num(by.Id), Dec(amount) });
        Log(t, "customer_payments", "CP-" + paymentId, "Insert", $"{Fmt(amount)} from C-{customerId} applied to {batch.Count} invoice(s), posted by {by.Name}");
        Feed.Add(new FeedItem(t, "Customer payment", "CP-" + paymentId, "", Fmt(amount)));
        return true;
    }

    // ------------------------------------------------------------------
    // Pay vendors: one vendor's receipts that are due by the vendor's habit
    // ------------------------------------------------------------------

    private bool DoPayVendors(DateTime t)
    {
        if (_eligibleVendors.Count == 0) return false;
        int vendorId = _eligibleVendors.Pick(_r);
        var list = _eligibleReceipts[vendorId];
        var by = PickStaff("Payables", list[0].Loc);
        if (by == null) return false;

        var batch = new List<Doc>(list);
        if (batch.Count >= 2 && Chance(_s.LeftOutInvoicePct))
        {
            var skipped = batch[_r.Next(batch.Count)];
            batch.Remove(skipped);
            list.Remove(skipped);
            skipped.LeftOut = true;
            ScheduleReceipt(skipped, Vendors[vendorId - 1]);
            Pending.Receipts.Add(skipped);
            Log(t, "inventory_receipts", "RCV-" + skipped.Id, "Update", "left out of a batch payment; to be paid later on its own");
        }

        long paymentId = ++LastSupplierPaymentId;
        decimal amount = 0;
        for (int i = 0; i < batch.Count; i++)
        {
            var d = batch[i];
            decimal pay = d.Remaining;
            if (i == batch.Count - 1 && pay >= 2m && Chance(_s.PartialPaymentPct))
            {
                pay = Math.Round(pay * (decimal)(0.4 + _r.NextDouble() * 0.5), 2);
            }
            var before = d.Status;
            d.Paid += pay;
            amount += pay;
            Pending.SupplierPaymentLines.Add(new string?[] { Num(paymentId), Num(d.Id), Dec(pay) });
            Pending.Receipts.Add(d);
            Log(t, "inventory_receipts", "RCV-" + d.Id, "Update", $"payment_status {before} → {d.Status} ({Fmt(pay)} from SP-{paymentId})");
            if (d.Paid >= d.Total) list.Remove(d);
        }
        if (list.Count == 0)
        {
            _eligibleReceipts.Remove(vendorId);
            _eligibleVendors.Remove(vendorId);
        }

        Pending.SupplierPayments.Add(new string?[] { Num(paymentId), Num(vendorId), _clock.Ts(t), Num(by.Id), Dec(amount) });
        Log(t, "supplier_payments", "SP-" + paymentId, "Insert", $"{Fmt(amount)} to V-{vendorId} for {batch.Count} receipt(s), paid by {by.Name}");
        Feed.Add(new FeedItem(t, "Pay vendors", "SP-" + paymentId, "", Fmt(amount)));
        return true;
    }

    // ------------------------------------------------------------------
    // Receive inventory: mostly restocks low or backordered products, usually from their typical vendor
    // ------------------------------------------------------------------

    private bool DoReceive(DateTime t)
    {
        short loc = PickLocation();
        var by = PickStaff("Warehouse", loc);
        if (by == null) return false;
        int li = loc - 1;

        var lines = new List<(int Product, int Qty)>();
        VendorInfo vendor;
        var need = new List<int>();
        if (Chance(_s.RestockPct))
        {
            foreach (var p in Products)
            {
                if (_backorderQty[li, p.Id - 1] > 0 || Stock[li, p.Id - 1].Available < _s.ReorderPoint) need.Add(p.Id);
            }
        }

        if (need.Count > 0)
        {
            int anchor = need[_r.Next(need.Count)];
            string typical = Products[anchor - 1].TypicalVendor;
            var chosen = new List<int> { anchor };
            if (Chance(_s.TypicalVendorPct))
            {
                vendor = VendorNamed(typical, t);
                foreach (var p in need)
                {
                    if (p != anchor && Products[p - 1].TypicalVendor == typical) chosen.Add(p);
                }
            }
            else
            {
                vendor = OtherVendor(typical, t);
                int extra = _r.Next(3);
                for (int i = 0; i < extra && chosen.Count < need.Count; i++)
                {
                    int p = need[_r.Next(need.Count)];
                    if (!chosen.Contains(p)) chosen.Add(p);
                }
            }
            foreach (var p in chosen.Take(Math.Max(1, _s.MaxReceiptLines)))
            {
                int target = _r.Next(_s.RestockTargetMin, Math.Max(_s.RestockTargetMin, _s.RestockTargetMax) + 1);
                int qty = Math.Max(5, _backorderQty[li, p - 1] + target - Stock[li, p - 1].Available);
                lines.Add((p, qty));
            }
        }
        else
        {
            vendor = AnyVendor(t);
            int count = 1 + _r.Next(3);
            while (lines.Count < count)
            {
                int p = PickProduct().Id;
                if (lines.All(l => l.Product != p)) lines.Add((p, 5 + _r.Next(11)));
            }
        }

        var d = new Doc
        {
            Id = ++LastReceiptId,
            PartyId = vendor.Id,
            Loc = loc,
            ByUser = by.Id,
            Date = t,
            Due = DateOnly.FromDateTime(t).AddDays(vendor.TermsDays),
            IsNew = true,
        };
        short lineNo = 0;
        bool layered = CostingMethod.UsesLayers();
        foreach (var (p, qty) in lines)
        {
            var cost = Vary(Products[p - 1].ListCost);
            d.Total += qty * cost;
            ++lineNo;
            Pending.ReceiptLines.Add(new string?[] { Num(d.Id), Num(lineNo), Num(p), Num(qty), Dec(cost), layered ? Num(qty) : null });
            var cell = Stock[li, p - 1];
            cell.OnHand += qty;
            cell.Value += qty * cost;
            if (layered) cell.Layers.Add(new CostLayer { ReceiptId = d.Id, LineNo = lineNo, UnitCost = cost, Remaining = qty });
            MarkStock(loc, p);
        }
        ScheduleReceipt(d, vendor);
        Pending.Receipts.Add(d);

        Log(t, "inventory_receipts", "RCV-" + d.Id, "Insert", $"{lines.Count} line(s), {lines.Sum(l => l.Qty)} units from {vendor.Name} at {Loc(loc)}, {Fmt(d.Total)} due {Date(d.Due)}, received by {by.Name}");
        Feed.Add(new FeedItem(t, "Receive inventory", "RCV-" + d.Id, Loc(loc), Fmt(d.Total)));

        ReleaseBackorders(loc, t);
        return true;
    }

    /// <summary>Reserves new stock for the oldest Backordered orders it can fully cover and sets them to Open.</summary>
    private void ReleaseBackorders(short loc, DateTime t)
    {
        var set = _backorders[loc - 1];
        if (set.Count == 0) return;
        var released = new List<long>();
        int examined = 0;
        foreach (var id in set)
        {
            if (++examined > 400) break;
            var o = ActiveOrders[id];
            if (!CanReserve(o)) continue;
            Reserve(o);
            released.Add(id);
        }
        foreach (var id in released)
        {
            var o = ActiveOrders[id];
            set.Remove(id);
            foreach (var l in o.Lines) _backorderQty[loc - 1, l.ProductId - 1] -= l.Quantity;
            o.Status = "Open";
            _openOrders.Add(id);
            Pending.Orders.Add(o);
            Log(t, "customer_orders", "SO-" + id, "Update", "status Backordered → Open (stock received)");
        }
    }

    private VendorInfo VendorNamed(string name, DateTime t)
    {
        if (_vendorByName.TryGetValue(name, out var v)) return v;
        if (Vendors.Count < Math.Max(1, _s.VendorCap)) return CreateVendor(name, t);
        return Vendors[_r.Next(Vendors.Count)];
    }

    private VendorInfo OtherVendor(string typical, DateTime t)
    {
        var candidates = Vendors.Where(v => v.Name != typical).ToList();
        if (Vendors.Count < Math.Max(1, _s.VendorCap) && (candidates.Count == 0 || Chance(40)))
        {
            return CreateVendor(NewVendorName(), t);
        }
        return candidates.Count > 0 ? candidates[_r.Next(candidates.Count)] : VendorNamed(typical, t);
    }

    private VendorInfo AnyVendor(DateTime t)
    {
        if (Vendors.Count == 0) return VendorNamed(PickProduct().TypicalVendor, t);
        if (Vendors.Count < Math.Max(1, _s.VendorCap) && Chance(15)) return CreateVendor(NewVendorName(), t);
        return Vendors[_r.Next(Vendors.Count)];
    }

    private string NewVendorName()
    {
        foreach (var n in Names.OtherVendors)
        {
            if (!_vendorByName.ContainsKey(n)) return n;
        }
        return "Vendor " + (Vendors.Count + 1);
    }

    private VendorInfo CreateVendor(string name, DateTime t)
    {
        var terms = PickTerms();
        var v = new VendorInfo
        {
            Id = Vendors.Count + 1,
            Name = name,
            TermsDays = terms.Days,
            Habit = Chance(_s.VendorHabits.WhenDemandedPct) ? "When demanded" : "Pay early",
        };
        AddVendor(v);
        Pending.Vendors.Add(new string?[] { Num(v.Id), v.Name, terms.Name, Num(terms.Days), v.Habit, _clock.Ts(t) });
        Log(t, "vendors", "V-" + v.Id, "Insert", $"{v.Name}, {terms.Name}, paid {(v.Habit == "Pay early" ? "a few days early" : "only when demanded")}");
        return v;
    }

    // ------------------------------------------------------------------
    // Background list-price changes (do not count toward the rate)
    // ------------------------------------------------------------------

    private void PriceChanges(DateOnly day)
    {
        var at = day.ToDateTime(TimeOnly.MinValue);
        var pc = _s.PriceChanges;
        double chance = 1.0 / Math.Max(1.0, pc.AverageDays);
        foreach (var p in Products)
        {
            if (_r.NextDouble() >= chance) continue;
            double magnitude = Chance(pc.SmallSharePct)
                ? 0.1 + _r.NextDouble() * Math.Max(0, pc.SmallMaxPct - 0.1)
                : pc.SmallMaxPct + _r.NextDouble() * Math.Max(0, pc.MaxPct - pc.SmallMaxPct);
            double pct = Chance(pc.IncreasePct) ? magnitude : -magnitude;
            var factor = (decimal)(1 + pct / 100.0);

            var oldCost = p.ListCost;
            var oldPrice = p.ListPrice;
            p.ListCost = Math.Max(0.01m, Math.Round(oldCost * factor, 2, MidpointRounding.AwayFromZero));
            p.ListPrice = Math.Max(0.01m, Math.Round(oldPrice * factor, 2, MidpointRounding.AwayFromZero));
            if (p.ListCost == oldCost && p.ListPrice == oldPrice) continue;

            if (p.ListCost != oldCost) AddPriceHistory(p, at, "list_cost", oldCost, p.ListCost);
            if (p.ListPrice != oldPrice) AddPriceHistory(p, at, "list_price", oldPrice, p.ListPrice);
            p.Dirty = true;
            Pending.Products.Add(p);
            Log(at, "products", p.Sku, "Update", $"list_price {Dec(oldPrice)} → {Dec(p.ListPrice)}, list_cost {Dec(oldCost)} → {Dec(p.ListCost)} ({pct:+0.0;-0.0}%)");
        }
    }

    private void AddPriceHistory(ProductInfo p, DateTime at, string field, decimal oldValue, decimal newValue)
    {
        var changePct = Math.Round((newValue - oldValue) / oldValue * 100m, 2);
        Pending.PriceHistory.Add(new string?[] { Num(++LastPriceChangeId), Num(p.Id), _clock.Ts(at), field, Dec(oldValue), Dec(newValue), Dec(changePct) });
    }

    // ------------------------------------------------------------------
    // Staff (created once, when seeding starts)
    // ------------------------------------------------------------------

    private void CreateStaff(DateTime t, IReadOnlyDictionary<string, int> counts)
    {
        var usedEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allLocations = Enumerable.Range(1, LocationCodes.Length).Select(i => (short)i).ToList();
        foreach (var job in Jobs)
        {
            int count = counts.TryGetValue(job, out var c) ? c : 0;
            for (int i = 0; i < count; i++)
            {
                string first = Pick(Names.First), last = Pick(Names.Last);
                string baseEmail = (first + "." + last).ToLowerInvariant();
                string email = baseEmail + "@example.com";
                for (int n = 2; usedEmails.Contains(email); n++) email = baseEmail + n + "@example.com";
                usedEmails.Add(email);

                var s = new StaffInfo
                {
                    Id = ++LastStaffId,
                    Name = first + " " + last,
                    Job = job,
                    Locations = job is "Sales" or "Warehouse"
                        ? new List<short> { (short)(i % LocationCodes.Length + 1) }
                        : new List<short>(allLocations),
                };
                AddStaff(s);

                Pending.StaffUsers.Add(new string?[] { Num(s.Id), s.Name, email, job, NewPassword(), _clock.Ts(t) });
                foreach (var loc in s.Locations) Pending.StaffLocations.Add(new string?[] { Num(s.Id), Num(loc) });
                foreach (var dt in DataTypesFor(job)) Pending.StaffDataTypes.Add(new string?[] { Num(s.Id), dt });
                Log(t, "staff_users", "U-" + s.Id, "Insert", $"{s.Name}, {job}, {(s.Locations.Count == 1 ? Loc(s.Locations[0]) : "all locations")}");
            }
        }
    }

    /// <summary>Default data types for a job.</summary>
    public static string[] DataTypesFor(string job) => job switch
    {
        "Sales" or "Warehouse" => new[] { "Inventory", "Invoicing" },
        "Billing" => new[] { "Invoicing", "Customer payments" },
        "Payables" => new[] { "Inventory", "Vendor payments" },
        _ => DataTypes,
    };

    /// <summary>Whether a job's users get every location (otherwise one).</summary>
    public static bool AllLocationsFor(string job) => job is not ("Sales" or "Warehouse");

    private string NewPassword()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
        var c = new char[14];
        for (int i = 0; i < 14; i++)
        {
            c[i] = i is 4 or 9 ? '-' : chars[_r.Next(chars.Length)];
        }
        return new string(c);
    }
}
