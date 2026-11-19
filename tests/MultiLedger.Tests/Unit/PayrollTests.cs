using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Payroll;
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
        decimal Line(SystemAccountTag tag, bool debit) => entry.Lines.Where(l => l.Account!.SystemTag == tag).Sum(l => debit ? l.Debit : l.Credit);
        Assert.Equal(452m, Line(SystemAccountTag.DirectLabor, true));
        Assert.Equal(44m, Line(SystemAccountTag.WagesExpense, true));
        // Withholding comes out of gross pay; employer Social Security and Medicare are an extra expense.
        Assert.Equal(run.NetPay, Line(SystemAccountTag.Cash, false));
        Assert.Equal(run.GrossPay, run.NetPay + run.EmployeeTaxes + run.Retirement);
        Assert.Equal(37.94m, run.EmployerTaxes); // 6.2% + 1.45% per employee: 19.84 + 4.64 (Pat) + 10.91 + 2.55 (Sam)
        Assert.Equal(run.EmployerTaxes, Line(SystemAccountTag.PayrollTaxExpense, true));
        var lines = run.Lines;
        Assert.Equal(lines.Sum(l => l.FederalWithholding + l.SocialSecurityTax + l.MedicareTax) + run.EmployerTaxes, Line(SystemAccountTag.FederalPayrollTaxesPayable, false));
        Assert.Equal(lines.Sum(l => l.StateWithholding), Line(SystemAccountTag.StatePayrollTaxesPayable, false));
        Assert.True(run.WithholdingApplied);
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));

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

    // ------------------------------------------------------------------ withholding, 401(k), W-2

    private async Task Setup(decimal matchPercent, int groups, params decimal[] caps) =>
        await _t.PayrollSettings.UpdateAsync(new UpdatePayrollSettingsRequest(26, StateTaxMethod.Oregon, 0, "12-3456789", "100 Main St, Portland, OR 97201", "OR-123",
            matchPercent, groups, caps));

    private Task<EmployeeDto> SetTax(EmployeeDto e, EmployeeTaxProfile tax) =>
        _t.Employees.UpdateAsync(e.Id, new UpsertEmployeeRequest(e.Name, e.Email, e.Title, e.HourlyRate, e.BillRate, e.HireDate, e.IsActive, tax));

    private static EmployeeTaxProfile Tax(DeferralType type = DeferralType.None, decimal value = 0, DateOnly? birth = null, string? ssn = "1234") =>
        new(birth, ssn, "1 Elm St, Portland, OR 97202", W4Version.Form2020OrLater, FederalFilingStatus.Single, false, 0, 0, 0, 0, 0,
            StateFilingStatus.Single, 1, 0, type, value);

    [Fact]
    public async Task Employer_match_follows_each_pay_groups_cap()
    {
        await Setup(matchPercent: 100, groups: 2, 6, 3); // lower-paid half: up to 6% of pay; higher-paid half: 3%
        var low = await SetTax(await Hire("Low Pay", pay: 20m), Tax(DeferralType.Percent, 10));
        var high = await SetTax(await Hire("High Pay", pay: 50m), Tax(DeferralType.Percent, 10));
        Assert.Equal((1, 6m), (low.MatchGroup, low.MatchCapPercent));
        Assert.Equal((2, 3m), (high.MatchGroup, high.MatchCapPercent));
        await Log(low, Mon, 8, billable: false);   // 160.00
        await Log(high, Mon, 8, billable: false);  // 400.00

        var run = await _t.Payroll.RunAsync(new PayrollPeriodRequest(Mon, Mon.AddDays(13), Mon.AddDays(18)));

        var l = run.Lines.Single(x => x.EmployeeId == low.Id);
        var h = run.Lines.Single(x => x.EmployeeId == high.Id);
        Assert.Equal((16.00m, 9.60m), (l.Retirement, l.EmployerMatch));   // 10% deferred; match capped at 6% of 160
        Assert.Equal((40.00m, 12.00m), (h.Retirement, h.EmployerMatch));  // match capped at 3% of 400
        var entry = await _t.Db.JournalEntries.AsNoTracking().Include(j => j.Lines).ThenInclude(x => x.Account).SingleAsync(j => j.Id == run.JournalEntryId);
        Assert.Equal(21.60m, entry.Lines.Single(x => x.Account!.SystemTag == SystemAccountTag.RetirementMatchExpense).Debit);
        Assert.Equal(77.60m, entry.Lines.Single(x => x.Account!.SystemTag == SystemAccountTag.RetirementPayable).Credit);
    }

    [Fact]
    public async Task Warns_when_an_election_or_the_match_design_goes_too_high()
    {
        await Setup(matchPercent: 100, groups: 2, 3, 6); // higher earners get the bigger cap
        var e = await SetTax(await Hire(pay: 60m), Tax(DeferralType.Percent, 25)); // 25% × 124,800 = 31,200 > 24,500
        Assert.Contains(e.Warnings, w => w.Contains("more than the 2026 limit of $24,500.00"));

        var settings = await _t.PayrollSettings.GetAsync();
        Assert.Contains(settings.Warnings, w => w.Contains("nondiscrimination"));
        Assert.Contains(settings.Warnings, w => w.Contains("more than the 2026 limit"));
    }

    [Fact]
    public async Task Other_taxes_are_withheld_and_owed()
    {
        await _t.PayrollSettings.AddOregonTaxesAsync();
        var pat = await Hire(pay: 25m);
        await Log(pat, Mon, 8, billable: false); // 200.00

        var run = await _t.Payroll.RunAsync(new PayrollPeriodRequest(Mon, Mon.AddDays(13), Mon.AddDays(18)));

        Assert.Equal(1.40m, run.Lines[0].OtherTaxes); // 0.1% + 0.6% of 200
        var entry = await _t.Db.JournalEntries.AsNoTracking().Include(j => j.Lines).ThenInclude(x => x.Account).SingleAsync(j => j.Id == run.JournalEntryId);
        Assert.Equal(1.40m, entry.Lines.Single(x => x.Account!.SystemTag == SystemAccountTag.OtherPayrollTaxesPayable).Credit);
    }

    [Fact]
    public async Task Generates_and_stores_w2s_from_the_years_paychecks()
    {
        await Setup(matchPercent: 50, groups: 1, 6);
        await _t.PayrollSettings.AddOregonTaxesAsync();
        var pat = await SetTax(await Hire(pay: 40m), Tax(DeferralType.Percent, 5));
        var job = await Job();
        for (var week = 0; week < 4; week++) await Log(pat, D2025(1, 6).AddDays(7 * week), 8, job.Id);
        var r1 = await _t.Payroll.RunAsync(new PayrollPeriodRequest(D2025(1, 6), D2025(1, 19), D2025(1, 24)));
        var r2 = await _t.Payroll.RunAsync(new PayrollPeriodRequest(D2025(1, 20), D2025(2, 2), D2025(2, 7)));
        var lines = r1.Lines.Concat(r2.Lines).ToList();

        var batch = await _t.W2s.GenerateAsync(2025);

        var w2 = Assert.Single(batch.Forms);
        Assert.Equal(1_280m - 64m, w2.Wages);                       // box 1: gross less 401(k)
        Assert.Equal(lines.Sum(l => l.FederalWithholding), w2.FederalWithholding);
        Assert.Equal((1_280m, 1_280m), (w2.SocialSecurityWages, w2.MedicareWages));
        Assert.Equal(lines.Sum(l => l.SocialSecurityTax), w2.SocialSecurityTax);
        Assert.Equal((64m, true), (w2.Retirement401k, w2.RetirementPlan));
        Assert.Equal("OR PFMLI 7.68; OR STT 1.28", w2.OtherTaxes is { } o ? string.Join("; ", o.Split("; ").Order()) : null);
        Assert.Equal(("OR", 1_216m, lines.Sum(l => l.StateWithholding)), (w2.StateCode, w2.StateWages, w2.StateWithholding));
        Assert.Equal("1234", w2.SsnLast4);
        Assert.Empty(batch.Warnings);

        // Stored, regenerating replaces, and PDFs render.
        Assert.Single((await _t.W2s.ListAsync(2025)).Forms);
        var regenerated = Assert.Single((await _t.W2s.GenerateAsync(2025)).Forms); // replaces the stored forms
        Assert.Single(await _t.Db.W2Forms.Where(w => w.TaxYear == 2025).ToListAsync());
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await _t.W2s.PdfAsync(2025, regenerated.Id)).Content[..4]));
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await _t.W2s.PdfAsync(2025, null)).Content[..4]));
        Assert.Equal([2025], await _t.W2s.YearsAsync());
        await Assert.ThrowsAsync<DomainException>(() => _t.W2s.GenerateAsync(2024)); // nobody paid
        await Assert.ThrowsAsync<DomainException>(() => _t.W2s.GenerateAsync(2027)); // future
    }

    [Fact]
    public async Task Pay_stubs_show_each_paycheck_with_year_to_date_totals()
    {
        await Setup(matchPercent: 50, groups: 1, 6);
        await _t.PayrollSettings.AddOregonTaxesAsync();
        var pat = await SetTax(await Hire(pay: 40m), Tax(DeferralType.Percent, 5));
        var sam = await Hire("Sam Helper", pay: 20m);
        var job = await Job();
        await Log(pat, D2025(1, 6), 8, job.Id);                  // 320.00 job time
        await Log(pat, D2025(1, 7), 2, billable: false);         //  80.00 other time
        await Log(sam, D2025(1, 6), 5, billable: false);         // 100.00
        var r1 = await _t.Payroll.RunAsync(new PayrollPeriodRequest(D2025(1, 6), D2025(1, 19), D2025(1, 24)));
        await Log(pat, D2025(1, 20), 10, job.Id);                // 400.00
        var r2 = await _t.Payroll.RunAsync(new PayrollPeriodRequest(D2025(1, 20), D2025(2, 2), D2025(2, 7)));

        var stub = Assert.Single(await _t.PayStubs.ListAsync(r2.Id, pat.Id));
        var line1 = r1.Lines.Single(l => l.EmployeeId == pat.Id);
        var line2 = Assert.Single(r2.Lines);
        Assert.Equal((r2.Number, D2025(2, 7), true), (stub.RunNumber, stub.PayDate, stub.WithholdingApplied));
        Assert.Equal((400m, 800m), (stub.Gross.Current, stub.Gross.YearToDate));
        Assert.Equal((line2.NetPay, line1.NetPay + line2.NetPay), (stub.NetPay.Current, stub.NetPay.YearToDate));
        Assert.Equal(stub.Gross.Current - stub.TotalDeductions.Current, stub.NetPay.Current);
        Assert.Equal(stub.TotalDeductions.Current, stub.Deductions.Sum(d => d.Current));
        Assert.Equal(stub.TotalDeductions.YearToDate, stub.Deductions.Sum(d => d.YearToDate));

        var jobTime = stub.Earnings.Single(e => e.Label.Contains("job"));
        Assert.Equal((10m, 40m, 400m, 720m), (jobTime.Hours, jobTime.Rate, jobTime.Current, jobTime.YearToDate));
        var other = stub.Earnings.Single(e => e.Label.Contains("other"));
        Assert.Equal((0m, 0m, 80m), (other.Hours, other.Current, other.YearToDate)); // nothing this period, still on the year
        Assert.Equal((20m, 40m), (stub.Deductions.Single(d => d.Label.StartsWith("401(k)")).Current, stub.Deductions.Single(d => d.Label.StartsWith("401(k)")).YearToDate));
        Assert.Equal(line2.FederalWithholding, stub.Deductions.Single(d => d.Label == "Federal income tax").Current);
        Assert.Equal(line2.StateWithholding, stub.Deductions.Single(d => d.Label == "Oregon income tax").Current);
        Assert.Equal(0.40m, stub.Deductions.Single(d => d.Label.Contains("transit", StringComparison.OrdinalIgnoreCase)).Current); // 0.1% of 400
        Assert.Equal((10m, 20m), (stub.EmployerContributions.Single(c => c.Label == "401(k) match").Current, stub.EmployerContributions.Single(c => c.Label == "401(k) match").YearToDate));
        Assert.Equal((380m, 760m), (stub.FederalTaxableWages.Current, stub.FederalTaxableWages.YearToDate));
        Assert.Contains("401(k): 5% of pay", stub.TaxSettings);
        Assert.Equal(("1234", "12-3456789"), (stub.SsnLast4, stub.EmployerEin));

        // The first run's stubs cover both employees and don't count later paychecks.
        var first = await _t.PayStubs.ListAsync(r1.Id, null);
        Assert.Equal(["Pat Foreman", "Sam Helper"], first.Select(s => s.EmployeeName));
        Assert.Equal((400m, 400m), (first[0].Gross.Current, first[0].Gross.YearToDate));
        Assert.DoesNotContain(await _t.PayStubs.ListAsync(r2.Id, null), s => s.EmployeeId == sam.Id); // Sam wasn't paid in run 2

        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await _t.PayStubs.PdfAsync(r1.Id, null)).Content[..4]));
        Assert.EndsWith("-pat-foreman.pdf", (await _t.PayStubs.PdfAsync(r2.Id, pat.Id)).FileName);
        await Assert.ThrowsAsync<NotFoundException>(() => _t.PayStubs.ListAsync(r2.Id, sam.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => _t.PayStubs.ListAsync(Guid.NewGuid(), null));
    }

    private static DateOnly D2025(int m, int d) => new(2025, m, d);
}
