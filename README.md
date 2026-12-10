# Sim Business

A sample transactional database for building and teaching MCP servers, reports and other tools against realistic data.

It models a small electronics distributor with five locations and 50 products. A generator creates customer orders,
shipments, invoices, customer payments, inventory receipts and vendor payments. They're tied to generated staff and
follow business hours, holidays and each customer's and vendor's payment habits. Seeding fills in years of history,
and the generator can then keep running in real time.

One admin uses the web app to seed, start and stop the generator, browse the data and manage staff. MCP servers
connect straight to PostgreSQL with a read-only login and can log in "as" any generated staff user with
`check_login()` to test access rules.

## Quick start

```bash
cp .env.example .env        # change the passwords
docker compose up -d --build
```

1. Open <http://localhost:8080> and create the admin account.
2. Go to **Seed & reset** and seed history. The defaults are 3 years, 25 staff and 10 transactions per minute at peak,
   which makes about 1.8 million documents. Use 1 year for a quicker first run.
3. Go to **Generator** and press **Start**. It fills in any time since the history ended at full speed, then runs
   in real time. After an app restart it always comes back paused.

Each student can run their own copy, because every instance has its own database.

### Using an existing PostgreSQL server

```bash
DB_CONNECTION="Host=myhost;Port=5432;Database=sim_business;Username=tx_app;Password=..." \
  docker compose -f docker-compose.external.yml up -d --build
```

The database user should own the database. The app creates its tables on startup. If that user can't create roles,
run `docs/mcp-reader.sql` yourself as a superuser.

## Windows app

The same app also builds as one Windows program, `SimBusiness.exe`. It runs in its own window with no
sign-in, and you point it at any PostgreSQL database you can reach.

### Building it

On a Windows PC with the .NET 8 SDK and Node.js 20 or later:

```powershell
powershell -ExecutionPolicy Bypass -File .\build-windows.ps1
```

The result is `publish\windows\SimBusiness.exe`. It's self-contained: PCs that run it don't need .NET
installed. They do need the Microsoft Edge WebView2 Runtime. Windows 11 includes it, and most Windows 10 PCs already
have it. If it's missing, the app offers to open the download page. The GitHub workflow in `.github/workflows`
builds the same .exe on every push.

### Using it

1. The first time it opens, it asks for the PostgreSQL connection: host, port, database, user name, password and SSL
   mode. **Test connection** checks the login and says whether the app can create its tables and the MCP login there.
2. **Save and connect** creates the tables (in an empty database) or upgrades them, then opens the app.
3. Seed and run the generator as in the quick start. **Database** in the sidebar changes the connection.
   Switching databases stops the generator first.

The database user should own the database, or at least be able to create tables in it. To have the app create the
read-only MCP login, the user also needs to be able to create roles; otherwise run `docs/mcp-reader.sql` yourself.

Closing the window while the generator runs asks whether to keep running in the system tray or to stop the generator
and quit. You can tick **Remember my choice**, or set it on the **Database** page. From the tray icon you can open
the window, stop the generator or quit. Quitting always saves the generator's work first. Starting the .exe again
while it's running brings up the open window.

Only one copy of the app can run the generator on a database at a time, whether it's the Windows app or the web
app. Another copy that tries gets a message naming the computer that holds it. The hold expires two minutes after
that copy stops saving, for example if its PC crashed.

Files it keeps:

| What | Where |
|---|---|
| Connection, close setting | `%APPDATA%\SimBusiness\settings.json` (passwords encrypted for your Windows account) |
| Generator settings (optional) | `%APPDATA%\SimBusiness\generator-settings.json` |
| Log | `%LOCALAPPDATA%\SimBusiness\logs\app.log` |

Set `TX_SETTINGS_DIR` to keep the settings somewhere else, or `TX_DEVTOOLS=1` to turn on the browser developer tools.

The app used to be called Transactional Example. On its first start, `SimBusiness.exe` copies the saved connection
and settings from `%APPDATA%\TransactionalExample`, and saved passwords keep working. The default database name is
now `sim_business` (it was `transactional`); a Docker volume created before the rename still holds `transactional`,
so either set `POSTGRES_DB` and the connection string back to that, or start with a fresh volume.

