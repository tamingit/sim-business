-- Data integrity checks for Sim Business.
-- Run with:  psql -f docs/checks.sql   (every row should show 0 problems)

with
receipts_in as (
    select r.location_id, l.product_id, sum(l.quantity) as qty
      from public.receipt_lines l join public.inventory_receipts r on r.id = l.receipt_id
     group by 1, 2),
shipped_out as (
    select o.location_id, l.product_id, sum(l.quantity) as qty
      from public.order_lines l join public.customer_orders o on o.id = l.order_id
     where o.status in ('Shipped', 'Billed')
     group by 1, 2),
reserved as (
    select o.location_id, l.product_id, sum(l.quantity) as qty
      from public.order_lines l join public.customer_orders o on o.id = l.order_id
     where o.status = 'Open'
     group by 1, 2),
checks(check_name, problems) as (
    select 'stock on hand = received - shipped',
           count(*) from public.stock_levels s
             left join receipts_in r using (location_id, product_id)
             left join shipped_out x using (location_id, product_id)
            where s.on_hand <> coalesce(r.qty, 0) - coalesce(x.qty, 0)
    union all
    select 'reserved stock = lines of Open orders',
           count(*) from public.stock_levels s left join reserved r using (location_id, product_id)
            where s.reserved <> coalesce(r.qty, 0)
    union all
    select 'order total = sum of lines',
           count(*) from public.customer_orders o
            where o.total <> (select sum(quantity * unit_price) from public.order_lines l where l.order_id = o.id)
    union all
    select 'receipt total = sum of lines',
           count(*) from public.inventory_receipts r
            where r.total <> (select sum(quantity * unit_cost) from public.receipt_lines l where l.receipt_id = r.id)
    union all
    select 'Billed orders have exactly one invoice; others none',
           count(*) from public.customer_orders o
            where (o.status = 'Billed') <> exists (select 1 from public.customer_invoices i where i.order_id = o.id)
    union all
    select 'invoice total, customer and location match the order',
           count(*) from public.customer_invoices i join public.customer_orders o on o.id = i.order_id
            where i.total <> o.total or i.customer_id <> o.customer_id or i.location_id <> o.location_id
    union all
    select 'workflow dates in order (ordered <= shipped <= invoiced)',
           count(*) from public.customer_orders o left join public.customer_invoices i on i.order_id = o.id
            where o.shipped_at < o.ordered_at or i.invoice_date < o.shipped_at
               or (o.status in ('Shipped', 'Billed') and o.shipped_at is null)
               or (o.status = 'Canceled' and o.canceled_at is null)
    union all
    select 'invoice amount_paid = applied payments, status matches',
           count(*) from public.customer_invoices i
             left join (select invoice_id, sum(amount) amt from public.customer_payment_lines group by 1) p on p.invoice_id = i.id
            where i.amount_paid <> coalesce(p.amt, 0)
               or i.payment_status <> case when i.amount_paid = 0 then 'Open' when i.amount_paid >= i.total then 'Paid' else 'Partially paid' end
               or i.amount_paid > i.total
    union all
    select 'receipt amount_paid = applied payments, status matches',
           count(*) from public.inventory_receipts r
             left join (select receipt_id, sum(amount) amt from public.supplier_payment_lines group by 1) p on p.receipt_id = r.id
            where r.amount_paid <> coalesce(p.amt, 0)
               or r.payment_status <> case when r.amount_paid = 0 then 'Open' when r.amount_paid >= r.total then 'Paid' else 'Partially paid' end
               or r.amount_paid > r.total
    union all
    select 'customer payment amount = its lines; lines are the same customer''s invoices',
           count(*) from public.customer_payments p
            where p.amount <> (select sum(amount) from public.customer_payment_lines l where l.payment_id = p.id)
               or exists (select 1 from public.customer_payment_lines l join public.customer_invoices i on i.id = l.invoice_id
                           where l.payment_id = p.id and (i.customer_id <> p.customer_id or p.received_at < i.invoice_date))
    union all
    select 'supplier payment amount = its lines; lines are the same vendor''s receipts',
           count(*) from public.supplier_payments p
            where p.amount <> (select sum(amount) from public.supplier_payment_lines l where l.payment_id = p.id)
               or exists (select 1 from public.supplier_payment_lines l join public.inventory_receipts r on r.id = l.receipt_id
                           where l.payment_id = p.id and (r.vendor_id <> p.vendor_id or p.paid_at < r.received_at))
    union all
    select 'orders entered/canceled by Sales and shipped by Warehouse at the order''s location',
           count(*) from public.customer_orders o
            where not exists (select 1 from public.staff_users u join public.staff_user_locations ul on ul.user_id = u.id
                               where u.id = o.entered_by and u.job = 'Sales' and ul.location_id = o.location_id)
               or (o.shipped_by is not null and not exists (select 1 from public.staff_users u join public.staff_user_locations ul on ul.user_id = u.id
                               where u.id = o.shipped_by and u.job = 'Warehouse' and ul.location_id = o.location_id))
               or (o.canceled_by is not null and not exists (select 1 from public.staff_users u
                               where u.id = o.canceled_by and u.job = 'Sales'))
    union all
    select 'receipts by Warehouse at the location; invoices and customer payments by Billing; vendor payments by Payables',
           (select count(*) from public.inventory_receipts r where not exists (
               select 1 from public.staff_users u join public.staff_user_locations ul on ul.user_id = u.id
                where u.id = r.received_by and u.job = 'Warehouse' and ul.location_id = r.location_id))
         + (select count(*) from public.customer_invoices i join public.staff_users u on u.id = i.invoiced_by where u.job <> 'Billing')
         + (select count(*) from public.customer_payments p join public.staff_users u on u.id = p.posted_by where u.job <> 'Billing')
         + (select count(*) from public.supplier_payments p join public.staff_users u on u.id = p.paid_by where u.job <> 'Payables')
    union all
    select 'no transactions recorded against Executives',
           (select count(*) from public.customer_orders o join public.staff_users u on u.id in (o.entered_by, o.shipped_by, o.canceled_by) where u.job = 'Executive')
         + (select count(*) from public.customer_invoices i join public.staff_users u on u.id = i.invoiced_by where u.job = 'Executive')
    union all
    select 'customer and vendor caps of the business profile',
           (select greatest(count(*) - (select coalesce((p.settings->>'CustomerCap')::int, 500) from app.generator_state g
                                         left join app.business_profiles p on p.id = g.profile_id where g.id = 1), 0) from public.customers)
         + (select greatest(count(*) - (select coalesce((p.settings->>'VendorCap')::int, 20) from app.generator_state g
                                         left join app.business_profiles p on p.id = g.profile_id where g.id = 1), 0) from public.vendors)
    union all
    select 'staff access matches job',
           count(*) from public.staff_users u
            where (select string_agg(data_type, ',' order by data_type) from public.staff_user_data_types d where d.user_id = u.id)
               <> case u.job when 'Sales' then 'Inventory,Invoicing' when 'Warehouse' then 'Inventory,Invoicing'
                             when 'Billing' then 'Customer payments,Invoicing' when 'Payables' then 'Inventory,Vendor payments'
                             else 'Customer payments,Inventory,Invoicing,Vendor payments' end
    union all
    select 'change log time never goes backwards',
           count(*) from (select changed_at < lag(changed_at) over (order by change_id) as back from public.change_log) x where back
    union all
    -- Costing (data seeded with a business profile; see public.company)
    select 'data with history has a company row',
           case when exists (select 1 from public.staff_users) and not exists (select 1 from public.company) then 1 else 0 end
    union all
    select 'shipped lines have a cost; others none; unit_cost = cost / quantity',
           count(*) from public.order_lines l join public.customer_orders o on o.id = l.order_id
            where exists (select 1 from public.company)
              and ((o.status in ('Shipped', 'Billed')) <> (l.cost is not null)
                   or l.unit_cost <> round(l.cost / l.quantity, 4))
    union all
    select 'stock value = receipts at cost - cost of shipped lines',
           count(*) from public.stock_levels s
             left join (select r.location_id, l.product_id, sum(l.quantity * l.unit_cost) v
                          from public.receipt_lines l join public.inventory_receipts r on r.id = l.receipt_id group by 1, 2) i using (location_id, product_id)
             left join (select o.location_id, l.product_id, sum(l.cost) v
                          from public.order_lines l join public.customer_orders o on o.id = l.order_id where l.cost is not null group by 1, 2) x using (location_id, product_id)
            where exists (select 1 from public.company)
              and (s.inventory_value <> coalesce(i.v, 0) - coalesce(x.v, 0) or s.inventory_value < 0 or (s.on_hand = 0 and s.inventory_value <> 0))
    union all
    select 'FIFO/LIFO: line cost = its receipt-line draws; moving average: no draws',
           count(*) from public.order_lines l
             left join (select order_id, line_no, sum(quantity) q, sum(quantity * unit_cost) v from public.order_line_costs group by 1, 2) c using (order_id, line_no)
            where l.cost is not null and exists (select 1 from public.company)
              and case when (select costing_method from public.company) = 'Moving average' then c.q is not null
                       else c.q is distinct from l.quantity or c.v is distinct from l.cost end
    union all
    select 'FIFO/LIFO: draws come from the same location and product; qty_remaining = quantity - draws',
           (select count(*) from public.order_line_costs c
              join public.order_lines l using (order_id, line_no) join public.customer_orders o on o.id = c.order_id
              join public.receipt_lines rl on rl.receipt_id = c.receipt_id and rl.line_no = c.receipt_line_no
              join public.inventory_receipts r on r.id = c.receipt_id
             where rl.product_id <> l.product_id or r.location_id <> o.location_id or rl.unit_cost <> c.unit_cost or r.received_at > o.shipped_at)
         + (select count(*) from public.receipt_lines rl
              left join (select receipt_id, receipt_line_no, sum(quantity) q from public.order_line_costs group by 1, 2) c
                     on c.receipt_id = rl.receipt_id and c.receipt_line_no = rl.line_no
             where (select costing_method from public.company) in ('FIFO', 'LIFO')
               and rl.qty_remaining is distinct from rl.quantity - coalesce(c.q, 0))
    union all
    select 'FIFO/LIFO: on hand and stock value = the open receipt lines',
           count(*) from public.stock_levels s
             left join (select r.location_id, l.product_id, sum(l.qty_remaining) q, sum(l.qty_remaining * l.unit_cost) v
                          from public.receipt_lines l join public.inventory_receipts r on r.id = l.receipt_id group by 1, 2) o using (location_id, product_id)
            where (select costing_method from public.company) in ('FIFO', 'LIFO')
              and (s.on_hand <> coalesce(o.q, 0) or s.inventory_value <> coalesce(o.v, 0))
    union all
    select 'FIFO: no receipt line is drawn while an older one at the location still has units',
           count(*) from public.receipt_lines b join public.inventory_receipts rb on rb.id = b.receipt_id
            where (select costing_method from public.company) = 'FIFO' and b.qty_remaining < b.quantity
              and exists (select 1 from public.receipt_lines a join public.inventory_receipts ra on ra.id = a.receipt_id
                           where ra.location_id = rb.location_id and a.product_id = b.product_id and a.qty_remaining > 0
                             and (a.receipt_id, a.line_no) < (b.receipt_id, b.line_no))
    union all
    select 'LIFO: each draw took the newest receipt line with units at the time',
           count(*) from public.order_line_costs c
             join public.customer_orders o on o.id = c.order_id join public.order_lines l using (order_id, line_no)
            where (select costing_method from public.company) = 'LIFO'
              and exists (
                  -- a newer receipt line, received before the shipment, that still had units after it
                  select 1 from public.receipt_lines n join public.inventory_receipts rn on rn.id = n.receipt_id
                   where rn.location_id = o.location_id and n.product_id = l.product_id and rn.received_at <= o.shipped_at
                     and (n.receipt_id, n.line_no) > (c.receipt_id, c.receipt_line_no)
                     and n.quantity - coalesce((select sum(d.quantity) from public.order_line_costs d join public.customer_orders od on od.id = d.order_id
                                                 where d.receipt_id = n.receipt_id and d.receipt_line_no = n.line_no
                                                   and (od.shipped_at, d.order_id) <= (o.shipped_at, c.order_id)), 0) > 0)
)
select check_name, problems from checks;
