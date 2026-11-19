using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Payroll;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Reports;
using MultiLedger.Infrastructure.SampleData;
using Keys = MultiLedger.Infrastructure.Reports.FinancialReportService.Keys;
using MultiLedger.Tests.TestSupport;

namespace MultiLedger.Tests.Unit;

/// <summary>Generates 12 months of sample data (ending 2026-06-15) once for all <see cref="SampleDataTests"/>.</summary>
public sealed class SampleDataFixture : IAsyncLifetime, IDisposable
{
    public TestDatabase Db { get; } = new();
    public SampleDataSummary Summary { get; private set; } = null!;
    public Guid TenantId { get; private set; }

    public async Task InitializeAsync()
    {
        using var session = await Db.CreateTenantAsync("demo");
        TenantId = session.TenantId;
        Summary = await new SampleDataGenerator(Db.DbOptions, Db.Clock).GenerateAsync(new SampleDataOptions("demo", Months: 12, Seed: 42));
    }

    public Task DisposeAsync() => Task.CompletedTask;
    public void Dispose() => Db.Dispose();
}

/// <summary>The sample data must match the requested business model, checked from several angles.</summary>
public sealed class SampleDataTests(SampleDataFixture fixture) : IClassFixture<SampleDataFixture>, IDisposable
{
    private readonly TestDatabase _db = fixture.Db;
    private readonly TenantSession _t = fixture.Db.Session(fixture.TenantId);
    private readonly SampleDataSummary _summary = fixture.Summary;

    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task Creates_four_vendors_six_employees_and_clients()
    {
        Assert.Equal(4, await _t.Db.Vendors.CountAsync());
        Assert.Equal(6, await _t.Db.Employees.CountAsync());
        Assert.Equal(36, await _t.Db.Clients.CountAsync());
        Assert.All(await _t.Db.Vendors.ToListAsync(), v => Assert.EndsWith(".example.com", v.Email));
    }

    [Fact]
    public async Task Creates_five_to_ten_estimates_each_full_month_and_accepts_about_75_percent()
    {
        var dates = await _t.Db.Estimates.Select(e => e.IssueDate).ToListAsync();
        var thisMonth = (_db.Today.Year, _db.Today.Month);
        var perMonth = dates.GroupBy(d => (d.Year, d.Month)).Where(g => g.Key != thisMonth).Select(g => g.Count()).ToList();
        Assert.Equal(11, perMonth.Count);
        Assert.All(perMonth, n => Assert.InRange(n, 5, 10));

        var statuses = await _t.Db.Estimates.Select(e => e.Status).ToListAsync();
        var accepted = statuses.Count(s => s is EstimateStatus.Accepted or EstimateStatus.Converted);
        var decided = accepted + statuses.Count(s => s == EstimateStatus.Rejected);
        Assert.InRange((double)accepted / decided, 0.70, 0.80);
    }

    [Fact]
    public async Task Every_completed_job_meets_the_cost_model()
    {
        var jobs = (await _t.Payroll.JobCostsAsync(_summary.From, _summary.To)).Where(j => j.Invoiced).ToList();
        Assert.True(jobs.Count > 40);
        Assert.All(jobs, j =>
        {
            Assert.InRange(j.Materials / j.Price, 0.10m, 0.30m);  // purchase orders for goods
            Assert.InRange(j.Labor / j.Price, 0.50m, 0.60m);      // employee hours
            Assert.InRange(j.Margin, 0.20m, 0.40m);
        });
        Assert.InRange(jobs.Average(j => j.Margin), 0.28m, 0.32m); // 30% net profit target
    }

    [Fact]
    public async Task Accepted_jobs_have_purchase_orders_and_invoices_linked_to_their_estimate()
    {
        var converted = await _t.Db.Estimates.Where(e => e.Status == EstimateStatus.Converted).Select(e => e.Id).ToListAsync();
        var invoiced = await _t.Db.Invoices.Where(i => i.EstimateId != null).Select(i => i.EstimateId!.Value).ToListAsync();
        Assert.Equal(converted.Order(), invoiced.Order());
        var poJobs = await _t.Db.PurchaseOrders.Where(p => p.Status != PurchaseOrderStatus.Cancelled).Select(p => p.EstimateId).Distinct().ToListAsync();
        Assert.All(converted, id => Assert.Contains(id, poJobs));
        Assert.DoesNotContain(null, poJobs);
    }

