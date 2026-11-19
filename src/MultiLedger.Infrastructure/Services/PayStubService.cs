using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Payroll;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Reports;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Services;

/// <summary>
/// Pay stubs (earnings statements) for each employee in a payroll run, built on demand from the stored run lines
/// and timecards, so they always match the posted payroll. Year-to-date columns cover paychecks dated in the same
/// calendar year up to and including this one.
/// </summary>
public sealed class PayStubService(AppDbContext db, TenantContext tenantContext)
{
    private sealed record Paycheck(Guid RunId, Guid EmployeeId, PayrollRunLine Line, bool Withheld);

    public async Task<IReadOnlyList<PayStubDto>> ListAsync(Guid runId, Guid? employeeId, CancellationToken ct = default)
    {
        var run = await db.PayrollRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, ct) ?? throw new NotFoundException("Payroll run", runId);
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantContext.RequireTenantId(), ct);
        var taxNames = (await db.OtherPayrollTaxes.AsNoTracking().ToListAsync(ct))
            .GroupBy(t => t.W2Label).ToDictionary(g => g.Key, g => g.First().Name);

        // Paychecks in the same calendar year up to and including this run (same-day runs ordered by number).
        var year = run.PayDate.Year;
        var ytdRuns = await db.PayrollRuns.AsNoTracking()
            .Where(r => r.PayDate >= new DateOnly(year, 1, 1) && (r.PayDate < run.PayDate || (r.PayDate == run.PayDate && r.Number <= run.Number)))
            .Select(r => r.Id).ToListAsync(ct);
        var linesQ = db.PayrollRunLines.AsNoTracking().Where(l => ytdRuns.Contains(l.PayrollRunId));
        var cardsQ = db.Timecards.AsNoTracking().Where(t => t.PayrollRunId != null && ytdRuns.Contains(t.PayrollRunId.Value));
        if (employeeId is { } only)
        {
            linesQ = linesQ.Where(l => l.EmployeeId == only);
            cardsQ = cardsQ.Where(t => t.EmployeeId == only);
        }
        var lines = await linesQ.ToListAsync(ct);
        var cards = await cardsQ.ToListAsync(ct);

        // Runs made before withholding existed have no lines: their paychecks were gross pay with nothing withheld.
        var withLines = lines.Select(l => l.PayrollRunId).ToHashSet();
        var paychecks = lines.Select(l => new Paycheck(l.PayrollRunId, l.EmployeeId, l, true))
            .Concat(cards.Where(t => !withLines.Contains(t.PayrollRunId!.Value)).GroupBy(t => (Run: t.PayrollRunId!.Value, t.EmployeeId))
                .Select(g => new Paycheck(g.Key.Run, g.Key.EmployeeId, LegacyLine(g.ToList()), false)))
            .ToList();

        var current = paychecks.Where(p => p.RunId == runId).ToList();
        if (employeeId is { } id && current.Count == 0) throw new NotFoundException("Pay stub", id);
        var employees = await db.Employees.AsNoTracking().Where(e => current.Select(c => c.EmployeeId).Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);

        return current.Select(c => Build(run, tenant, employees[c.EmployeeId], c,
                paychecks.Where(p => p.EmployeeId == c.EmployeeId).ToList(),
                cards.Where(t => t.EmployeeId == c.EmployeeId).ToList(), taxNames))
            .OrderBy(s => s.EmployeeName).ToList();
    }

    /// <summary>One employee's stub, or every stub in the run (one per page) when <paramref name="employeeId"/> is null.</summary>
    public async Task<ExportFile> PdfAsync(Guid runId, Guid? employeeId, CancellationToken ct = default)
    {
        var stubs = await ListAsync(runId, employeeId, ct);
        if (stubs.Count == 0) throw new NotFoundException("Pay stub", runId);
        var slug = await db.Tenants.Where(t => t.Id == tenantContext.RequireTenantId()).Select(t => t.Slug).SingleAsync(ct);
        var stem = $"{slug}-paystub-{stubs[0].PayDate:yyyy-MM-dd}-run{stubs[0].RunNumber}";
        var name = employeeId is null ? $"{stem}.pdf" : $"{stem}-{Slug(stubs[0].EmployeeName)}.pdf";
        return new ExportFile(name, "application/pdf", PayStubPdfRenderer.Render(stubs));
    }

    private static PayStubDto Build(PayrollRun run, Domain.Tenancy.Tenant tenant, Employee e, Paycheck now, List<Paycheck> ytd,
        List<Timecard> cards, Dictionary<string, string> taxNames)
    {
        var (cur, all) = (now.Line, ytd.Select(p => p.Line).ToList());
        PayStubLineDto Row(string label, Func<PayrollRunLine, decimal> f) => new(label, null, null, f(cur), all.Sum(f));

        // Earnings: job (billable) time and other time, from the timecards paid in this run.
        var earnings = new List<PayStubLineDto>();
        foreach (var (billable, label) in new[] { (true, "Regular pay - job time"), (false, "Regular pay - other time") })
        {
            var mine = cards.Where(t => t.PayrollRunId == run.Id && t.Billable == billable).ToList();
            var year = cards.Where(t => t.Billable == billable).ToList();
            if (mine.Count == 0 && year.Count == 0) continue;
            var rates = mine.Select(t => t.HourlyRate).Distinct().ToList();
            earnings.Add(new PayStubLineDto(label, mine.Sum(t => t.Hours), rates.Count == 1 ? rates[0] : null, mine.Sum(t => t.Cost), year.Sum(t => t.Cost)));
        }

        var stateLabel = tenant.StateTaxMethod == StateTaxMethod.Oregon ? "Oregon income tax" : "State income tax";
        var deductions = new List<PayStubLineDto>();
        // Income and payroll taxes are always listed (even at 0.00); 401(k) and other taxes only when there were any this year.
        void Deduction(string label, Func<PayrollRunLine, decimal> f, bool always = false)
        {
            var row = Row(label, f);
            if (always || row.Current != 0 || row.YearToDate != 0) deductions.Add(row);
        }
        Deduction("401(k) (pre-tax)", l => l.Retirement);
        Deduction("Federal income tax", l => l.FederalWithholding, always: true);
        Deduction("Social Security", l => l.SocialSecurityTax, always: true);
        Deduction("Medicare", l => l.MedicareTax, always: true);
        Deduction(stateLabel, l => l.StateWithholding, always: tenant.StateTaxMethod != StateTaxMethod.None);
        var other = all.SelectMany(OtherTaxes).Select(t => t.Label).Distinct().Order(StringComparer.Ordinal);
        foreach (var label in other)
            Deduction(taxNames.GetValueOrDefault(label, label), l => OtherTaxes(l).Where(t => t.Label == label).Sum(t => t.Amount));

        var employer = new List<PayStubLineDto>();
        foreach (var row in new[] { Row("401(k) match", l => l.EmployerMatch), Row("Social Security", l => l.EmployerSocialSecurity), Row("Medicare", l => l.EmployerMedicare) })
            if (row.Current != 0 || row.YearToDate != 0) employer.Add(row);

        return new PayStubDto(run.Id, run.Number, e.Id, e.Name, e.Title, e.Address, e.SsnLast4,
            tenant.Name, tenant.EmployerAddress, tenant.EmployerEin, run.PeriodStart, run.PeriodEnd, run.PayDate, now.Withheld,
            TaxSettings(e, tenant), earnings, deductions, employer,
            Row("Gross pay", l => l.GrossPay), Row("Federal taxable wages", l => l.FederalTaxableWages),
            Row("Total deductions", l => l.EmployeeDeductions), Row("Net pay", l => l.NetPay));
    }

    private static IEnumerable<(string Label, decimal Amount)> OtherTaxes(PayrollRunLine l) =>
        (l.OtherTaxDetail ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')).Where(p => p.Length == 2)
            .Select(p => (p[0], decimal.Parse(p[1], CultureInfo.InvariantCulture)));

    private static PayrollRunLine LegacyLine(List<Timecard> cards)
    {
        var gross = cards.Sum(t => t.Cost);
        return new PayrollRunLine
        {
            EmployeeId = cards[0].EmployeeId, Hours = cards.Sum(t => t.Hours), GrossPay = gross,
            FederalTaxableWages = gross, SocialSecurityWages = gross, MedicareWages = gross, StateTaxableWages = gross, NetPay = gross,
        };
    }

    private static IReadOnlyList<string> TaxSettings(Employee e, Domain.Tenancy.Tenant tenant)
    {
        var status = e.FederalFilingStatus switch
        {
            FederalFilingStatus.MarriedFilingJointly => "Married filing jointly",
            FederalFilingStatus.HeadOfHousehold => "Head of household",
            _ => "Single or married filing separately",
        };
        var federal = e.W4Version == W4Version.Form2019OrEarlier
            ? $"Federal: {status}, {Plural(e.FederalAllowances, "allowance")} (2019 or earlier W-4)"
            : $"Federal: {status}{(e.MultipleJobs ? ", multiple jobs" : "")} (2020 or later W-4)";
        if (e.ExtraWithholding > 0) federal += $", plus {Money.Usd(e.ExtraWithholding)} extra";
        var result = new List<string> { federal };
        if (tenant.StateTaxMethod == StateTaxMethod.Oregon)
            result.Add($"Oregon: {(e.StateFilingStatus == StateFilingStatus.Married ? "Married" : "Single")}, {Plural(e.StateAllowances, "allowance")}" +
                       (e.ExtraStateWithholding > 0 ? $", plus {Money.Usd(e.ExtraStateWithholding)} extra" : ""));
        result.Add(e.RetirementDeferralType switch
        {
            DeferralType.Percent => $"401(k): {e.RetirementDeferralValue.ToString("0.##", CultureInfo.InvariantCulture)}% of pay",
            DeferralType.FixedAmount => $"401(k): {Money.Usd(e.RetirementDeferralValue)} per paycheck",
            _ => "401(k): not contributing",
        });
        return result;
    }

    private static string Plural(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";
    private static string Slug(string s) => new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
}
