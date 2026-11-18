using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Payroll;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;

namespace MultiLedger.Infrastructure.Services;

public sealed class EmployeeService(AppDbContext db)
{
    public async Task<IReadOnlyList<EmployeeDto>> ListAsync(bool includeInactive = true, CancellationToken ct = default)
    {
        var q = db.Employees.AsNoTracking();
        if (!includeInactive) q = q.Where(e => e.IsActive);
        return (await q.OrderBy(e => e.Name).ToListAsync(ct)).Select(ToDto).ToList();
    }

    public async Task<EmployeeDto> CreateAsync(UpsertEmployeeRequest req, CancellationToken ct = default)
    {
        var employee = new Employee();
        employee.Set(req.Name, req.Email, req.Title, req.HourlyRate, req.BillRate, req.HireDate, req.IsActive);
        db.Employees.Add(employee);
        await db.SaveChangesAsync(ct);
        return ToDto(employee);
    }

    /// <summary>Rate changes apply to time recorded from now on; existing timecards keep the rate they were recorded at.</summary>
    public async Task<EmployeeDto> UpdateAsync(Guid id, UpsertEmployeeRequest req, CancellationToken ct = default)
    {
        var employee = await db.Employees.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Employee", id);
        employee.Set(req.Name, req.Email, req.Title, req.HourlyRate, req.BillRate, req.HireDate, req.IsActive);
        await db.SaveChangesAsync(ct);
        return ToDto(employee);
    }

    internal static EmployeeDto ToDto(Employee e) => new(e.Id, e.Name, e.Email, e.Title, e.HourlyRate, e.BillRate, e.HireDate, e.IsActive);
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
/// Pays gross wages for unpaid time and reports hours and job costs. A payroll run pays every unpaid
/// timecard dated on or before the end of its period (so late-entered time is paid in the next run)
/// and posts Dr Direct Labor (billable) / Dr Wages Expense (non-billable) / Cr Cash on the pay date.
/// </summary>
public sealed class PayrollService(AppDbContext db, JournalService journal)
{
    public const int MaxSummaryDays = 3_653; // ten years

    public async Task<PayrollPreviewDto> PreviewAsync(PayrollPeriodRequest req, CancellationToken ct = default)
    {
        PayrollRun.ValidatePeriod(req.PeriodStart, req.PeriodEnd, req.PayDate);
        var lines = Summarize(await UnpaidThroughAsync(req.PeriodEnd, ct));
        return new PayrollPreviewDto(req.PeriodStart, req.PeriodEnd, req.PayDate, lines,
            lines.Sum(l => l.Hours), lines.Sum(l => l.BillableHours), lines.Sum(l => l.DirectLabor), lines.Sum(l => l.IndirectWages), lines.Sum(l => l.GrossPay));
    }

    public async Task<PayrollRunDto> RunAsync(PayrollPeriodRequest req, CancellationToken ct = default)
    {
        PayrollRun.ValidatePeriod(req.PeriodStart, req.PeriodEnd, req.PayDate);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.PayrollRuns.AnyAsync(r => r.PeriodStart <= req.PeriodEnd && r.PeriodEnd >= req.PeriodStart, ct))
            throw new DomainException("Payroll has already been run for part of this period.");

        var timecards = await db.Timecards.Include(t => t.Employee).Where(t => t.PayrollRunId == null && t.Date <= req.PeriodEnd).ToListAsync(ct);
        if (timecards.Count == 0) throw new DomainException("There is no unpaid time on or before the end of this period.");
        var lines = Summarize(timecards);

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
        var directLabor = await journal.GetSystemAccountAsync(SystemAccountTag.DirectLabor, ct);
        var wages = await journal.GetSystemAccountAsync(SystemAccountTag.WagesExpense, ct);
        var cash = await journal.GetSystemAccountAsync(SystemAccountTag.Cash, ct);
        var entry = await journal.CreatePostedSystemEntryAsync(
            req.PayDate, $"Payroll #{run.Number} for {req.PeriodStart:MMM d} – {req.PeriodEnd:MMM d, yyyy}", JournalSource.Payroll, run.Id,
            [
                (directLabor.Id, run.DirectLabor, 0m, "Billable time"),
                (wages.Id, run.IndirectWages, 0m, "Non-billable time"),
                (cash.Id, 0m, run.GrossPay, "Net pay"),
            ], ct);
        run.JournalEntryId = entry.Id;
        db.PayrollRuns.Add(run);
        foreach (var t in timecards) t.PayrollRunId = run.Id;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(run, lines);
    }

    public async Task<IReadOnlyList<PayrollRunDto>> ListRunsAsync(CancellationToken ct = default) =>
        (await db.PayrollRuns.AsNoTracking().OrderByDescending(r => r.Number).ToListAsync(ct)).Select(r => ToDto(r, [])).ToList();

    public async Task<PayrollRunDto> GetRunAsync(Guid id, CancellationToken ct = default)
    {
        var run = await db.PayrollRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Payroll run", id);
        var timecards = await db.Timecards.AsNoTracking().Include(t => t.Employee).Where(t => t.PayrollRunId == id).ToListAsync(ct);
        return ToDto(run, Summarize(timecards));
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

    private async Task<List<Timecard>> UnpaidThroughAsync(DateOnly end, CancellationToken ct) =>
        await db.Timecards.AsNoTracking().Include(t => t.Employee).Where(t => t.PayrollRunId == null && t.Date <= end).ToListAsync(ct);

    private static List<PayrollLineDto> Summarize(IEnumerable<Timecard> timecards) =>
        timecards.GroupBy(t => t.EmployeeId).Select(g =>
        {
            var direct = g.Where(t => t.Billable).Sum(t => t.Cost);
            var indirect = g.Where(t => !t.Billable).Sum(t => t.Cost);
            return new PayrollLineDto(g.Key, g.First().Employee?.Name ?? "", g.Sum(t => t.Hours), g.Where(t => t.Billable).Sum(t => t.Hours),
                direct, indirect, direct + indirect);
        }).OrderBy(l => l.EmployeeName).ToList();

    private static PayrollRunDto ToDto(PayrollRun r, IReadOnlyList<PayrollLineDto> lines) => new(
        r.Id, r.Number, r.PeriodStart, r.PeriodEnd, r.PayDate, r.TotalHours, r.BillableHours, r.DirectLabor, r.IndirectWages, r.GrossPay,
        r.JournalEntryId, lines);
}
