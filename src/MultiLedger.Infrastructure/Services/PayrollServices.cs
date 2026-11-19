using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Payroll;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Services;

public sealed class EmployeeService(AppDbContext db, TenantContext tenantContext, TimeProvider clock)
{
    public async Task<IReadOnlyList<EmployeeDto>> ListAsync(bool includeInactive = true, CancellationToken ct = default)
    {
        var setup = await PayrollSetup.LoadAsync(db, tenantContext, ct);
        var q = db.Employees.AsNoTracking();
        if (!includeInactive) q = q.Where(e => e.IsActive);
        return (await q.OrderBy(e => e.Name).ToListAsync(ct)).Select(e => ToDto(e, setup)).ToList();
    }

    public async Task<EmployeeDto> CreateAsync(UpsertEmployeeRequest req, CancellationToken ct = default)
    {
        var employee = new Employee();
        employee.Set(req.Name, req.Email, req.Title, req.HourlyRate, req.BillRate, req.HireDate, req.IsActive);
        if (req.Tax is { } tax) employee.SetTaxProfile(tax);
        db.Employees.Add(employee);
        await db.SaveChangesAsync(ct);
        return ToDto(employee, await PayrollSetup.LoadAsync(db, tenantContext, ct));
    }

    /// <summary>Rate changes apply to time recorded from now on; existing timecards keep the rate they were recorded at.</summary>
    public async Task<EmployeeDto> UpdateAsync(Guid id, UpsertEmployeeRequest req, CancellationToken ct = default)
    {
        var employee = await db.Employees.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Employee", id);
        employee.Set(req.Name, req.Email, req.Title, req.HourlyRate, req.BillRate, req.HireDate, req.IsActive);
        if (req.Tax is { } tax) employee.SetTaxProfile(tax);
        await db.SaveChangesAsync(ct);
        return ToDto(employee, await PayrollSetup.LoadAsync(db, tenantContext, ct));
    }

    private EmployeeDto ToDto(Employee e, PayrollSetup setup)
    {
        var (group, cap) = setup.MatchFor(e.Id);
        var warnings = PayrollCalculator.ProjectElection(e.TaxProfile, e.Name, e.HourlyRate, setup.Tenant.PayPeriodsPerYear,
            setup.Tenant.RetirementMatchPercent, cap, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).Year);
        return new EmployeeDto(e.Id, e.Name, e.Email, e.Title, e.HourlyRate, e.BillRate, e.HireDate, e.IsActive, e.TaxProfile, group, cap, warnings);
    }
}

public sealed class TimecardService(AppDbContext db)
{
    public const int MaxListDays = 93;

    /// <summary>Timecards dated <paramref name="from"/>..<paramref name="to"/> (default: the last 14 days).</summary>
    public async Task<IReadOnlyList<TimecardDto>> ListAsync(DateOnly? from, DateOnly? to, Guid? employeeId, Guid? estimateId, DateOnly today, CancellationToken ct = default)
    {
        var end = to ?? today;
        var start = from ?? end.AddDays(-13);
        if (end < start) throw new DomainException("'To' must be on or after 'From'.");
        if (end.DayNumber - start.DayNumber >= MaxListDays) throw new DomainException($"Choose a range of at most {MaxListDays} days.");
        var q = Query().Where(t => t.Date >= start && t.Date <= end);
        if (employeeId.HasValue) q = q.Where(t => t.EmployeeId == employeeId.Value);
        if (estimateId.HasValue) q = q.Where(t => t.EstimateId == estimateId.Value);
        var rows = await q.ToListAsync(ct);
        return rows.OrderByDescending(t => t.Date).ThenBy(t => t.Employee!.Name).Select(ToDto).ToList();
    }

    public async Task<TimecardDto> CreateAsync(UpsertTimecardRequest req, CancellationToken ct = default)
    {
        var employee = await LoadEmployeeAsync(req.EmployeeId, req.Date, ct);
        var timecard = new Timecard { EmployeeId = employee.Id, HourlyRate = employee.HourlyRate };
        timecard.Set(req.Date, req.Hours, req.Billable, req.EstimateId, req.Description);
        await ValidateAsync(timecard, ct);
        db.Timecards.Add(timecard);
        await db.SaveChangesAsync(ct);
        return ToDto(await Query().SingleAsync(t => t.Id == timecard.Id, ct));
    }

