# MultiLedger — Multi-tenant Web Accounting

C# (ASP.NET Core 10, EF Core) API + React 19 (Vite, TypeScript) client.

Each **customer** (an organization, called a *tenant* in the code) has 1–100 users and its own fully isolated books:
estimating, invoicing, purchase orders, payment processing (incoming and outgoing), general journal,
general ledger / trial balance and data exports.

## Quick start (VS Code)

Prerequisites: .NET 10 SDK, Node.js 26+.

```powershell
cd client; npm ci; cd ..
./scripts/dev.ps1          # API on :5170 + Vite on :5173 (opens two windows)
```

Or in VS Code: **Run and Debug → "Full stack (API + Client)"**. Browse to http://localhost:5173, click
**Create an organization**, then sign in with the organization ID, email and password.

| Task (Ctrl+Shift+P → *Run Task*) | What it does |
|---|---|
| `build` | Builds the solution |
| `test: all` | Backend + frontend tests (same gate the deploy script uses) |
| `api: watch` / `client: dev server` | Hot-reload dev servers |
| `deploy: local` / `deploy: stop local` | Test → build → deploy to this machine |

`src/MultiLedger.Api/MultiLedger.Api.http` has sample requests for the REST Client extension.

## Project layout

```
src/MultiLedger.Domain          Entities and business rules (double-entry validation, invoice/estimate lifecycles)
src/MultiLedger.Infrastructure  EF Core DbContext with tenant isolation, services, JWT, payment gateway, CSV/ZIP export
src/MultiLedger.Api             Controllers, auth, tenant middleware, error handling, SPA hosting
tests/MultiLedger.Tests         xUnit: domain unit tests, tenant-isolation tests, service tests, HTTP integration tests
client/                         React app (Vitest + Testing Library tests in src/test)
scripts/                        test / build / deploy / dev scripts (PowerShell + bash)
Dockerfile, docker-compose.yml  Container build (tests run inside the build) and runtime
.github/workflows/ci.yml        CI: run all tests, then build the package
```

## How customer data is isolated

Shared database, shared schema, with a `TenantId` on every tenant-owned row. Isolation is enforced independently at several layers:

1. **The tenant comes only from the signed JWT.** No endpoint accepts a tenant id in a URL, body or header.
   `TenantResolutionMiddleware` sets a per-request `TenantContext` from the token. Once set, the context cannot be switched to another tenant.
2. **Every request re-checks the token against the database.** If the user isn't active in the tenant the token names, the request gets 401. Roles are read from the database, so demotions and deactivations take effect immediately.
3. **Read isolation:** EF Core global query filters (`TenantId == current tenant`) apply to every `ITenantOwned` entity. With no tenant context, queries return nothing.
4. **Write isolation:** `AppDbContext.SaveChanges` stamps new rows with the current tenant. It throws `TenantAccessViolationException` (HTTP 403, logged as a security event) for any of these:
   - an insert, update or delete of another tenant's row
   - a change to a row's `TenantId`
   - any write with no tenant context
5. **Cross-references are validated.** Every referenced record is looked up through the filtered context: clients, vendors, estimates, invoices, purchase orders and accounts. That covers invoices, purchase orders, journal lines, payments and payment links. A foreign id behaves exactly like a non-existent one (404).
6. **Exports** go through the same filtered context, so a file can only contain the requesting tenant's data.

`tests/MultiLedger.Tests/Unit/TenantIsolationTests.cs` and `Integration/ApiTests.cs` prove each of these: reading, modifying, deleting, inserting into or referencing another tenant's data fails. They also cover forged tokens and exports.

## Accounting behaviour

- **Chart of accounts** is seeded per tenant. The system accounts are Cash, Accounts Receivable, Sales Revenue, Sales Tax Payable and Customer Deposits.
  A tenant created before a system account existed gets it added automatically the first time it's needed.
- **Estimates:** Draft → Sent → Accepted/Rejected → Converted (creates a draft invoice linked to the estimate).
- **Invoices:** Draft (editable) → Issued → Partially Paid → Paid. Void is also possible.
  - *Issue* posts Dr A/R, Cr Revenue and Cr Sales Tax.
  - *Void* posts a reversing entry. An invoice with payments applied cannot be voided.
  - An invoice **may optionally link to an estimate** for the same client, chosen or cleared while it's a draft. Several invoices can bill one estimate (e.g. progress billing).
- **Vendors and purchase orders:** Draft (editable) → Issued → Partially Paid → Paid. A PO can be cancelled while unpaid.
  - Each PO has a vendor and a charge account (an expense, or a non-cash asset such as equipment).
  - A PO **may optionally link to an estimate** (e.g. materials ordered for a quoted job).
  - POs are commitments and **don't post to the ledger**. The dashboard shows open POs and the unpaid commitment.