## Connecting an MCP server

| Setting  | Value                                            |
|----------|--------------------------------------------------|
| Host     | `localhost` (or `db` from another container on the compose network) |
| Port     | `5432` (`DB_PORT` in `.env`)                     |
| Database | `sim_business`                                   |
| User     | `mcp_reader` (`MCP_READER_USER`)                 |
| Password | `MCP_READER_PASSWORD` from `.env`                |

The login is read-only. It can read every table in `public` and call `check_login`. It can't change data, read
staff passwords or see the app's own `app` schema.

```sql
-- Log in as a staff user (emails and passwords are on the admin Users screen)
select * from check_login('maria.lopez@example.com', 'abcd-efgh-jkmn');
--  user_id | name | email | job | locations | data_types
-- One row for a correct login, no rows otherwise.
```

Permissions are data, so your MCP server enforces them:

- **Data types:** Inventory, Invoicing, Customer payments, Vendor payments. Each table's comment names its data type.
- **Locations:** each table's comment says where its location comes from. Payments use their invoice's or receipt's
  location; customers and vendors count for every location where they have activity; products are visible to all.
- **Jobs** set the defaults:

  | Job | Data types | Locations |
  |---|---|---|
  | Sales | Inventory, Invoicing | one |
  | Warehouse | Inventory, Invoicing | one |
  | Billing | Invoicing, Customer payments | all |
  | Payables | Inventory, Vendor payments | all |
  | Executive | all four | all |

Every table and column has a comment; read them with `obj_description` and `col_description`. To see what changed
since a point, select from `change_log` where `change_id` is greater than a value you saved.

## What the generator does

Ticks arrive at random intervals that average the **peak rate** (0–600 per minute, default 10). On each tick, each
action's chance is its **odds × its activity level** at that hour, so evenings, weekends and holidays are quiet.

| Action | Who | Rules |
|---|---|---|
| Customer order | Sales at the location | 1–4 lines. **Open** and stock reserved if every line is available at that location; otherwise **Backordered**. |
| Ship order | Warehouse at the location | Oldest Open order first, with a 5% chance of passing over it. Uses the reserved stock. |
| Invoice order | Billing | Oldest Shipped order first. Due date = invoice date + the customer's terms. The order becomes **Billed**. |
| Cancel order | Sales | Only Open or Backordered orders. Releases reserved stock. |
| Customer payment | Billing | Each customer pays on a fixed weekday, covering every invoice due by their habit (on time, late, or never for some invoices). Sometimes an invoice is left out and paid later on its own, and sometimes the last one is paid only in part. |
| Receive inventory | Warehouse at the location | Mon/Wed/Fri mornings. Mostly restocks low or backordered products, usually from the product's typical vendor, then releases backorders that can now be filled. |
| Pay vendors | Payables | Tue/Thu. Pays all of a vendor's receipts a few days before they're due, or 1–4 weeks late for "when demanded" vendors. |

List prices change in the background (on average every 60 days per product, at most 25%, and 80% of changes are
within 4%). Customers are created until the cap of 500 and vendors until the cap of 20, then reused.

Seeding runs the same engine on a simulated clock, one hour at a time, as fast as the machine allows. The same seed
value, end date and settings always produce the same database.

### Changing the behavior

Every number above is a setting. Copy `docs/generator-settings.example.json` to `generator-settings.json` and change
what you need: odds, weekly schedules, levels, holidays, caps, habits and prices. Then mount it, using the commented
lines in `docker-compose.yml`, and restart the app.

## Checking the data

`docs/checks.sql` runs 25 integrity checks: stock, reservations, totals, payment applications, workflow dates,
which staff did what, caps, access, and stock costing (line costs, stock value, FIFO/LIFO layers and their order). Every row should show 0.

```bash
docker compose exec -T db psql -U tx_app -d sim_business < docs/checks.sql
```

## Business profiles and stock costing