    public async Task<TimecardDto> UpdateAsync(Guid id, UpsertTimecardRequest req, CancellationToken ct = default)
    {
        var timecard = await db.Timecards.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Timecard", id);
        timecard.EnsureUnpaid();
        if (req.EmployeeId != timecard.EmployeeId)
        {
            var employee = await LoadEmployeeAsync(req.EmployeeId, req.Date, ct);
            timecard.EmployeeId = employee.Id;
            timecard.HourlyRate = employee.HourlyRate;
        }
        timecard.Set(req.Date, req.Hours, req.Billable, req.EstimateId, req.Description);
        await ValidateAsync(timecard, ct);
        await db.SaveChangesAsync(ct);
        return ToDto(await Query().SingleAsync(t => t.Id == timecard.Id, ct));
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var timecard = await db.Timecards.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Timecard", id);
        timecard.EnsureUnpaid();
        db.Timecards.Remove(timecard);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Employee> LoadEmployeeAsync(Guid id, DateOnly date, CancellationToken ct)
    {
        var employee = await db.Employees.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Employee", id);
        if (!employee.IsActive) throw new DomainException($"{employee.Name} is inactive.");
        if (date < employee.HireDate) throw new DomainException($"{employee.Name} wasn't hired until {employee.HireDate:yyyy-MM-dd}.");
        return employee;
    }

    private async Task ValidateAsync(Timecard t, CancellationToken ct)
    {
        if (t.EstimateId.HasValue)
        {
            var status = await db.Estimates.Where(e => e.Id == t.EstimateId.Value).Select(e => (EstimateStatus?)e.Status).SingleOrDefaultAsync(ct)
                ?? throw new NotFoundException("Job", t.EstimateId.Value);
            if (status is not (EstimateStatus.Accepted or EstimateStatus.Converted))
                throw new DomainException("Time can only be charged to an accepted job.");
        }
        var sameDay = await db.Timecards.Where(x => x.EmployeeId == t.EmployeeId && x.Date == t.Date && x.Id != t.Id)
            .Select(x => x.Hours).ToListAsync(ct);
        if (sameDay.Sum() + t.Hours > Timecard.MaxHoursPerDay)
            throw new DomainException($"That would be more than {Timecard.MaxHoursPerDay:0} hours on {t.Date:yyyy-MM-dd} for this employee.");
    }

    private IQueryable<Timecard> Query() =>
        db.Timecards.AsNoTracking().Include(t => t.Employee).Include(t => t.Estimate).ThenInclude(e => e!.Client);

    internal static TimecardDto ToDto(Timecard t) => new(
        t.Id, t.EmployeeId, t.Employee?.Name ?? "", t.Date, t.Hours, t.Billable,
        t.EstimateId, t.Estimate?.Number, t.Estimate?.Client?.Name, t.Description, t.HourlyRate, t.Cost, t.PayrollRunId);
}

/// <summary>
/// Runs payroll. A run pays every unpaid timecard dated on or before the end of its period (so late-entered time
/// is paid in the next run). Each employee's paycheck is calculated by <see cref="PayrollCalculator"/> (401(k),
/// federal, Social Security, Medicare, state and other taxes), stored as a <see cref="PayrollRunLine"/>, and the run
/// posts one journal entry on the pay date:
///   Dr Direct Labor (billable gross) · Dr Wages Expense (other gross) · Dr Payroll Tax Expense (employer FICA)
///   · Dr 401(k) Match Expense · Cr Cash (net pay) · Cr Federal Payroll Taxes Payable (income tax + employee and
///   employer FICA) · Cr State Withholding Payable · Cr Other Payroll Taxes Payable · Cr 401(k) Contributions Payable.
/// </summary>
public sealed class PayrollService(AppDbContext db, JournalService journal, TenantContext tenantContext)
{
    public const int MaxSummaryDays = 3_653; // ten years