- **Payments** are **incoming** (received) or **outgoing** (paid out). Methods are cash, check, bank transfer or card. Links are optional:

  | Payment | Posting |
  |---|---|
  | Incoming, linked to an invoice | Dr Cash / Cr A/R (updates the invoice balance) |
  | Incoming, not linked | Dr Cash / Cr Customer Deposits, or another account you choose; payer client is optional |
  | Outgoing, linked to a PO | Dr PO's account (or one you choose) / Cr Cash (updates the PO balance) |
  | Outgoing, not linked | Dr the account you choose / Cr Cash; payee vendor is optional |

  - **Linking later:** an unlinked payment can be linked to an invoice or PO afterwards (Payments → *Apply to invoice* / *Link to PO*). It's applied to the document's balance, and a reclassifying journal entry is posted if it was first booked to a different account. For example, a customer deposit moves from Customer Deposits to A/R.
  - Overpaying an invoice or PO is rejected. Incoming payments can't reference vendors or POs, and outgoing payments can't reference clients or invoices.
  - **Card handling:** incoming card payments go through `IPaymentGateway` using a processor *token*, never a card number. A declined card is recorded as Failed and doesn't touch the ledger. Outgoing card payments (company card) are simply recorded.
- **General journal:** balanced manual entries, saved as drafts and then posted. Posted entries are immutable; corrections are made by reversal.
- **General ledger:** per-account detail with opening and running balances, a trial balance as of any date, and a dashboard.
- **Exports:** CSV per dataset or a ZIP of everything (with a manifest). Values are protected against spreadsheet formula injection.
- **Financial statements** (Reports page, all roles; `GET /api/reports/{report}?from=&to=&columns=&format=`):
  - **Reports:**
    - Balance sheet (at the end date, or at the end of each month, quarter or year)
    - Income statement (the period against the same period last year, with % of revenue)
    - Profit and loss (by month, quarter or year, with a total)
    - Cash flow statement (indirect method, reconciled to cash)
  - **Formats:**
    - PDF: US Letter, Carlito font embedded, up to 14 columns.
    - Excel: formatted, with a Review sheet.
    - CSV: one header row, plain invariant numbers, UTF-8 with a byte-order mark. It opens in Excel and imports into Google Sheets.
  - **Problem checks:** major problems are highlighted and listed, for example the balance sheet not balancing, negative equity or cash, unusual balances, losses, low liquidity, unposted entries, and receivables more than 90 days overdue.
  - **Account classification** uses the account codes: assets 1500 and up are property and equipment (investing), liabilities 2500 and up are long-term (financing), and expenses 5000–5999 are cost of goods sold.
  - **PDF library:** PDFsharp/MigraDoc is pinned to **6.2.4, the last MIT-licensed release**. Later releases are AGPL, so don't upgrade it without a licence review.
