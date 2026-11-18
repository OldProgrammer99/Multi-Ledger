using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Tests.TestSupport;

namespace MultiLedger.Tests.Unit;

/// <summary>Employees, timecards, payroll runs and labor reporting. "Today" is 2026-06-15.</summary>
public sealed class PayrollTests : IAsyncLifetime, IDisposable
{
    private readonly TestDatabase _db = new();
    private TenantSession _t = null!;
    private static readonly DateOnly Mon = new(2026, 6, 1);

    public async Task InitializeAsync() => _t = await _db.CreateTenantAsync("acme");
    public Task DisposeAsync() => Task.CompletedTask;
    public void Dispose()
    {
        _t.Dispose();
        _db.Dispose();
    }

    private Task<EmployeeDto> Hire(string name = "Pat Foreman", decimal pay = 40m, decimal bill = 65m) =>
        _t.Employees.CreateAsync(new UpsertEmployeeRequest(name, null, "Foreman", pay, bill, new DateOnly(2025, 1, 1)));

    /// <summary>An accepted estimate of 1,000.00, to charge time to.</summary>
    private async Task<EstimateDto> Job()
    {
        var client = await _t.AddClientAsync();
        var estimate = await _t.AddEstimateAsync(client.Id);
        return await _t.Estimates.AcceptAsync(estimate.Id);
    }

    private Task<TimecardDto> Log(EmployeeDto e, DateOnly date, decimal hours, Guid? job = null, bool billable = true) =>
        _t.Timecards.CreateAsync(new UpsertTimecardRequest(e.Id, date, hours, billable && job is not null, job, null));

    [Fact]
    public async Task Timecards_record_the_pay_rate_at_the_time_and_cost_hours_at_that_rate()
    {
        var pat = await Hire(pay: 40m);
        var job = await Job();
        var card = await Log(pat, Mon, 7.5m, job.Id);
        await _t.Employees.UpdateAsync(pat.Id, new UpsertEmployeeRequest(pat.Name, null, pat.Title, 45m, 70m, pat.HireDate)); // raise

        Assert.Equal(40m, card.HourlyRate);
        Assert.Equal(300m, card.Cost);
        Assert.Equal(job.Number, card.EstimateNumber);
        var later = await Log(pat, Mon.AddDays(1), 2m, job.Id);
        Assert.Equal(90m, later.Cost);
    }

    [Fact]
    public async Task Rejects_invalid_time()
    {
        var pat = await Hire();
        var job = await Job();
        var client = await _t.AddClientAsync("Other");
        var notAccepted = await _t.AddEstimateAsync(client.Id);

        await Assert.ThrowsAsync<DomainException>(() => Log(pat, Mon, 0m, job.Id));
        await Assert.ThrowsAsync<DomainException>(() => Log(pat, Mon, 24.25m, job.Id));
        await Assert.ThrowsAsync<DomainException>(() => _t.Timecards.CreateAsync(new UpsertTimecardRequest(pat.Id, Mon, 4, true, null, null))); // billable needs a job
        await Assert.ThrowsAsync<DomainException>(() => Log(pat, Mon, 4, notAccepted.Id));
        await Assert.ThrowsAsync<DomainException>(() => Log(pat, new DateOnly(2024, 12, 31), 4, job.Id)); // before hire date
        await Log(pat, Mon, 20, job.Id);
        await Assert.ThrowsAsync<DomainException>(() => Log(pat, Mon, 5, job.Id)); // more than 24 hours in one day
    }

    [Fact]
    public async Task Payroll_posts_billable_time_to_direct_labor_and_other_time_to_wages()
    {
        var pat = await Hire(pay: 40m);
        var sam = await Hire("Sam Laborer", pay: 22m, bill: 45m);
        var job = await Job();
        await Log(pat, Mon, 8, job.Id);                    // 320.00 direct
        await Log(sam, Mon, 6, job.Id);                    // 132.00 direct
        await Log(sam, Mon, 2, billable: false);           //  44.00 indirect
        await Log(pat, Mon.AddDays(15), 8, job.Id);        // next period: not paid yet

        var run = await _t.Payroll.RunAsync(new PayrollPeriodRequest(Mon, Mon.AddDays(13), Mon.AddDays(18)));

        Assert.Equal((1, 16m, 14m, 452m, 44m, 496m), (run.Number, run.TotalHours, run.BillableHours, run.DirectLabor, run.IndirectWages, run.GrossPay));
        Assert.Equal(2, run.Lines.Count);
        var entry = await _t.Db.JournalEntries.AsNoTracking().Include(j => j.Lines).ThenInclude(l => l.Account).SingleAsync(j => j.Id == run.JournalEntryId);
        Assert.Equal((JournalStatus.Posted, JournalSource.Payroll, Mon.AddDays(18)), (entry.Status, entry.Source, entry.Date));
        Assert.Equal(452m, entry.Lines.Single(l => l.Account!.SystemTag == SystemAccountTag.DirectLabor).Debit);
        Assert.Equal(44m, entry.Lines.Single(l => l.Account!.SystemTag == SystemAccountTag.WagesExpense).Debit);
        Assert.Equal(496m, entry.Lines.Single(l => l.Account!.SystemTag == SystemAccountTag.Cash).Credit);

        var cards = await _t.Timecards.ListAsync(Mon, Mon.AddDays(20), null, null, _db.Today);
        Assert.Equal(3, cards.Count(c => c.PayrollRunId == run.Id));
        Assert.Single(cards, c => c.PayrollRunId is null);
    }

