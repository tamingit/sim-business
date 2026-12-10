-- Table and column comments. MCP servers and LLMs can read these from the catalog
-- (obj_description / col_description) to understand the schema.
-- Each table comment names its data type (the permission area a staff user needs)
-- and how its location is determined, so MCP servers can enforce access.

comment on schema public is 'Sim Business sample company: an electronics distributor with five locations. All times are timestamptz; business hours follow the company time zone.';

comment on table public.locations is 'The company''s five locations. Data type: Inventory. Location: the row itself. Created at setup and kept by reset.';
comment on column public.locations.id is 'Location key.';
comment on column public.locations.code is 'Short location code, e.g. DAL.';
comment on column public.locations.name is 'Location name.';
comment on column public.locations.city is 'City and state.';

comment on table public.products is 'The 50 electronics products the company sells. Data type: Inventory. Location: none, visible to every user. List cost and price change over time; see product_price_history.';
comment on column public.products.id is 'Product key.';
comment on column public.products.sku is 'Stock-keeping unit code.';
comment on column public.products.name is 'Product name.';
comment on column public.products.description is 'Short product description.';
comment on column public.products.typical_vendor is 'Name of the vendor this product usually comes from. Most receipts for the product use this vendor.';
comment on column public.products.list_cost is 'Current list cost per unit (what the company pays). Receipt lines vary slightly from it.';
comment on column public.products.list_price is 'Current list price per unit (what customers pay). Order lines vary slightly from it.';
comment on column public.products.initial_list_cost is 'List cost when the database was created; reset restores it.';
comment on column public.products.initial_list_price is 'List price when the database was created; reset restores it.';

comment on table public.staff_users is 'Generated staff. They never sign in to the web app; MCP servers log in as them with check_login(email, password) to test access. Transactions record which staff user did the work. Data type: none (staff directory). The password columns are hidden from the MCP login.';
comment on column public.staff_users.id is 'Staff user key.';
comment on column public.staff_users.name is 'Full name.';
comment on column public.staff_users.email is 'Login email.';
comment on column public.staff_users.job is 'Sales, Warehouse, Billing, Payables or Executive. The job sets the user''s default locations and data types.';
comment on column public.staff_users.password is 'Plain-text password shown to the admin in the web app. Not readable by the MCP login.';
comment on column public.staff_users.password_hash is 'bcrypt hash checked by check_login(). Not readable by the MCP login.';
comment on column public.staff_users.created_at is 'When seeding created the user.';

comment on table public.staff_user_locations is 'Locations each staff user may see. A user may see a row whose location (see each table''s comment) is in this list.';
comment on column public.staff_user_locations.user_id is 'Staff user.';
comment on column public.staff_user_locations.location_id is 'Location the user may see.';

comment on table public.staff_user_data_types is 'Data types each staff user may see: Inventory, Invoicing, Customer payments or Vendor payments. Each table''s comment names its data type.';
comment on column public.staff_user_data_types.user_id is 'Staff user.';
comment on column public.staff_user_data_types.data_type is 'Data type the user may see.';

comment on table public.customers is 'Customers, created by the generator up to the customer cap and then reused. Data type: Customer payments. Location: any location where the customer has orders.';
comment on column public.customers.id is 'Customer key.';
comment on column public.customers.customer_no is 'Customer number, C- plus the key.';
comment on column public.customers.name is 'Customer name.';
comment on column public.customers.terms is 'Payment terms, e.g. Net 30.';
comment on column public.customers.terms_days is 'Days from invoice date to due date.';
comment on column public.customers.payment_habit is 'On time, Late or Never (leaves some invoices unpaid).';
comment on column public.customers.created_at is 'When the customer was created.';

comment on table public.vendors is 'Vendors, created by the generator up to the vendor cap and then reused. Data type: Vendor payments. Location: any location where the vendor has receipts.';
comment on column public.vendors.id is 'Vendor key.';
comment on column public.vendors.vendor_no is 'Vendor number, V- plus the key.';
comment on column public.vendors.name is 'Vendor name.';
comment on column public.vendors.terms is 'Payment terms, e.g. Net 30.';
comment on column public.vendors.terms_days is 'Days from receipt date to due date.';
comment on column public.vendors.payment_habit is 'How the company pays this vendor: Pay early (all open invoices a few days before due) or When demanded (1-4 weeks late).';
comment on column public.vendors.created_at is 'When the vendor was created.';