Seeding starts by picking a business profile (Seed & reset screen), or creating one. A profile has a name, a company
name, a stock costing method and its own generator settings (time zone, customer and vendor limits, staff per job,
and the full generator-settings.json fields under "Advanced"). Profiles are stored in the database (`app.business_profiles`);
`generator-settings.json` only supplies the starting values for new profiles and for the "Default" profile the app
creates when there are none.

The data keeps the profile it was seeded with until you reset. Its costing method and time zone can't change in
the meantime. `public.company` records the company name and costing method for anyone reading the data.

Costing methods, applied when an order ships:

| Method | Shipped line's cost | Where to see it |
|---|---|---|
| Moving average | The location's average cost for the product, re-averaged by every receipt | `order_lines.cost`, `stock_levels.inventory_value / on_hand` |
| FIFO | The oldest receipt lines with units left | `order_lines.cost`, `order_line_costs` (which receipt lines), `receipt_lines.qty_remaining` |
| LIFO | The newest receipt lines with units left | same as FIFO |

"Layered" costing in many systems is a moving average; pick Moving average for that. Data seeded before profiles
existed gets the Default profile (moving average), its stock valued at list cost, and no cost on lines shipped earlier.

```sql
-- Margin per shipped line, and (FIFO/LIFO) the receipts each line drew from
select l.order_id, l.line_no, l.quantity, l.unit_price, l.unit_cost, l.cost,
       l.quantity * l.unit_price - l.cost as margin
  from public.order_lines l where l.cost is not null;
select * from public.order_line_costs where order_id = 1234;
```

## Using a custom schema

By default the sample data goes in `public` and the app's own tables (admin accounts, generator state, migrations)
in `app`. To keep a copy you can throw away, enter a schema name on the Database screen (Windows app) or set
`Database__Schema` (web/Docker). A schema `sim` puts the sample data in `sim` and the app's tables in `sim_app`.
To start over, stop the app and run `drop schema sim, sim_app cascade;`. Dropping only `sim` also works: on the next
connect the app sees it has no tables and recreates `sim_app` too, which deletes the admin accounts kept there.
MCP servers then query `sim.customers`, `sim.check_login(...)` and so on.

`tests/Tx.DevCheck` takes `--schema=<name>` and `--costing=FIFO` (or LIFO, Moving average) too. `docs/checks.sql` names `public`, so for a custom schema replace
`public.` with `<name>.` before running it.

## Project layout

```
src/Tx.Core/          Schema (SQL migrations), generator engine, settings, database interface
src/Tx.Data.Npgsql/   Production database driver (Npgsql)
src/Tx.Data.Psql/     Test driver that runs SQL through the psql client (no NuGet needed)
src/Tx.Server/        The app server: API, background generator service, desktop connection settings
src/Tx.Web/           Web host (Docker): runs Tx.Server and serves the web app
src/Tx.Desktop/       Windows host: WinForms + WebView2 window around the same server and UI
web/                  React + TypeScript front end (Vite)
tests/Tx.DevCheck/    Seeds a short history through the psql driver for quick checks
docs/                 Integrity checks, MCP login SQL, example generator settings
```

### Developing locally

```bash
# API (needs a PostgreSQL you can reach)
cd src/Tx.Web
ConnectionStrings__Main="Host=localhost;Port=5432;Database=sim_business;Username=tx_app;Password=..." \
Mcp__ReaderPassword=mcp-dev ASPNETCORE_URLS=http://127.0.0.1:5080 dotnet run

# Front end with hot reload (proxies /api to :5080)
cd web && npm install && npm run dev
```

`dotnet build -p:UsePsql=true` builds the web app with the psql test driver instead of Npgsql.

To try the Windows app's screens without Windows, run the web host with `TX_DESKTOP_MODE=true`,
`TX_SETTINGS_DIR=<folder>` and `TX_LAUNCH_TOKEN=<secret>` set, then open `http://127.0.0.1:5080/?launch=<secret>`.
`Tx.Desktop` itself builds only with a .NET SDK that includes Windows Desktop support.

## Not in this version yet

- Customer returns and credit memos, vendor returns and vendor credits
- The data-quality options (near-duplicates, missing values, overpayments)
- The IBM i–style `legacy` schema of views
- Settings screens in the web app. Settings come from `generator-settings.json` for now.