    public async Task<PayrollPreviewDto> PreviewAsync(PayrollPeriodRequest req, CancellationToken ct = default)
    {
        PayrollRun.ValidatePeriod(req.PeriodStart, req.PeriodEnd, req.PayDate);
        var timecards = await db.Timecards.AsNoTracking().Include(t => t.Employee).Where(t => t.PayrollRunId == null && t.Date <= req.PeriodEnd).ToListAsync(ct);
        var (lines, warnings) = await CalculateAsync(timecards, req.PayDate, ct);
        var dtos = lines.Select(l => ToLineDto(l.Line)).ToList();
        return new PayrollPreviewDto(req.PeriodStart, req.PeriodEnd, req.PayDate, dtos,
            dtos.Sum(l => l.Hours), dtos.Sum(l => l.BillableHours), dtos.Sum(l => l.DirectLabor), dtos.Sum(l => l.IndirectWages), dtos.Sum(l => l.GrossPay),
            dtos.Sum(l => l.Retirement), dtos.Sum(l => l.EmployerMatch), lines.Sum(l => l.Line.EmployeeDeductions - l.Line.Retirement),
            dtos.Sum(l => l.EmployerTaxes), dtos.Sum(l => l.NetPay), warnings);
    }

    public async Task<PayrollRunDto> RunAsync(PayrollPeriodRequest req, CancellationToken ct = default)
    {
        PayrollRun.ValidatePeriod(req.PeriodStart, req.PeriodEnd, req.PayDate);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.PayrollRuns.AnyAsync(r => r.PeriodStart <= req.PeriodEnd && r.PeriodEnd >= req.PeriodStart, ct))
            throw new DomainException("Payroll has already been run for part of this period.");

        var timecards = await db.Timecards.Include(t => t.Employee).Where(t => t.PayrollRunId == null && t.Date <= req.PeriodEnd).ToListAsync(ct);
        if (timecards.Count == 0) throw new DomainException("There is no unpaid time on or before the end of this period.");
        var (calculated, warnings) = await CalculateAsync(timecards, req.PayDate, ct);
        var lines = calculated.Select(c => c.Line).ToList();

        var run = new PayrollRun
        {
            Number = (await db.PayrollRuns.MaxAsync(r => (int?)r.Number, ct) ?? 0) + 1,
            PeriodStart = req.PeriodStart,
            PeriodEnd = req.PeriodEnd,
            PayDate = req.PayDate,
            TotalHours = lines.Sum(l => l.Hours),
            BillableHours = lines.Sum(l => l.BillableHours),
            DirectLabor = lines.Sum(l => l.DirectLabor),
            IndirectWages = lines.Sum(l => l.IndirectWages),
            GrossPay = lines.Sum(l => l.GrossPay),
        };
        decimal Sum(Func<PayrollRunLine, decimal> f) => lines.Sum(f);
        var federal = Sum(l => l.FederalWithholding + l.SocialSecurityTax + l.MedicareTax + l.EmployerSocialSecurity + l.EmployerMedicare);
        var entry = await journal.CreatePostedSystemEntryAsync(
            req.PayDate, $"Payroll #{run.Number} for {req.PeriodStart:MMM d} – {req.PeriodEnd:MMM d, yyyy}", JournalSource.Payroll, run.Id,
            [
                (await Account(SystemAccountTag.DirectLabor), run.DirectLabor, 0m, "Billable time (gross)"),
                (await Account(SystemAccountTag.WagesExpense), run.IndirectWages, 0m, "Non-billable time (gross)"),
                (await Account(SystemAccountTag.PayrollTaxExpense), Sum(l => l.EmployerTaxes), 0m, "Employer Social Security and Medicare"),
                (await Account(SystemAccountTag.RetirementMatchExpense), Sum(l => l.EmployerMatch), 0m, "Employer 401(k) match"),
                (await Account(SystemAccountTag.Cash), 0m, Sum(l => l.NetPay), "Net pay"),
                (await Account(SystemAccountTag.FederalPayrollTaxesPayable), 0m, federal, "Federal income tax, Social Security and Medicare"),
                (await Account(SystemAccountTag.StatePayrollTaxesPayable), 0m, Sum(l => l.StateWithholding), "State income tax withheld"),
                (await Account(SystemAccountTag.OtherPayrollTaxesPayable), 0m, Sum(l => l.OtherTaxes), "Other employee taxes"),
                (await Account(SystemAccountTag.RetirementPayable), 0m, Sum(l => l.Retirement + l.EmployerMatch), "401(k) deferrals and match"),
            ], ct);
        run.JournalEntryId = entry.Id;
        db.PayrollRuns.Add(run);
        foreach (var l in lines) l.PayrollRunId = run.Id;
        db.PayrollRunLines.AddRange(lines);
        foreach (var t in timecards) t.PayrollRunId = run.Id;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(run, lines, warnings, withholdingApplied: true);

