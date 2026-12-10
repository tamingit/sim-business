-- Business profiles and stock costing.
-- A profile (company name, costing method, generator settings) is picked when seeding; the data set records it
-- and keeps it until reset. Each shipped order line gets its cost; FIFO and LIFO also record which receipt
-- lines (cost layers) it used.

create table app.business_profiles (
    id             serial primary key,
    name           text not null unique,
    company_name   text not null,
    costing_method text not null check (costing_method in ('Moving average','FIFO','LIFO')),
    settings       jsonb not null default '{}',
    created_at     timestamptz not null default now(),
    updated_at     timestamptz not null default now()
);

alter table app.generator_state add column profile_id int references app.business_profiles(id);

-- The profile the current data was seeded with, for anyone reading the data (MCP servers included).
create table public.company (
    id             int primary key default 1 check (id = 1),
    name           text not null,
    costing_method text not null check (costing_method in ('Moving average','FIFO','LIFO')),
    profile_name   text not null,
    seeded_at      timestamptz not null
);

-- Value of the units on hand at their cost. Data from before costing starts at list cost.
alter table public.stock_levels add column inventory_value numeric(14,2) not null default 0;
update public.stock_levels s set inventory_value = s.on_hand * p.list_cost from public.products p where p.id = s.product_id;

-- FIFO and LIFO: units of the receipt line not yet shipped (a cost layer). Null under moving average.
alter table public.receipt_lines add column qty_remaining int check (qty_remaining between 0 and quantity);
create index receipt_lines_open_layers on public.receipt_lines (product_id) where qty_remaining > 0;

-- Cost of goods sold, set when the order ships.
alter table public.order_lines add column unit_cost numeric(12,4);
alter table public.order_lines add column cost numeric(14,2);

-- FIFO and LIFO: the receipt lines each shipped order line drew its units from.
create table public.order_line_costs (
    order_id        bigint not null,
    line_no         smallint not null,
    receipt_id      bigint not null,
    receipt_line_no smallint not null,
    quantity        int not null check (quantity > 0),
    unit_cost       numeric(12,2) not null,
    primary key (order_id, line_no, receipt_id, receipt_line_no),
    foreign key (order_id, line_no) references public.order_lines (order_id, line_no) on delete cascade,
    foreign key (receipt_id, receipt_line_no) references public.receipt_lines (receipt_id, line_no)
);
create index order_line_costs_receipt on public.order_line_costs (receipt_id, receipt_line_no);

comment on table app.business_profiles is 'Saved business profiles: company name, stock costing method and generator settings. One is picked when seeding.';
comment on column app.business_profiles.settings is 'Generator settings (the same fields as generator-settings.json).';
comment on column app.generator_state.profile_id is 'The profile the current data was seeded with; cleared by reset.';

comment on table public.company is 'The company this data belongs to and how it costs its stock. One row, written when the history is seeded. Data type: none (company-wide).';
comment on column public.company.costing_method is 'Moving average (average cost per location and product), FIFO (oldest receipts first) or LIFO (newest receipts first).';
comment on column public.company.profile_name is 'The business profile the data was generated with.';
comment on column public.company.seeded_at is 'When the generated history starts.';

comment on column public.stock_levels.inventory_value is 'Cost of the units on hand. Under moving average, inventory_value / on_hand is the current average unit cost.';
comment on column public.receipt_lines.qty_remaining is 'FIFO and LIFO: units from this receipt line still on hand (its cost layer). Null under moving average.';
comment on column public.order_lines.unit_cost is 'Cost per unit, set when the order ships (cost / quantity). Null until shipped.';
comment on column public.order_lines.cost is 'Cost of goods sold for the line, set when the order ships by the company''s costing method. Null until shipped.';

comment on table public.order_line_costs is 'FIFO and LIFO: which receipt lines each shipped order line used, and how many units at what cost. Empty under moving average. Data type: Invoicing. Location: the order''s location.';
comment on column public.order_line_costs.receipt_line_no is 'Line of the inventory receipt the units came from.';
comment on column public.order_line_costs.quantity is 'Units taken from that receipt line.';
comment on column public.order_line_costs.unit_cost is 'The receipt line''s unit cost.';