    [Fact]
    public async Task Crew_time_is_realistic_and_paid_through_payroll()
    {
        var cards = await _t.Db.Timecards.ToListAsync();
        Assert.All(cards.GroupBy(c => (c.EmployeeId, c.Date)), day => Assert.Equal(8m, day.Sum(c => c.Hours)));
        Assert.DoesNotContain(cards, c => c.Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        Assert.All(cards.Where(c => c.Billable), c => Assert.NotNull(c.EstimateId));

        var runs = await _t.Db.PayrollRuns.OrderBy(r => r.PeriodStart).ToListAsync();
        Assert.InRange(runs.Count, 24, 27); // biweekly
        Assert.All(runs.Zip(runs.Skip(1)), p => Assert.Equal(p.First.PeriodEnd.AddDays(1), p.Second.PeriodStart));
        Assert.DoesNotContain(cards, c => c.PayrollRunId == null && c.Date <= runs[^1].PeriodEnd);
        Assert.Equal(runs.Sum(r => r.GrossPay), cards.Where(c => c.PayrollRunId != null).Sum(c => c.Cost));
    }

    [Fact]
    public async Task Books_balance_and_cash_never_goes_negative()
    {
        var tb = await _t.Ledger.GetTrialBalanceAsync(null);
        Assert.True(tb.IsBalanced);
        Assert.True(_summary.LowestCash > 0);
        var bs = await _t.Reports.BuildAsync(ReportKind.BalanceSheet, new DateOnly(_db.Today.Year - 1, 1, 1), _db.Today, ReportColumns.Year);
        Assert.Equal(0, bs.CriticalCount);
    }

    [Fact]
    public async Task Financial_statements_agree_with_each_other()
    {
        var (from, to) = (new DateOnly(_db.Today.Year, 1, 1), _db.Today);
        decimal Value(FinancialReport r, string key, int column) => r.Rows.Single(x => x.Key == key).Values[column]!.Value;

        var income = await _t.Reports.BuildAsync(ReportKind.IncomeStatement, from, to, null);
        var pnl = await _t.Reports.BuildAsync(ReportKind.ProfitAndLoss, from, to, ReportColumns.Month);
        var balance = await _t.Reports.BuildAsync(ReportKind.BalanceSheet, from, to, ReportColumns.Total);
        var cash = await _t.Reports.BuildAsync(ReportKind.CashFlow, from, to, ReportColumns.Quarter);

        // Net income is the same everywhere.
        var netIncome = Value(income, Keys.NetIncome, 0);
        Assert.NotEqual(0m, netIncome);
        Assert.Equal(netIncome, Value(pnl, Keys.NetIncome, pnl.Columns.Count - 1));
        Assert.Equal(netIncome, pnl.Rows.Single(x => x.Key == Keys.NetIncome).Values.Take(pnl.Columns.Count - 1).Sum());
        Assert.Equal(netIncome, Value(balance, Keys.NetIncome, 0));
        Assert.Equal(netIncome, Value(cash, Keys.NetIncome, cash.Columns.Count - 1));

        // The balance sheet balances, and the cash flow ends at the balance sheet's cash.
        Assert.Equal(0m, Value(balance, Keys.Difference, 0));
        var cashAccount = await _t.Db.Accounts.SingleAsync(a => a.Code == "1000");
        Assert.Equal(Value(balance, Keys.Account(cashAccount.Id), 0), Value(cash, Keys.EndingCash, cash.Columns.Count - 1));
        Assert.All(cash.Rows.Single(x => x.Key == Keys.Difference).Values, v => Assert.Equal(0m, v));
        Assert.Equal(0, cash.CriticalCount);

        // Every format renders.
        foreach (var kind in Enum.GetValues<ReportKind>())
            foreach (var format in Enum.GetValues<ReportFormat>())
                Assert.NotEmpty((await _t.Reports.ExportAsync(kind, from, to, kind == ReportKind.ProfitAndLoss ? ReportColumns.Quarter : null, format)).Content);
    }

    [Fact]
    public async Task Refuses_to_add_sample_data_twice() =>
        await Assert.ThrowsAsync<DomainException>(() =>
            new SampleDataGenerator(_db.DbOptions, _db.Clock).GenerateAsync(new SampleDataOptions("demo", Months: 1)));

    [Fact]
    public async Task Leaves_existing_clients_and_vendors_alone()
    {
        using var other = await _db.CreateTenantAsync($"has-{Guid.NewGuid():N}"[..20]);
        var client = await other.AddClientAsync("Existing Client");
        var vendor = await other.AddVendorAsync("Existing Vendor");
        var slug = await other.Db.Tenants.Where(t => t.Id == other.TenantId).Select(t => t.Slug).SingleAsync();

        await new SampleDataGenerator(_db.DbOptions, _db.Clock).GenerateAsync(new SampleDataOptions(slug, Months: 2, Seed: 7));

        using var after = _db.Session(other.TenantId);
        Assert.Equal(5, await after.Db.Vendors.CountAsync()); // four generated, plus the existing one
        Assert.Equal("Existing Client", (await after.Clients.GetAsync(client.Id)).Name);
        Assert.False(await after.Db.Estimates.AnyAsync(e => e.ClientId == client.Id));
        Assert.False(await after.Db.PurchaseOrders.AnyAsync(p => p.VendorId == vendor.Id));
    }

    [Fact]
    public async Task Replace_regenerates_sample_data_and_keeps_hand_entered_records()
    {
        using var other = await _db.CreateTenantAsync($"rep-{Guid.NewGuid():N}"[..20]);
        var mine = await other.Clients.CreateAsync(new MultiLedger.Infrastructure.Contracts.UpsertClientRequest("My Real Client", "owner@realclient.test", null, null));
        var slug = await other.Db.Tenants.Where(t => t.Id == other.TenantId).Select(t => t.Slug).SingleAsync();
        var first = await new SampleDataGenerator(_db.DbOptions, _db.Clock).GenerateAsync(new SampleDataOptions(slug, Months: 3, Seed: 1));

        var second = await new SampleDataGenerator(_db.DbOptions, _db.Clock).GenerateAsync(new SampleDataOptions(slug, Months: 3, Seed: 2, Replace: true));

        using var after = _db.Session(other.TenantId);
        Assert.Equal(second.Estimates, await after.Db.Estimates.CountAsync());
        Assert.Equal(second.PayrollRuns, await after.Db.PayrollRuns.CountAsync());
        Assert.Equal(6, await after.Db.Employees.CountAsync());
        Assert.Equal(4, await after.Db.Vendors.CountAsync());
        Assert.Equal(37, await after.Db.Clients.CountAsync()); // 36 sample + the hand-entered one
        Assert.Equal("My Real Client", (await after.Clients.GetAsync(mine.Id)).Name);
        Assert.True((await after.Ledger.GetTrialBalanceAsync(null)).IsBalanced);
        Assert.NotEqual(first.Revenue, second.Revenue);
    }

    [Fact]
    public async Task Payroll_withholds_taxes_and_401k_and_issues_w2s()
    {
        var lines = await _t.Db.PayrollRunLines.ToListAsync();
        Assert.All(lines, l => Assert.Equal(l.GrossPay, l.NetPay + l.EmployeeDeductions));
        Assert.True(lines.Sum(l => l.FederalWithholding) > 0);
        Assert.True(lines.Sum(l => l.StateWithholding) > 0);
        Assert.True(lines.Sum(l => l.Retirement) > 0);
        Assert.True(lines.Sum(l => l.EmployerMatch) > 0);
        Assert.Equal(3, (await _t.Db.Employees.Select(e => e.W4Version).ToListAsync()).Count(v => v == MultiLedger.Domain.Payroll.W4Version.Form2020OrLater) - 1);
        // W-2s are generated each January for the previous year.
        var w2s = await _t.Db.W2Forms.ToListAsync();
        Assert.Equal(_summary.W2Forms, w2s.Count);
        Assert.All(w2s, w => Assert.Equal(_db.Today.Year - 1, w.TaxYear));
        // Withheld taxes are remitted monthly, so only recent payroll is still owed.
        var owed = await _t.Db.JournalLines.Where(l => l.Account!.Code == "2310").Select(l => new { l.Debit, l.Credit }).ToListAsync();
        Assert.True(owed.Sum(l => l.Credit - l.Debit) < lines.Sum(l => l.FederalWithholding + l.SocialSecurityTax * 2 + l.MedicareTax * 2) / 4);
    }

    [Fact]
    public async Task Is_repeatable_for_the_same_seed()
    {
        using var other = await _db.CreateTenantAsync($"demo-{Guid.NewGuid():N}"[..20]);
        var slug = await other.Db.Tenants.Where(t => t.Id == other.TenantId).Select(t => t.Slug).SingleAsync();
        var again = await new SampleDataGenerator(_db.DbOptions, _db.Clock).GenerateAsync(new SampleDataOptions(slug, Months: 12, Seed: 42));
        Assert.Equal(_summary with { Organization = again.Organization }, again);
    }
}
