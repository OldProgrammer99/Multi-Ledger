using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Payroll;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Payments;
using MultiLedger.Infrastructure.Services;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.SampleData;

public sealed record SampleDataOptions(string OrganizationSlug, int Months = 48, int Seed = 20261118)
{
    public const int MaxMonths = 120;
}

public sealed record SampleDataSummary(
    string Organization, DateOnly From, DateOnly To,
    int Clients, int Vendors, int Employees, int Estimates, int Accepted, int Rejected, int Pending,
    int JobsCompleted, int JobsInProgress, int Invoices, int PurchaseOrders, int Payments, int Timecards, int PayrollRuns,
    decimal Revenue, decimal AverageJobMargin, decimal MinJobMargin, decimal MaxJobMargin,
    decimal AverageMaterialsShare, decimal AverageLaborShare, decimal Utilization, decimal LowestCash, decimal EndingCash);

/// <summary>
/// Fills an organization that has no business data yet with realistic history for a small remodeling
/// contractor: clients, four vendors, six hourly employees, 5–10 estimates a month (75% accepted), purchase
/// orders for materials (10–30% of the price), crew time on each job (labor cost 50–60% of the price, aiming
/// for a 30% job profit), invoices, customer and vendor payments, and biweekly payroll.
///
/// Everything is created through the app's own services on a simulated clock that steps through each day in
/// order, so numbering, dates and journal postings are exactly what normal use would produce. Deterministic
/// for a given seed and end date.
/// </summary>
public sealed class SampleDataGenerator(DbContextOptions<AppDbContext> dbOptions, TimeProvider clock)
{
    private const decimal OwnerInvestment = 125_000m;
    private const decimal HoursPerDay = 8m;
    private const decimal TargetProfit = 0.30m;
    private const decimal AcceptRate = 0.75m;

    private readonly SimulatedClock _sim = new();
    private Random _rng = new();
    private TenantContext _tenant = new();

    public async Task<SampleDataSummary> GenerateAsync(SampleDataOptions options, CancellationToken ct = default)
    {
        if (options.Months is < 1 or > SampleDataOptions.MaxMonths)
            throw new DomainException($"Months must be between 1 and {SampleDataOptions.MaxMonths}.");
        _rng = new Random(options.Seed);

        Guid tenantId;
        string orgName;
        await using (var lookup = new AppDbContext(dbOptions, new TenantContext()))
        {
            var slug = options.OrganizationSlug.Trim().ToLowerInvariant();
            var tenant = await lookup.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Slug == slug, ct)
                ?? throw new DomainException($"No organization with ID '{options.OrganizationSlug}'.");
            tenantId = tenant.Id;
            orgName = tenant.Name;
        }
        _tenant = new TenantContext();
        _tenant.SetTenant(tenantId);
        await EnsureEmptyAsync(ct);

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var firstOfThisMonth = new DateOnly(today.Year, today.Month, 1);
        var start = firstOfThisMonth.AddMonths(-(options.Months - 1));
        var state = new State();