- **Payroll:**
  - Hourly employees each have a pay rate (cost) and a bill rate (value of a billable hour).
  - Timecards record hours per employee per day. Billable time is charged to a job (an accepted estimate). Each timecard keeps the pay rate in effect when it was entered.
  - A payroll run pays all unpaid time through the end of its period, so late entries are paid in the next run. Paid time is locked.
  - **Withholding** (`PayrollCalculator`, tables in `TaxTables`, 2026). Each item is built into the code as a rule:
    - **Federal income tax:** IRS Pub 15-T percentage method for automated payroll. 2020+ W-4s use filing status, the Step 2 checkbox, the Step 3 credit and Step 4 adjustments. 2019-and-earlier W-4s use allowances at $4,300 each (the computational bridge).
    - **Social Security:** 6.2% on wages up to $184,500.
    - **Medicare:** 1.45%, plus 0.9% on wages over $200,000.
    - **State income tax:** Oregon's published formula (150-206-436: allowances, federal-tax subtraction and phase-outs), a flat rate for other states, or none.
    - **Other employee taxes:** configurable percentages with optional wage bases, for example the Oregon transit tax (0.1%) and Paid Leave Oregon (0.6%).
    - **Other years:** if a year's tables aren't built in, the nearest year's are used and payroll warns.
  - **401(k):** each employee defers a percent of pay or a fixed amount per pay period.
    - **Deferral limits:** deferrals stop at the 2026 limit of $24,500, plus catch-up of $8,000 at age 50+ or $11,250 at ages 60–63.
    - **Match:** the employer matches a percent of deferrals, capped by **pay group**. Employees are ranked by full-time annual pay into any number of equal groups (quartiles, quintiles, …), each with its own cap as a percent of pay.
    - **Other limits:** the match respects the $72,000 limit on total contributions and the $360,000 compensation limit.
    - **Warnings:** shown when an election would exceed a limit (on the employee and in settings), when payroll reduces a deferral or match, when catch-up must be Roth, and when higher-paid groups get bigger caps (nondiscrimination risk).
  - **Posting:**
    - Debits: 5100 Direct Labor and 6100 Wages Expense (gross pay), 6150 Payroll Tax Expense (employer FICA), 6160 401(k) Match Expense.
    - Credits: Cash (net pay), 2310 Federal Payroll Taxes Payable, 2320 State Withholding Payable, 2330 Other Payroll Taxes Payable, 2340 401(k) Contributions Payable.
    - To pay the liabilities, record outgoing payments charged to those accounts.
  - **Pay stubs** for every employee in every payroll run (Payroll runs, then View): earnings by job and other time, each deduction and tax, employer-paid match and taxes, and taxable wages, each with this-period and year-to-date amounts. They are built from the stored run, so they always match what was posted. Download one employee's stub or the whole run as a PDF (one page per employee). Runs from before withholding show gross pay with nothing withheld.
  - **W-2s** are generated per tax year from the paychecks dated in that year and stored; regenerating replaces them. PDFs are substitute employee copies (B, C, 2) with the SSN truncated. Only the last four SSN digits are ever stored. Copy A must be filed with the SSA separately.
  - The Payroll page also shows billable hours and utilization per employee, and job costs: price against purchase orders and labor.
  - Payroll is visible to admins and accountants only. Payroll settings and W-2 generation are admin-only.
- **Roles:**
  - Admin: everything, including users. Limited to 100 users per tenant; the last active admin is protected.
  - Accountant: read/write, exports and payroll.
  - Viewer: read-only (no payroll).

## Testing

```powershell
./scripts/test.ps1            # Windows (add -Coverage for coverage)
./scripts/test.sh             # Linux/macOS
```

Results are written to `artifacts/test-results` (TRX + JUnit).

## Deployment

Every deploy target **runs the full test suite first and aborts if anything fails**. It then builds the
React client, publishes the API, bundles the client into `wwwroot`, deploys, and smoke-tests `/health` and the web client.

```powershell
./scripts/deploy.ps1 -Target Local                     # http://localhost:5080 (stop: ./scripts/stop-local.ps1)
./scripts/deploy.ps1 -Target IIS -Port 8080            # elevated prompt + ASP.NET Core Hosting Bundle
./scripts/deploy.ps1 -Target Azure -ResourceGroup rg-ml -AppName multiledger-prod -SqlConnectionString "<conn>"
./scripts/deploy.sh local | docker                      # Linux/macOS
```

- On first deploy, a random JWT signing key is generated: in `appsettings.Production.json` for Local/IIS, or as an Azure app setting. It is preserved on later deploys. The database (`App_Data/`) is never overwritten.
- **Database:** SQLite by default. Pass `-SqlConnectionString` (or set `Database__Provider=SqlServer` and `ConnectionStrings__Default`) to use SQL Server or Azure SQL, which is recommended for production.
- **TLS:** the Local target serves plain HTTP on localhost. In production, terminate HTTPS in IIS, Azure or a reverse proxy; HSTS and HTTPS redirection are on outside Development.

### Public test server (VPS + Docker + Caddy HTTPS)

A small Linux VM (2–4 GB RAM) with Docker installed is enough for a few testers. Caddy
(`docker-compose.caddy.yml`, `deploy/Caddyfile`) handles HTTPS with automatic Let's Encrypt
certificates and is the only service exposed to the internet.

1. Point a DNS record (e.g. `ledger-test.example.com`) at the server. Open TCP 80/443 and UDP 443 in the firewall.
2. Copy the repo to the server (e.g. `/opt/multiledger`) and create `.env`:
   ```
   JWT_SIGNING_KEY=<output of: openssl rand -base64 48>
   # Needed to create organizations (Register page). Leave empty to block creating organizations entirely.
   REGISTRATION_CODE=<output of: openssl rand -hex 16>
   SITE_DOMAIN=ledger-test.example.com
   COMPOSE_FILE=docker-compose.yml:docker-compose.caddy.yml
   # Only these IPs/CIDRs (space-separated) can use the site; others get 403. "0.0.0.0/0 ::/0" allows everyone.
   ALLOWED_IPS="203.0.113.10 198.51.100.25"
   # Optional: run the image built by GitHub Actions instead of building on the server
   # (needs `docker login ghcr.io` with a read:packages token). Then use `docker compose pull && docker compose up -d`.
   MULTILEDGER_IMAGE=ghcr.io/<owner>/multiledger:latest
   ```