comment on table public.stock_levels is 'Current stock per product and location. Available = on_hand - reserved. Data type: Inventory. Location: location_id.';
comment on column public.stock_levels.location_id is 'Location.';
comment on column public.stock_levels.product_id is 'Product.';
comment on column public.stock_levels.on_hand is 'Units physically at the location.';
comment on column public.stock_levels.reserved is 'Units reserved by Open orders; released when the order ships or is canceled.';

comment on table public.inventory_receipts is 'Stock received from a vendor at a location. A receipt is also the supplier invoice the company must pay. Data type: Inventory (receipt) and Vendor payments (amounts owed). Location: location_id.';
comment on column public.inventory_receipts.id is 'Receipt key.';
comment on column public.inventory_receipts.receipt_no is 'Receipt / supplier invoice number, RCV- plus the key.';
comment on column public.inventory_receipts.location_id is 'Location that received the stock.';
comment on column public.inventory_receipts.vendor_id is 'Vendor that shipped it.';
comment on column public.inventory_receipts.received_at is 'When the stock arrived.';
comment on column public.inventory_receipts.received_by is 'Warehouse staff user who received it.';
comment on column public.inventory_receipts.total is 'Amount owed to the vendor.';
comment on column public.inventory_receipts.due_date is 'Payment due date: receipt date plus the vendor''s terms.';
comment on column public.inventory_receipts.amount_paid is 'Total applied by supplier payments so far.';
comment on column public.inventory_receipts.payment_status is 'Open, Partially paid or Paid.';
comment on column public.inventory_receipts.left_out_of_payment is 'True if a batch payment skipped this invoice; it is paid later on its own, usually late.';

comment on table public.receipt_lines is 'One row per product on a receipt. Data type: Inventory. Location: the receipt''s location.';
comment on column public.receipt_lines.receipt_id is 'Receipt.';
comment on column public.receipt_lines.line_no is 'Line number within the receipt.';
comment on column public.receipt_lines.product_id is 'Product received.';
comment on column public.receipt_lines.quantity is 'Units received.';
comment on column public.receipt_lines.unit_cost is 'Cost per unit on this receipt.';

comment on table public.product_price_history is 'Every change to a product''s list cost or list price. Changes happen in the background at random times. Data type: Inventory. Location: none, visible to every user.';
comment on column public.product_price_history.id is 'Change key.';
comment on column public.product_price_history.product_id is 'Product.';
comment on column public.product_price_history.changed_at is 'When the change took effect.';
comment on column public.product_price_history.field is 'list_cost or list_price.';
comment on column public.product_price_history.old_value is 'Value before the change.';
comment on column public.product_price_history.new_value is 'Value after the change.';
comment on column public.product_price_history.change_pct is 'Percentage change, negative for decreases.';

comment on table public.customer_orders is 'One row per customer order. Status: Open (stock reserved) or Backordered (stock short), then Shipped, then Billed when invoiced; Open or Backordered orders can be Canceled. Data type: Invoicing. Location: location_id.';
comment on column public.customer_orders.id is 'Order key.';
comment on column public.customer_orders.order_no is 'Order number, SO- plus the key.';
comment on column public.customer_orders.location_id is 'Location that took and ships the order.';
comment on column public.customer_orders.customer_id is 'Customer.';
comment on column public.customer_orders.ordered_at is 'When the order was entered.';
comment on column public.customer_orders.entered_by is 'Sales staff user who entered it.';
comment on column public.customer_orders.total is 'Sum of the order lines.';
comment on column public.customer_orders.status is 'Open, Backordered, Shipped, Billed or Canceled.';
comment on column public.customer_orders.shipped_at is 'When the order shipped.';
comment on column public.customer_orders.shipped_by is 'Warehouse staff user who shipped it.';
comment on column public.customer_orders.canceled_at is 'When the order was canceled.';
comment on column public.customer_orders.canceled_by is 'Sales staff user who canceled it.';

comment on table public.order_lines is 'One row per product on an order. Data type: Invoicing. Location: the order''s location.';
comment on column public.order_lines.order_id is 'Order.';
comment on column public.order_lines.line_no is 'Line number within the order.';
comment on column public.order_lines.product_id is 'Product ordered.';
comment on column public.order_lines.quantity is 'Units ordered.';
comment on column public.order_lines.unit_price is 'Price per unit charged on this order.';