        // ---- Day 0: owner investment, people, and partners ----
        await InSessionAsync(start, async s =>
        {
            var cash = await s.Db.Accounts.SingleAsync(a => a.SystemTag == SystemAccountTag.Cash, ct);
            var equity = await s.Db.Accounts.Where(a => a.Type == AccountType.Equity).OrderBy(a => a.Code).FirstAsync(ct);
            var draft = await s.Journal.CreateDraftAsync(new UpsertJournalEntryRequest(start, "Owner investment to start operations",
                [new JournalLineInput(cash.Id, OwnerInvestment, 0, "Opening capital"), new JournalLineInput(equity.Id, 0, OwnerInvestment, "Owner capital")]), ct);
            await s.Journal.PostAsync(draft.Id, ct);

            foreach (var c in SampleNames.Clients(_rng, 36)) state.ClientIds.Add((await s.Clients.CreateAsync(c, ct)).Id);
            foreach (var v in SampleNames.Vendors(_rng)) state.Vendors.Add(((await s.Vendors.CreateAsync(v.Request, ct)).Id, v.Catalog));
            foreach (var e in SampleNames.Employees(_rng, start))
            {
                var dto = await s.Employees.CreateAsync(e, ct);
                state.Employees.Add(new Crew(dto.Id, dto.HourlyRate, e.Title));
            }
            state.MaterialsAccountId = (await s.Db.Accounts.Where(a => a.Code == "5000").Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct))
                ?? await s.Db.Accounts.Where(a => a.Type == AccountType.Expense).OrderBy(a => a.Code).Select(a => a.Id).FirstAsync(ct);
        }, ct);
        state.AveragePayRate = state.Employees.Average(e => e.HourlyRate);
        state.NextVendorCheck = 1001;

        // First payroll period starts on the first Monday on or after the start date.
        var periodStart = start;
        while (periodStart.DayOfWeek != DayOfWeek.Monday) periodStart = periodStart.AddDays(1);

        for (var day = start; day <= today; day = day.AddDays(1))
        {
            if (day.Day == 1) PlanMonth(state, day, today);
            var periodEnd = periodStart.AddDays(13);
            var isPayDay = day == periodEnd.AddDays(5);
            await InSessionAsync(day, async s =>
            {
                await CreateEstimatesAsync(s, state, day, ct);
                await DecideAsync(s, state, day, ct);
                await PlacePurchaseOrdersAsync(s, state, day, ct);
                if (IsWorkday(day)) await WorkAsync(s, state, day);
                await InvoiceAsync(s, state, day, ct);
                await CollectAsync(s, state, day, ct);
                await PayVendorsAsync(s, state, day, ct);
                if (isPayDay) await s.Payroll.RunAsync(new PayrollPeriodRequest(periodStart, periodEnd, day), ct);
            }, ct);
            if (isPayDay) periodStart = periodStart.AddDays(14);
        }

        return await SummarizeAsync(orgName, start, today, state, ct);
    }

    // ------------------------------------------------------------------ planning

    private void PlanMonth(State state, DateOnly monthStart, DateOnly today)
    {
        var count = _rng.Next(5, 11);
        var days = Enumerable.Range(0, DateTime.DaysInMonth(monthStart.Year, monthStart.Month))
            .Select(monthStart.AddDays).Where(IsWorkday).ToList();
        // 75% of estimates are accepted, chosen at random within each month. The rounding remainder carries over
        // to the next month so the running total stays at 75% instead of drifting up or down.
        var quota = count * AcceptRate + state.AcceptCarry;
        var acceptCount = (int)Math.Round(quota, MidpointRounding.AwayFromZero);
        state.AcceptCarry = quota - acceptCount;
        var accepted = Enumerable.Range(0, count).OrderBy(_ => _rng.Next()).Take(acceptCount).ToHashSet();
        for (var i = 0; i < count; i++)
        {
            var date = days[_rng.Next(days.Count)];
            var job = PlanJob(state);
            job.Accepted = accepted.Contains(i);
            if (date <= today) state.Planned.Add(date, job);
        }
    }

    private Job PlanJob(State state)
    {
        // Typical small-remodel price: median about $7,000, rarely above $35,000.
        var price = Math.Round((decimal)Math.Clamp(7_000 * Math.Exp(Normal() * 0.55), 1_800, 40_000));
        var laborShare = Between(0.50m, 0.60m);
        var materialsShare = Math.Clamp(1m - TargetProfit - laborShare, 0.10m, 0.30m);
        var plannedHours = Math.Round(price * laborShare / state.AveragePayRate * 2, MidpointRounding.AwayFromZero) / 2;
        return new Job
        {
            ClientId = state.ClientIds[_rng.Next(state.ClientIds.Count)],
            Kind = SampleNames.JobKinds[_rng.Next(SampleNames.JobKinds.Length)],
            Price = price,
            LaborShare = laborShare,
            PlannedHours = Math.Max(plannedHours, 8),
            // Actual results vary around the plan (crews run a little over or under, materials come in high or low)
            // but stay within 50–60% labor and 10–30% materials. Labor is budgeted in dollars, so the job's cost
            // doesn't depend on whether the foreman or the apprentice did the work.
            // (The lower bound leaves room for the final partial quarter hour, which is never booked.)
            LaborBudget = Money.Round(price * Math.Clamp(laborShare * Between(0.95m, 1.05m), 0.507m, 0.60m)),
            Materials = Money.Round(price * Math.Clamp(materialsShare * Between(0.85m, 1.15m), 0.10m, 0.30m)),
        };
    }

    // ------------------------------------------------------------------ daily steps

    private async Task CreateEstimatesAsync(Session s, State state, DateOnly day, CancellationToken ct)
    {
        foreach (var job in state.Planned.Take(day))
        {
            var labor = Money.Round(job.Price * Between(0.58m, 0.64m));
            var laborRate = Money.Round(labor / job.PlannedHours);
            labor = Money.Round(laborRate * job.PlannedHours);
            var materials = Money.Round(job.Materials * Between(1.10m, 1.20m));
            var management = job.Price - labor - materials;
            var dto = await s.Estimates.CreateAsync(new UpsertEstimateRequest(job.ClientId, day, day.AddDays(30), $"{job.Kind}", 0,
            [
                new LineItemInput($"Labor — {job.Kind.ToLowerInvariant()}", job.PlannedHours, laborRate),
                new LineItemInput("Materials and supplies", 1, materials),
                new LineItemInput("Project management, permits and cleanup", 1, management),
            ]), ct);
            await s.Estimates.SendAsync(dto.Id, ct);
            job.EstimateId = dto.Id;
            job.EstimateNumber = dto.Number;
            job.Price = dto.Total;
            job.IssueDate = day;
            state.Jobs.Add(job);

            state.Decisions.Add(day.AddDays(_rng.Next(3, 22)), job);
        }
    }

    private async Task DecideAsync(Session s, State state, DateOnly day, CancellationToken ct)
    {
        foreach (var job in state.Decisions.Take(day))
        {
            if (!job.Accepted)
            {
                await s.Estimates.RejectAsync(job.EstimateId, ct);
                job.Outcome = Outcome.Rejected;
                continue;
            }
            await s.Estimates.AcceptAsync(job.EstimateId, ct);
            job.Outcome = Outcome.Accepted;
            job.StartDate = NextWorkday(day.AddDays(_rng.Next(5, 22)));
            job.Crew = state.Employees.OrderBy(_ => _rng.Next()).Take(_rng.Next(2, 4)).Select(e => e.EmployeeId).ToList();
            job.RemainingCost = job.LaborBudget;

            // Materials split across 1–3 vendors, ordered just before work starts.
            var orders = _rng.Next(1, 4);
            var weights = Enumerable.Range(0, orders).Select(_ => 0.5 + _rng.NextDouble()).ToList();
            var remaining = job.Materials;
            for (var i = 0; i < orders; i++)
            {
                var amount = i == orders - 1 ? remaining : Money.Round(job.Materials * (decimal)(weights[i] / weights.Sum()));
                remaining -= amount;
                var orderDate = job.StartDate.AddDays(-_rng.Next(0, 5));
                if (orderDate <= day) orderDate = day.AddDays(1);
                state.Orders.Add(orderDate, new MaterialOrder(job, state.Vendors[_rng.Next(state.Vendors.Count)], amount));
            }
        }
    }

    private async Task PlacePurchaseOrdersAsync(Session s, State state, DateOnly day, CancellationToken ct)
    {
        foreach (var order in state.Orders.Take(day))
        {
            var po = await s.PurchaseOrders.CreateAsync(new UpsertPurchaseOrderRequest(order.Vendor.Id, order.Job.EstimateId, state.MaterialsAccountId,
                day, day.AddDays(_rng.Next(2, 8)), $"Estimate #{order.Job.EstimateNumber} — {order.Job.Kind}", 0,
                SampleNames.MaterialLines(_rng, order.Vendor.Catalog, order.Amount)), ct);
            await s.PurchaseOrders.IssueAsync(po.Id, ct);
            state.PurchaseOrders++;
            state.VendorPayments.Add(day.AddDays(_rng.Next(25, 36)), (po.Id, po.Number, po.Total));
        }
    }

    /// <summary>Puts the crew to work: each employee is paid 8 hours a day, charged to active jobs where possible.</summary>
    private Task WorkAsync(Session s, State state, DateOnly day)
    {
        var capacity = state.Employees.ToDictionary(e => e.EmployeeId, _ => HoursPerDay);
        var active = state.Jobs.Where(j => j.Outcome == Outcome.Accepted && j.StartDate <= day && j.RemainingCost > 0)
            .OrderBy(j => j.StartDate).ThenBy(j => j.EstimateNumber).ToList();

        void Assign(Job job, Guid employeeId)
        {
            if (job.RemainingCost <= 0 || capacity[employeeId] <= 0) return;
            var employee = state.Employees.Single(e => e.EmployeeId == employeeId);
            // Whole quarter hours that fit in the remaining budget; less than a quarter hour left means the job is done.
            var hoursLeftOnJob = Math.Floor(job.RemainingCost / employee.HourlyRate * 4) / 4;
            if (hoursLeftOnJob <= 0)
            {
                job.RemainingCost = 0;
                return;
            }
            var hours = Math.Min(capacity[employeeId], hoursLeftOnJob);
            capacity[employeeId] -= hours;
            job.RemainingCost -= hours * employee.HourlyRate;
            AddTimecard(s, employee, day, hours, job, SampleNames.TaskFor(_rng, job.Kind));
        }

        // The job's own crew first; then anyone still free helps the oldest unfinished jobs.
        foreach (var job in active)
            foreach (var member in job.Crew) Assign(job, member);
        foreach (var job in active)
            foreach (var e in state.Employees.Where(e => capacity[e.EmployeeId] > 0)) Assign(job, e.EmployeeId);

        foreach (var e in state.Employees.Where(e => capacity[e.EmployeeId] > 0))
            AddTimecard(s, e, day, capacity[e.EmployeeId], null, SampleNames.NonBillableTask(_rng));

        foreach (var job in active.Where(j => j.RemainingCost <= 0))
            state.ToInvoice.Add(NextWorkday(day.AddDays(_rng.Next(1, 4))), job);
        return Task.CompletedTask;
    }

    private void AddTimecard(Session s, Crew employee, DateOnly day, decimal hours, Job? job, string description)
    {
        var timecard = new Timecard { EmployeeId = employee.EmployeeId, HourlyRate = employee.HourlyRate };
        timecard.Set(day, hours, job is not null, job?.EstimateId, description);
        s.Db.Timecards.Add(timecard);
    }

    private async Task InvoiceAsync(Session s, State state, DateOnly day, CancellationToken ct)
    {
        foreach (var job in state.ToInvoice.Take(day))
        {
            var draft = await s.Estimates.ConvertToInvoiceAsync(job.EstimateId, ct); // dated "today" on the simulated clock
            var invoice = await s.Invoices.IssueAsync(draft.Id, ct);
            job.Outcome = Outcome.Invoiced;
            state.Invoices++;

            // Most clients pay within terms; some are slow and a few never pay.
            var roll = _rng.NextDouble();
            int? lag = roll < 0.55 ? _rng.Next(7, 31) : roll < 0.85 ? _rng.Next(31, 56) : roll < 0.95 ? _rng.Next(56, 91) : roll < 0.99 ? _rng.Next(91, 151) : null;
            if (lag is { } days) state.ClientPayments.Add(day.AddDays(days), (invoice.Id, invoice.Total));
        }
    }

    private async Task CollectAsync(Session s, State state, DateOnly day, CancellationToken ct)
    {
        foreach (var (invoiceId, amount) in state.ClientPayments.Take(day))
        {
            var byCheck = _rng.NextDouble() < 0.65;
            await s.Payments.RecordAsync(new RecordPaymentRequest(invoiceId, day, amount,
                byCheck ? PaymentMethod.Check : PaymentMethod.BankTransfer, byCheck ? $"Check {_rng.Next(1000, 9999)}" : $"ACH {_rng.Next(100000, 999999)}", null), ct);
            state.Payments++;
        }
    }

    private async Task PayVendorsAsync(Session s, State state, DateOnly day, CancellationToken ct)
    {
        foreach (var (poId, number, total) in state.VendorPayments.Take(day))
        {
            var byCheck = _rng.NextDouble() < 0.85;
            await s.Payments.RecordAsync(new RecordPaymentRequest(null, day, total,
                byCheck ? PaymentMethod.Check : PaymentMethod.BankTransfer, byCheck ? $"{state.NextVendorCheck++}" : $"ACH {_rng.Next(100000, 999999)}", null,
                PaymentDirection.Outgoing, PurchaseOrderId: poId, Memo: $"PO-{number}"), ct);
            state.Payments++;
        }
    }

    // ------------------------------------------------------------------ results

    private async Task<SampleDataSummary> SummarizeAsync(string org, DateOnly from, DateOnly to, State state, CancellationToken ct)
    {
        await using var db = new AppDbContext(dbOptions, _tenant);
        var payroll = new PayrollService(db, new JournalService(db, clock));
        var costs = await payroll.JobCostsAsync(from, to, ct);
        var finished = costs.Where(c => c.Invoiced).ToList();
        var hours = await payroll.HoursSummaryAsync(from, to, ct);

        var cashId = await db.Accounts.Where(a => a.SystemTag == SystemAccountTag.Cash).Select(a => a.Id).SingleAsync(ct);
        var cashByDay = (await db.JournalLines.AsNoTracking().Where(l => l.AccountId == cashId && l.JournalEntry!.Status == JournalStatus.Posted)
                .Select(l => new { l.JournalEntry!.Date, l.Debit, l.Credit }).ToListAsync(ct))
            .GroupBy(l => l.Date).OrderBy(g => g.Key).Select(g => g.Sum(l => l.Debit - l.Credit));
        decimal running = 0, lowest = decimal.MaxValue;
        foreach (var change in cashByDay) { running += change; lowest = Math.Min(lowest, running); }

        return new SampleDataSummary(org, from, to,
            state.ClientIds.Count, state.Vendors.Count, state.Employees.Count,
            state.Jobs.Count, state.Jobs.Count(j => j.Outcome is Outcome.Accepted or Outcome.Invoiced), state.Jobs.Count(j => j.Outcome == Outcome.Rejected),
            state.Jobs.Count(j => j.Outcome == Outcome.Pending),
            finished.Count, costs.Count - finished.Count, state.Invoices, state.PurchaseOrders, state.Payments,
            await db.Timecards.CountAsync(ct), await db.PayrollRuns.CountAsync(ct),
            finished.Sum(c => c.Price),
            finished.Count == 0 ? 0 : Math.Round(finished.Average(c => c.Margin), 4),
            finished.Count == 0 ? 0 : finished.Min(c => c.Margin), finished.Count == 0 ? 0 : finished.Max(c => c.Margin),
            finished.Count == 0 ? 0 : Math.Round(finished.Average(c => c.Materials / c.Price), 4),
            finished.Count == 0 ? 0 : Math.Round(finished.Average(c => c.Labor / c.Price), 4),
            hours.Utilization, lowest == decimal.MaxValue ? 0 : lowest, running);
    }

    // ------------------------------------------------------------------ plumbing

    private async Task EnsureEmptyAsync(CancellationToken ct)
    {
        await using var db = new AppDbContext(dbOptions, _tenant);
        // Existing clients and vendors are left alone (sample jobs use their own); any transactions or payroll would mix with the history.
        if (await db.Estimates.AnyAsync(ct) || await db.Invoices.AnyAsync(ct) || await db.PurchaseOrders.AnyAsync(ct) || await db.Payments.AnyAsync(ct)
            || await db.JournalEntries.AnyAsync(ct) || await db.Employees.AnyAsync(ct) || await db.Timecards.AnyAsync(ct))
            throw new DomainException("Sample data can only be added to an organization with no estimates, invoices, purchase orders, payments, journal entries or employees yet.");
    }

    /// <summary>Runs one simulated day's work in its own DbContext, with the clock set to that day.</summary>
    private async Task InSessionAsync(DateOnly day, Func<Session, Task> work, CancellationToken ct)
    {
        _sim.Now = new DateTimeOffset(day.ToDateTime(new TimeOnly(17, 0)), TimeSpan.Zero);
        await using var db = new AppDbContext(dbOptions, _tenant);
        await work(new Session(db, _sim, _tenant));
        await db.SaveChangesAsync(ct);
    }

    private static bool IsWorkday(DateOnly d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !IsHoliday(d);

    private static DateOnly NextWorkday(DateOnly d)
    {
        while (!IsWorkday(d)) d = d.AddDays(1);
        return d;
    }

    /// <summary>New Year's Day, Memorial Day, Independence Day, Labor Day, Thanksgiving (and the day after), Christmas.</summary>
    private static bool IsHoliday(DateOnly d)
    {
        DateOnly Nth(int month, DayOfWeek dow, int n)
        {
            var x = new DateOnly(d.Year, month, 1);
            while (x.DayOfWeek != dow) x = x.AddDays(1);
            return x.AddDays(7 * (n - 1));
        }
        DateOnly LastMonday(int month)
        {
            var x = new DateOnly(d.Year, month, DateTime.DaysInMonth(d.Year, month));
            while (x.DayOfWeek != DayOfWeek.Monday) x = x.AddDays(-1);
            return x;
        }
        var thanksgiving = Nth(11, DayOfWeek.Thursday, 4);
        return (d.Month, d.Day) is (1, 1) or (7, 4) or (12, 25)
               || d == LastMonday(5) || d == Nth(9, DayOfWeek.Monday, 1) || d == thanksgiving || d == thanksgiving.AddDays(1);
    }

    private decimal Between(decimal min, decimal max) => min + (max - min) * (decimal)_rng.NextDouble();

    private double Normal() => Math.Sqrt(-2 * Math.Log(1 - _rng.NextDouble())) * Math.Cos(2 * Math.PI * _rng.NextDouble());

    private sealed class SimulatedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Session
    {
        public Session(AppDbContext db, TimeProvider clock, TenantContext tenant)
        {
            Db = db;
            Journal = new JournalService(db, clock);
            Clients = new ClientService(db);
            Vendors = new VendorService(db);
            Employees = new EmployeeService(db);
            Estimates = new EstimateService(db, clock);
            Invoices = new InvoiceService(db, Journal);
            PurchaseOrders = new PurchaseOrderService(db);
            Payments = new PaymentService(db, Journal, new SimulatedPaymentGateway(), tenant);
            Payroll = new PayrollService(db, Journal);
        }

        public AppDbContext Db { get; }
        public JournalService Journal { get; }
        public ClientService Clients { get; }
        public VendorService Vendors { get; }
        public EmployeeService Employees { get; }
        public EstimateService Estimates { get; }
        public InvoiceService Invoices { get; }
        public PurchaseOrderService PurchaseOrders { get; }
        public PaymentService Payments { get; }
        public PayrollService Payroll { get; }
    }

    private enum Outcome { Pending, Accepted, Rejected, Invoiced }

    private sealed class Job
    {
        public Guid ClientId;
        public string Kind = "";
        public decimal Price, LaborShare, PlannedHours, LaborBudget, Materials, RemainingCost;
        public Guid EstimateId;
        public int EstimateNumber;
        public DateOnly IssueDate, StartDate;
        public bool Accepted;
        public Outcome Outcome = Outcome.Pending;
        public List<Guid> Crew = [];
    }

    private sealed record Crew(Guid EmployeeId, decimal HourlyRate, string Title);
    private sealed record MaterialOrder(Job Job, (Guid Id, SampleNames.Catalog Catalog) Vendor, decimal Amount);

    /// <summary>Events keyed by the day they happen.</summary>
    private sealed class Agenda<T>
    {
        private readonly SortedDictionary<DateOnly, List<T>> _items = [];
        public void Add(DateOnly day, T item)
        {
            if (!_items.TryGetValue(day, out var list)) _items[day] = list = [];
            list.Add(item);
        }
        /// <summary>Removes and returns everything scheduled for <paramref name="day"/>.</summary>
        public List<T> Take(DateOnly day) => _items.Remove(day, out var list) ? list : [];
    }

    private sealed class State
    {
        public readonly List<Guid> ClientIds = [];
        public readonly List<(Guid Id, SampleNames.Catalog Catalog)> Vendors = [];
        public readonly List<Crew> Employees = [];
        public readonly List<Job> Jobs = [];
        public readonly Agenda<Job> Planned = new(), Decisions = new(), ToInvoice = new();
        public readonly Agenda<MaterialOrder> Orders = new();
        public readonly Agenda<(Guid InvoiceId, decimal Amount)> ClientPayments = new();
        public readonly Agenda<(Guid PoId, int Number, decimal Total)> VendorPayments = new();
        public Guid MaterialsAccountId;
        public decimal AveragePayRate, AcceptCarry;
        public int NextVendorCheck, Invoices, PurchaseOrders, Payments;
    }
}