    [Fact]
    public async Task Paid_time_is_locked_and_periods_cannot_be_paid_twice()
    {
        var pat = await Hire();
        var job = await Job();
        var card = await Log(pat, Mon, 8, job.Id);
        await _t.Payroll.RunAsync(new PayrollPeriodRequest(Mon, Mon.AddDays(13), Mon.AddDays(18)));

        await Assert.ThrowsAsync<DomainException>(() => _t.Timecards.UpdateAsync(card.Id, new UpsertTimecardRequest(pat.Id, Mon, 6, true, job.Id, null)));
        await Assert.ThrowsAsync<DomainException>(() => _t.Timecards.DeleteAsync(card.Id));
        await Log(pat, Mon.AddDays(2), 4, job.Id);
        await Assert.ThrowsAsync<DomainException>(() => _t.Payroll.RunAsync(new PayrollPeriodRequest(Mon.AddDays(7), Mon.AddDays(20), Mon.AddDays(25))));
        await Assert.ThrowsAsync<DomainException>(() => _t.Payroll.RunAsync(new PayrollPeriodRequest(Mon.AddDays(28), Mon.AddDays(41), Mon.AddDays(40)))); // pays before period ends
    }

    [Fact]
    public async Task Late_entered_time_is_paid_in_the_next_run()
    {
        var pat = await Hire();
        var job = await Job();
        await Log(pat, Mon, 8, job.Id);
        await _t.Payroll.RunAsync(new PayrollPeriodRequest(Mon, Mon.AddDays(13), Mon.AddDays(18)));
        await Log(pat, Mon.AddDays(3), 2, job.Id); // forgotten day from the first period
        await Log(pat, Mon.AddDays(14), 8, job.Id);

        var preview = await _t.Payroll.PreviewAsync(new PayrollPeriodRequest(Mon.AddDays(14), Mon.AddDays(27), Mon.AddDays(32)));
        Assert.Equal(10m, preview.TotalHours);
        var run = await _t.Payroll.RunAsync(new PayrollPeriodRequest(Mon.AddDays(14), Mon.AddDays(27), Mon.AddDays(32)));
        Assert.Equal(10m, run.TotalHours);
    }

    [Fact]
    public async Task Requires_unpaid_time_to_run_payroll() =>
        await Assert.ThrowsAsync<DomainException>(() => _t.Payroll.RunAsync(new PayrollPeriodRequest(Mon, Mon.AddDays(13), Mon.AddDays(18))));

    [Fact]
    public async Task Summarizes_billable_hours_per_employee_and_job_costs()
    {
        var pat = await Hire(pay: 40m, bill: 65m);
        var sam = await Hire("Sam Laborer", pay: 20m, bill: 40m);
        var job = await Job(); // priced at 1,000.00
        await Log(pat, Mon, 6, job.Id);
        await Log(pat, Mon, 2, billable: false);
        await Log(sam, Mon, 8, job.Id);
        var vendor = await _t.AddVendorAsync();
        await _t.AddPurchaseOrderAsync(vendor.Id, job.Id, amount: 150m);

        var hours = await _t.Payroll.HoursSummaryAsync(Mon, Mon.AddDays(6));
        var patRow = hours.Rows.Single(r => r.EmployeeId == pat.Id);
        Assert.Equal((8m, 6m, 2m, 0.75m, 320m, 390m), (patRow.TotalHours, patRow.BillableHours, patRow.NonBillableHours, patRow.Utilization, patRow.LaborCost, patRow.BillableValue));
        Assert.Equal((16m, 14m, 0.875m), (hours.TotalHours, hours.BillableHours, hours.Utilization));

        var cost = Assert.Single(await _t.Payroll.JobCostsAsync(Mon.AddDays(-30), Mon.AddDays(30)));
        Assert.Equal((1000m, 150m, 14m, 400m, 450m, 0.45m), (cost.Price, cost.Materials, cost.LaborHours, cost.Labor, cost.Profit, cost.Margin)); // 240 + 160 labor
    }

    [Fact]
    public async Task Payroll_data_is_isolated_per_organization()
    {
        var pat = await Hire();
        using var other = await _db.CreateTenantAsync("globex");

        Assert.Empty(await other.Employees.ListAsync());
        await Assert.ThrowsAsync<NotFoundException>(() => other.Timecards.CreateAsync(new UpsertTimecardRequest(pat.Id, Mon, 4, false, null, null)));
        await Assert.ThrowsAsync<NotFoundException>(() => other.Employees.UpdateAsync(pat.Id, new UpsertEmployeeRequest("X", null, "X", 1, 1, Mon)));
    }
}