        async Task<Guid> Account(SystemAccountTag tag) => (await journal.GetSystemAccountAsync(tag, ct)).Id;
    }

    public async Task<IReadOnlyList<PayrollRunDto>> ListRunsAsync(CancellationToken ct = default)
    {
        var runs = await db.PayrollRuns.AsNoTracking().OrderByDescending(r => r.Number).ToListAsync(ct);
        var lines = (await db.PayrollRunLines.AsNoTracking().ToListAsync(ct)).GroupBy(l => l.PayrollRunId).ToDictionary(g => g.Key, g => g.ToList());
        return runs.Select(r => lines.TryGetValue(r.Id, out var ls)
            ? ToDto(r, ls, [], withholdingApplied: true, includeLines: false)
            : ToDto(r, [], [], withholdingApplied: false, includeLines: false)).ToList();
    }

    public async Task<PayrollRunDto> GetRunAsync(Guid id, CancellationToken ct = default)
    {
        var run = await db.PayrollRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Payroll run", id);
        var lines = await db.PayrollRunLines.AsNoTracking().Include(l => l.Employee).Where(l => l.PayrollRunId == id).ToListAsync(ct);
        if (lines.Count == 0)
        {
            // Runs made before withholding existed: gross pay only.
            var timecards = await db.Timecards.AsNoTracking().Include(t => t.Employee).Where(t => t.PayrollRunId == id).ToListAsync(ct);
            var legacy = timecards.GroupBy(t => t.EmployeeId).Select(g => Gross(g.Key, g.ToList())).ToList();
            foreach (var l in legacy) l.NetPay = l.GrossPay;
            return ToDto(run, legacy, [], withholdingApplied: false);
        }
        return ToDto(run, lines, [], withholdingApplied: true);
    }

    /// <summary>Hours per employee for <paramref name="from"/>..<paramref name="to"/>, split into billable and other time.</summary>
    public async Task<HoursSummaryDto> HoursSummaryAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        ValidateRange(from, to);
        var employees = await db.Employees.AsNoTracking().OrderBy(e => e.Name).ToListAsync(ct);
        var rows = (await db.Timecards.AsNoTracking().Where(t => t.Date >= from && t.Date <= to)
                .Select(t => new { t.EmployeeId, t.Hours, t.Billable, t.HourlyRate }).ToListAsync(ct))
            .GroupBy(t => t.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<HoursSummaryRowDto>();
        foreach (var e in employees)
        {
            if (!rows.TryGetValue(e.Id, out var ts)) continue;
            var total = ts.Sum(t => t.Hours);
            var billable = ts.Where(t => t.Billable).Sum(t => t.Hours);
            result.Add(new HoursSummaryRowDto(e.Id, e.Name, e.Title, total, billable, total - billable,
                total == 0 ? 0 : Math.Round(billable / total, 4), ts.Sum(t => Money.Round(t.Hours * t.HourlyRate)), Money.Round(billable * e.BillRate)));
        }
        var hours = result.Sum(r => r.TotalHours);
        var billableHours = result.Sum(r => r.BillableHours);
        return new HoursSummaryDto(from, to, result, hours, billableHours, hours == 0 ? 0 : Math.Round(billableHours / hours, 4),
            result.Sum(r => r.LaborCost), result.Sum(r => r.BillableValue));
    }

