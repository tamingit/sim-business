-- Sim Business: core schema.
-- Sample data lives in the public schema (readable by the MCP login).
-- App internals (admin accounts, generator state) live in the app schema (not readable by the MCP login).

create extension if not exists pgcrypto;
create schema if not exists app;

-- ---------------------------------------------------------------------------
-- App internals
-- ---------------------------------------------------------------------------
create table app.admin_users (
    id            serial primary key,
    email         text not null unique,
    password_hash text not null,
    created_at    timestamptz not null default now(),
    last_sign_in  timestamptz
);

create table app.generator_state (
    id          int primary key default 1 check (id = 1),
    rate        int not null default 10 check (rate between 0 and 600),
    sim_clock   timestamptz,
    seed_value  text,
    history_from timestamptz
);
insert into app.generator_state (id) values (1);

-- ---------------------------------------------------------------------------
-- Reference data
-- ---------------------------------------------------------------------------
create table public.locations (
    id    smallint primary key,
    code  text not null unique,
    name  text not null,
    city  text not null
);

create table public.products (
    id                 int primary key,
    sku                text not null unique,
    name               text not null,
    description        text not null,
    typical_vendor     text not null,
    list_cost          numeric(12,2) not null check (list_cost > 0),
    list_price         numeric(12,2) not null check (list_price > 0),
    initial_list_cost  numeric(12,2) not null,
    initial_list_price numeric(12,2) not null
);

-- ---------------------------------------------------------------------------
-- Staff (generated users)
-- ---------------------------------------------------------------------------
create table public.staff_users (
    id            int primary key,
    name          text not null,
    email         text not null unique,
    job           text not null check (job in ('Sales','Warehouse','Billing','Payables','Executive')),
    password      text not null,
    password_hash text not null,
    created_at    timestamptz not null
);

create table public.staff_user_locations (
    user_id     int not null references public.staff_users(id) on delete cascade,
    location_id smallint not null references public.locations(id),
    primary key (user_id, location_id)
);

create table public.staff_user_data_types (
    user_id   int not null references public.staff_users(id) on delete cascade,
    data_type text not null check (data_type in ('Inventory','Invoicing','Customer payments','Vendor payments')),
    primary key (user_id, data_type)
);

-- ---------------------------------------------------------------------------
-- Customers and vendors
-- ---------------------------------------------------------------------------
create table public.customers (
    id            int primary key,
    customer_no   text generated always as ('C-' || id) stored,
    name          text not null,
    terms         text not null,
    terms_days    int not null,
    payment_habit text not null check (payment_habit in ('On time','Late','Never')),
    created_at    timestamptz not null
);

create table public.vendors (
    id            int primary key,
    vendor_no     text generated always as ('V-' || id) stored,
    name          text not null unique,
    terms         text not null,
    terms_days    int not null,
    payment_habit text not null check (payment_habit in ('Pay early','When demanded')),
    created_at    timestamptz not null
);

-- ---------------------------------------------------------------------------
-- Inventory
-- ---------------------------------------------------------------------------
create table public.stock_levels (
    location_id smallint not null references public.locations(id),
    product_id  int not null references public.products(id),
    on_hand     int not null default 0,
    reserved    int not null default 0,
    primary key (location_id, product_id),
    check (on_hand >= 0 and reserved >= 0 and reserved <= on_hand)
);

create table public.inventory_receipts (
    id                  bigint primary key,
    receipt_no          text generated always as ('RCV-' || id) stored,
    location_id         smallint not null references public.locations(id),
    vendor_id           int not null references public.vendors(id),
    received_at         timestamptz not null,
    received_by         int not null references public.staff_users(id),
    total               numeric(14,2) not null,
    due_date            date not null,
    amount_paid         numeric(14,2) not null default 0,
    payment_status      text not null check (payment_status in ('Open','Partially paid','Paid')),
    left_out_of_payment boolean not null default false
);
create index inventory_receipts_unpaid on public.inventory_receipts (vendor_id) where payment_status <> 'Paid';

create table public.receipt_lines (
    receipt_id bigint not null references public.inventory_receipts(id) on delete cascade,
    line_no    smallint not null,
    product_id int not null references public.products(id),
    quantity   int not null check (quantity > 0),
    unit_cost  numeric(12,2) not null,
    primary key (receipt_id, line_no)
);

create table public.product_price_history (
    id         bigint primary key,
    product_id int not null references public.products(id),
    changed_at timestamptz not null,
    field      text not null check (field in ('list_cost','list_price')),
    old_value  numeric(12,2) not null,
    new_value  numeric(12,2) not null,
    change_pct numeric(6,2) not null
);