3. `docker compose up -d --build`. Tests run during the build, so a failing build leaves the running version in place.
4. Check `https://ledger-test.example.com/health`. Use `docker compose logs -f caddy` if the certificate isn't issued.
5. Schedule backups: `crontab -e` →
   `15 3 * * * bash /opt/multiledger/scripts/backup.sh >> /var/log/multiledger-backup.log 2>&1`

To allow another tester, add their IP to `ALLOWED_IPS` in `.env` and run `docker compose up -d caddy`.
A tester can find their IP by searching "what is my IP". Home IPs can change, and when a tester's does,
they'll get the 403 page until you update the list.

To update, copy or pull the new code and run `docker compose up -d --build` again.

**Backups** (`scripts/backup.sh`) are safe while the app runs. Each one is checked with `PRAGMA integrity_check`
and gzipped to `/var/backups/multiledger` (override with `BACKUP_DIR`). Backups older than `KEEP_DAYS` (14) are deleted.
Set `BACKUP_RCLONE_REMOTE` to also copy each backup off the server with rclone.

**Restore** a backup (this replaces the current database):
```bash
cd /opt/multiledger
docker compose stop multiledger
gunzip -c /var/backups/multiledger/multiledger-<timestamp>.db.gz > /tmp/restore.db
docker run --rm --volumes-from "$(docker compose ps -aq multiledger)" -v /tmp/restore.db:/restore.db:ro alpine:3 sh -c \
  'cd /app/App_Data && rm -f multiledger.db-wal multiledger.db-shm && cp /restore.db multiledger.db && chown "$(stat -c %u:%g .)" multiledger.db'
docker compose start multiledger && rm /tmp/restore.db
```

**Sample data** for demos and testing. This fills an organization that has no estimates, invoices, purchase orders, payments, journal entries or employees yet (existing clients and vendors are left as they are) with history for a small remodeling contractor:
- 36 clients, 4 vendors and 6 hourly employees
- 5–10 estimates a month, 75% accepted
- purchase orders for materials (10–30% of each job's price) and crew time (labor 50–60%), so jobs average about 30% profit
- invoices, customer and vendor payments, and biweekly payroll

It runs through the app's own services on a simulated clock, so the books balance and numbering is sequential. The same seed gives the same data. Back up first:
```bash
cd /opt/multiledger && bash scripts/backup.sh
docker compose stop multiledger
docker compose run --rm --no-deps multiledger seed-sample-data --org <organization-id> [--months 48] [--seed 20261118] [--replace]
docker compose start multiledger
```

### Configuration reference

| Setting | Default | Notes |
|---|---|---|
| `Jwt__SigningKey` | *(required)* | ≥ 32 bytes. The app refuses to start without it. |
| `Jwt__ExpiryMinutes` | 480 | |
| `Database__Provider` | `Sqlite` | `Sqlite` or `SqlServer` |
| `ConnectionStrings__Default` | `Data Source=App_Data/multiledger.db` | |
| `Registration__Code` | *(empty)* | Secret needed to create an organization. If empty, nobody can create one. |
| `Registration__Open` | `false` | `true` lets anyone create an organization without a code. On in Development only. |
| `RateLimiting__AuthPermitPerMinute` | 20 | Per-IP limit on login/register |
| `Security__UseHttpsRedirection` | `true` | |

## Before going to production

- **Schema migrations:** the schema is created with `EnsureCreated`, which **cannot upgrade an existing database**.
  At startup the app checks every table and column. If the database predates the current schema, startup fails with a clear "schema is out of date" error rather than failing mid-request.
  **Added columns** are handled by `SchemaUpgrades` (`src/MultiLedger.Infrastructure/Data/SchemaUpgrades.cs`). Startup adds any listed column that is missing, with a default value, on SQLite and SQL Server, and existing data is kept.
  When you add a property to an entity, add its column to that list, or startup will fail on existing databases. Back up the database before deploying a schema change.
  Anything else (renames, removals, type changes, new tables) needs EF Core migrations (`dotnet ef migrations add Initial`) applied in the deploy pipeline. Switch to migrations before making such a change.
- **Real card processor:** replace `SimulatedPaymentGateway` with a real `IPaymentGateway` implementation (e.g. Stripe PaymentIntents). Store its secret in configuration, use its client SDK (Stripe Elements) to tokenize cards in the browser, and add refunds and webhook reconciliation.
- **More features:** add paging to the list endpoints for large tenants, an audit log, and password reset by email.