    /// <summary>Accepted and converted jobs whose estimate is dated <paramref name="from"/>..<paramref name="to"/>, newest first.</summary>
    public async Task<IReadOnlyList<JobCostDto>> JobCostsAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        ValidateRange(from, to);
        var jobs = await db.Estimates.AsNoTracking().Include(e => e.Client)
            .Where(e => (e.Status == EstimateStatus.Accepted || e.Status == EstimateStatus.Converted) && e.IssueDate >= from && e.IssueDate <= to)
            .ToListAsync(ct);
        var ids = jobs.Select(j => j.Id).ToList();
        var materials = (await db.PurchaseOrders.AsNoTracking()
                .Where(p => p.EstimateId != null && ids.Contains(p.EstimateId.Value) && p.Status != PurchaseOrderStatus.Draft && p.Status != PurchaseOrderStatus.Cancelled)
                .Select(p => new { p.EstimateId, p.Total }).ToListAsync(ct))
            .GroupBy(p => p.EstimateId!.Value).ToDictionary(g => g.Key, g => g.Sum(p => p.Total));
        var labor = (await db.Timecards.AsNoTracking().Where(t => t.Billable && t.EstimateId != null && ids.Contains(t.EstimateId.Value))
                .Select(t => new { t.EstimateId, t.Hours, t.HourlyRate }).ToListAsync(ct))
            .GroupBy(t => t.EstimateId!.Value).ToDictionary(g => g.Key, g => (Hours: g.Sum(t => t.Hours), Cost: g.Sum(t => Money.Round(t.Hours * t.HourlyRate))));