-- ---------------------------------------------------------------------------
-- Orders and invoicing
-- ---------------------------------------------------------------------------
create table public.customer_orders (
    id          bigint primary key,
    order_no    text generated always as ('SO-' || id) stored,
    location_id smallint not null references public.locations(id),
    customer_id int not null references public.customers(id),
    ordered_at  timestamptz not null,
    entered_by  int not null references public.staff_users(id),
    total       numeric(14,2) not null,
    status      text not null check (status in ('Open','Backordered','Shipped','Billed','Canceled')),
    shipped_at  timestamptz,
    shipped_by  int references public.staff_users(id),
    canceled_at timestamptz,
    canceled_by int references public.staff_users(id)
);
create index customer_orders_active on public.customer_orders (status) where status in ('Open','Backordered','Shipped');

create table public.order_lines (
    order_id   bigint not null references public.customer_orders(id) on delete cascade,
    line_no    smallint not null,
    product_id int not null references public.products(id),
    quantity   int not null check (quantity > 0),
    unit_price numeric(12,2) not null,
    primary key (order_id, line_no)
);

create table public.customer_invoices (
    id                  bigint primary key,
    invoice_no          text generated always as ('INV-' || id) stored,
    order_id            bigint not null unique references public.customer_orders(id),
    customer_id         int not null references public.customers(id),
    location_id         smallint not null references public.locations(id),
    invoice_date        timestamptz not null,
    invoiced_by         int not null references public.staff_users(id),
    total               numeric(14,2) not null,
    due_date            date not null,
    amount_paid         numeric(14,2) not null default 0,
    payment_status      text not null check (payment_status in ('Open','Partially paid','Paid')),
    left_out_of_payment boolean not null default false
);
create index customer_invoices_unpaid on public.customer_invoices (customer_id) where payment_status <> 'Paid';

-- ---------------------------------------------------------------------------
-- Payments
-- ---------------------------------------------------------------------------
create table public.customer_payments (
    id          bigint primary key,
    payment_no  text generated always as ('CP-' || id) stored,
    customer_id int not null references public.customers(id),
    received_at timestamptz not null,
    posted_by   int not null references public.staff_users(id),
    amount      numeric(14,2) not null check (amount > 0)
);

create table public.customer_payment_lines (
    payment_id bigint not null references public.customer_payments(id) on delete cascade,
    invoice_id bigint not null references public.customer_invoices(id),
    amount     numeric(14,2) not null check (amount > 0),
    primary key (payment_id, invoice_id)
);
create index customer_payment_lines_invoice on public.customer_payment_lines (invoice_id);

create table public.supplier_payments (
    id         bigint primary key,
    payment_no text generated always as ('SP-' || id) stored,
    vendor_id  int not null references public.vendors(id),
    paid_at    timestamptz not null,
    paid_by    int not null references public.staff_users(id),
    amount     numeric(14,2) not null check (amount > 0)
);

create table public.supplier_payment_lines (
    payment_id bigint not null references public.supplier_payments(id) on delete cascade,
    receipt_id bigint not null references public.inventory_receipts(id),
    amount     numeric(14,2) not null check (amount > 0),
    primary key (payment_id, receipt_id)
);
create index supplier_payment_lines_receipt on public.supplier_payment_lines (receipt_id);

-- ---------------------------------------------------------------------------
-- Change log
-- ---------------------------------------------------------------------------
create table public.change_log (
    change_id  bigint generated by default as identity primary key,
    changed_at timestamptz not null,
    table_name text not null,
    record_id  text not null,
    action     text not null check (action in ('Insert','Update')),
    detail     text
);

-- ---------------------------------------------------------------------------
-- Login check for MCP servers
-- ---------------------------------------------------------------------------
create or replace function public.check_login(p_email text, p_password text)
returns table (user_id int, name text, email text, job text, locations text[], data_types text[])
language sql
stable
security definer
set search_path = public, pg_temp
as $$
    select u.id, u.name, u.email, u.job,
           array(select l.code from public.staff_user_locations ul
                   join public.locations l on l.id = ul.location_id
                  where ul.user_id = u.id order by l.code),
           array(select d.data_type from public.staff_user_data_types d
                  where d.user_id = u.id order by d.data_type)
      from public.staff_users u
     where lower(u.email) = lower(p_email)
       and u.password_hash = crypt(p_password, u.password_hash)
$$;