comment on table public.customer_invoices is 'Invoices for shipped orders; creating one sets the order to Billed. Data type: Invoicing (invoice) and Customer payments (amounts owed). Location: location_id (the order''s location).';
comment on column public.customer_invoices.id is 'Invoice key.';
comment on column public.customer_invoices.invoice_no is 'Invoice number, INV- plus the key.';
comment on column public.customer_invoices.order_id is 'Order being billed (one invoice per order).';
comment on column public.customer_invoices.customer_id is 'Customer.';
comment on column public.customer_invoices.location_id is 'Location of the order.';
comment on column public.customer_invoices.invoice_date is 'When the invoice was created.';
comment on column public.customer_invoices.invoiced_by is 'Billing staff user who created it.';
comment on column public.customer_invoices.total is 'Amount the customer owes.';
comment on column public.customer_invoices.due_date is 'Due date: invoice date plus the customer''s terms.';
comment on column public.customer_invoices.amount_paid is 'Total applied by customer payments so far.';
comment on column public.customer_invoices.payment_status is 'Open, Partially paid or Paid.';
comment on column public.customer_invoices.left_out_of_payment is 'True if the customer skipped this invoice in a batch payment; it is paid later on its own, usually late.';

comment on table public.customer_payments is 'Money received from customers. One payment usually covers several invoices; see customer_payment_lines. Data type: Customer payments. Location: the locations of the invoices it pays.';
comment on column public.customer_payments.id is 'Payment key.';
comment on column public.customer_payments.payment_no is 'Payment number, CP- plus the key.';
comment on column public.customer_payments.customer_id is 'Customer who paid.';
comment on column public.customer_payments.received_at is 'When the payment was received.';
comment on column public.customer_payments.posted_by is 'Billing staff user who posted it.';
comment on column public.customer_payments.amount is 'Total amount received.';

comment on table public.customer_payment_lines is 'How each customer payment is applied to invoices. Data type: Customer payments. Location: the invoice''s location.';
comment on column public.customer_payment_lines.payment_id is 'Customer payment.';
comment on column public.customer_payment_lines.invoice_id is 'Invoice the money was applied to.';
comment on column public.customer_payment_lines.amount is 'Amount applied to that invoice.';

comment on table public.supplier_payments is 'Payments to vendors. One payment usually covers several of the vendor''s receipts; see supplier_payment_lines. Data type: Vendor payments. Location: the locations of the receipts it pays.';
comment on column public.supplier_payments.id is 'Payment key.';
comment on column public.supplier_payments.payment_no is 'Payment number, SP- plus the key.';
comment on column public.supplier_payments.vendor_id is 'Vendor paid.';
comment on column public.supplier_payments.paid_at is 'When the payment was made.';
comment on column public.supplier_payments.paid_by is 'Payables staff user who made it.';
comment on column public.supplier_payments.amount is 'Total amount paid.';

comment on table public.supplier_payment_lines is 'How each supplier payment is applied to receipts (supplier invoices). Data type: Vendor payments. Location: the receipt''s location.';
comment on column public.supplier_payment_lines.payment_id is 'Supplier payment.';
comment on column public.supplier_payment_lines.receipt_id is 'Receipt the money was applied to.';
comment on column public.supplier_payment_lines.amount is 'Amount applied to that receipt.';

comment on table public.change_log is 'Every document and master-record insert and every status or payment update, in order. Select rows with change_id above a value to see what changed since then. Line items and stock moves are summarized in the detail of their document''s entry. Data type: none (system).';
comment on column public.change_log.change_id is 'Sequential change number; strictly increasing.';
comment on column public.change_log.changed_at is 'When the change happened (simulated time for seeded history).';
comment on column public.change_log.table_name is 'Table that changed.';
comment on column public.change_log.record_id is 'Key or document number of the changed row.';
comment on column public.change_log.action is 'Insert or Update.';
comment on column public.change_log.detail is 'Short description of the change.';

comment on function public.check_login(text, text) is 'Checks a staff user''s email and password. Returns one row with the user''s id, name, email, job, location codes and data types for a correct login, and no rows otherwise. Password hashes are never exposed.';