        return jobs.OrderByDescending(j => j.IssueDate).ThenByDescending(j => j.Number).Select(j =>
        {
            var m = materials.GetValueOrDefault(j.Id);
            var (hours, cost) = labor.GetValueOrDefault(j.Id);
            var profit = j.Total - m - cost;
            return new JobCostDto(j.Id, j.Number, j.Client?.Name ?? "", j.IssueDate, j.Status.ToString(), j.Total, m, hours, cost, profit,
                j.Total == 0 ? 0 : Math.Round(profit / j.Total, 4), j.Status == EstimateStatus.Converted);
        }).ToList();
    }

    private static void ValidateRange(DateOnly from, DateOnly to)
    {
        if (to < from) throw new DomainException("'To' must be on or after 'From'.");
        if (to.DayNumber - from.DayNumber > MaxSummaryDays) throw new DomainException("Choose a range of at most ten years.");
    }


    /// <summary>Calculates each employee's paycheck from their unpaid timecards, using year-to-date totals for limits.</summary>
    private async Task<(List<(Employee Employee, PayrollRunLine Line)> Lines, List<string> Warnings)> CalculateAsync(List<Timecard> timecards, DateOnly payDate, CancellationToken ct)
    {
        var setup = await PayrollSetup.LoadAsync(db, tenantContext, ct);
        var ctx = setup.Context(payDate.Year);
        var ytd = await YearToDateAsync(payDate.Year, ct);
        var priorYear = await YearToDateAsync(payDate.Year - 1, ct);
        var warnings = new List<string>();
        var result = new List<(Employee, PayrollRunLine)>();
        foreach (var group in timecards.GroupBy(t => t.EmployeeId).OrderBy(g => g.First().Employee?.Name))
        {
            var employee = group.First().Employee!;
            var gross = Gross(employee.Id, group.ToList());
            var (_, cap) = setup.MatchFor(employee.Id);
            var pay = PayrollCalculator.Calculate(employee.TaxProfile, employee.Name, gross.GrossPay, cap,
                ytd.GetValueOrDefault(employee.Id) ?? YearToDate.Zero, ctx, priorYear.GetValueOrDefault(employee.Id)?.SocialSecurityWages);
            foreach (var n in pay.Notices) if (!warnings.Contains(n.Message)) warnings.Add(n.Message);
            gross.Employee = employee;
            gross.Retirement = pay.Retirement;
            gross.EmployerMatch = pay.EmployerMatch;
            gross.FederalTaxableWages = pay.FederalTaxableWages;
            gross.FederalWithholding = pay.FederalWithholding;
            gross.SocialSecurityWages = pay.SocialSecurityWages;
            gross.SocialSecurityTax = pay.SocialSecurityTax;
            gross.MedicareWages = pay.MedicareWages;
            gross.MedicareTax = pay.MedicareTax;
            gross.StateTaxableWages = pay.StateTaxableWages;
            gross.StateWithholding = pay.StateWithholding;
            gross.OtherTaxes = pay.OtherTaxes;
            gross.OtherTaxDetail = pay.OtherTaxDetail;
            gross.EmployerSocialSecurity = pay.EmployerSocialSecurity;
            gross.EmployerMedicare = pay.EmployerMedicare;
            gross.NetPay = pay.NetPay;
            result.Add((employee, gross));
        }
        return (result, warnings);
    }

    /// <summary>Totals per employee for paychecks dated in <paramref name="year"/>, including gross-only runs made before withholding existed.</summary>
    internal async Task<Dictionary<Guid, YearToDate>> YearToDateAsync(int year, CancellationToken ct)
    {
        var (start, end) = (new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        var runIds = await db.PayrollRuns.Where(r => r.PayDate >= start && r.PayDate <= end).Select(r => r.Id).ToListAsync(ct);
        var lines = await db.PayrollRunLines.AsNoTracking().Where(l => runIds.Contains(l.PayrollRunId)).ToListAsync(ct);
        var withLines = lines.Select(l => l.PayrollRunId).ToHashSet();
        var legacyRuns = runIds.Where(id => !withLines.Contains(id)).ToList();
        var legacy = (await db.Timecards.AsNoTracking().Where(t => t.PayrollRunId != null && legacyRuns.Contains(t.PayrollRunId.Value))
                .Select(t => new { t.EmployeeId, t.Hours, t.HourlyRate }).ToListAsync(ct))
            .GroupBy(t => t.EmployeeId).ToDictionary(g => g.Key, g => g.Sum(t => Money.Round(t.Hours * t.HourlyRate)));
        var wageBase = TaxTables.For(year).SocialSecurityWageBase;
        return lines.Select(l => l.EmployeeId).Concat(legacy.Keys).Distinct().ToDictionary(id => id, id =>
        {
            var mine = lines.Where(l => l.EmployeeId == id).ToList();
            var old = legacy.GetValueOrDefault(id);
            return new YearToDate(mine.Sum(l => l.GrossPay) + old, Math.Min(wageBase, mine.Sum(l => l.SocialSecurityWages) + old),
                mine.Sum(l => l.MedicareWages) + old, mine.Sum(l => l.Retirement), mine.Sum(l => l.EmployerMatch));
        });
    }

    private static PayrollRunLine Gross(Guid employeeId, List<Timecard> timecards)
    {
        var direct = timecards.Where(t => t.Billable).Sum(t => t.Cost);
        var indirect = timecards.Where(t => !t.Billable).Sum(t => t.Cost);
        return new PayrollRunLine
        {
            EmployeeId = employeeId,
            Employee = timecards[0].Employee,
            Hours = timecards.Sum(t => t.Hours),
            BillableHours = timecards.Where(t => t.Billable).Sum(t => t.Hours),
            DirectLabor = direct,
            IndirectWages = indirect,
            GrossPay = direct + indirect,
            FederalTaxableWages = direct + indirect,
            SocialSecurityWages = direct + indirect,
            MedicareWages = direct + indirect,
            StateTaxableWages = direct + indirect,
        };
    }

    private static PayrollLineDto ToLineDto(PayrollRunLine l) => new(
        l.EmployeeId, l.Employee?.Name ?? "", l.Hours, l.BillableHours, l.DirectLabor, l.IndirectWages, l.GrossPay,
        l.Retirement, l.EmployerMatch, l.FederalWithholding, l.SocialSecurityTax, l.MedicareTax, l.StateWithholding, l.OtherTaxes, l.NetPay, l.EmployerTaxes);

    /// <param name="withholdingApplied">False for runs made before withholding existed: those paid gross wages only.</param>
    private static PayrollRunDto ToDto(PayrollRun r, IReadOnlyList<PayrollRunLine> lines, IReadOnlyList<string> warnings, bool withholdingApplied, bool includeLines = true)
    {
        decimal Sum(Func<PayrollRunLine, decimal> f) => lines.Sum(f);
        return new PayrollRunDto(r.Id, r.Number, r.PeriodStart, r.PeriodEnd, r.PayDate, r.TotalHours, r.BillableHours, r.DirectLabor, r.IndirectWages, r.GrossPay,
            Sum(l => l.Retirement), Sum(l => l.EmployerMatch), Sum(l => l.EmployeeDeductions - l.Retirement), Sum(l => l.EmployerTaxes),
            withholdingApplied ? Sum(l => l.NetPay) : r.GrossPay, r.JournalEntryId, withholdingApplied,
            includeLines ? lines.OrderBy(l => l.Employee?.Name).Select(ToLineDto).ToList() : [], warnings);
    }
}
