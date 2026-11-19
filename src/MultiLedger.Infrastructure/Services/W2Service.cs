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
/// Generates and stores Form W-2 for every employee paid in a tax year, from the payroll records (paychecks dated
/// in that year). Regenerating a year replaces its W-2s. PDFs are substitute employee copies (Copies B, C and 2)
/// with the SSN truncated to the last four digits, as the IRS allows on employee copies.
/// </summary>
public sealed class W2Service(AppDbContext db, TenantContext tenantContext, TimeProvider clock)
{
    public async Task<W2BatchDto> GenerateAsync(int year, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (year < 2000 || year > today.Year) throw new DomainException($"Choose a tax year from 2000 to {today.Year}.");
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantContext.RequireTenantId(), ct);
        var (start, end) = (new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));

        var runIds = await db.PayrollRuns.Where(r => r.PayDate >= start && r.PayDate <= end).Select(r => r.Id).ToListAsync(ct);
        var lines = await db.PayrollRunLines.AsNoTracking().Where(l => runIds.Contains(l.PayrollRunId)).ToListAsync(ct);
        var withLines = lines.Select(l => l.PayrollRunId).ToHashSet();
        var legacyRuns = runIds.Where(id => !withLines.Contains(id)).ToList();
        var legacy = (await db.Timecards.AsNoTracking().Where(t => t.PayrollRunId != null && legacyRuns.Contains(t.PayrollRunId.Value))
                .Select(t => new { t.EmployeeId, t.Hours, t.HourlyRate }).ToListAsync(ct))
            .GroupBy(t => t.EmployeeId).ToDictionary(g => g.Key, g => g.Sum(t => Money.Round(t.Hours * t.HourlyRate)));
        var employeeIds = lines.Select(l => l.EmployeeId).Concat(legacy.Keys).Distinct().ToList();
        if (employeeIds.Count == 0) throw new DomainException($"No one was paid in {year}, so there are no W-2s to generate.");
        var employees = await db.Employees.AsNoTracking().Where(e => employeeIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);

        var warnings = new List<string>();
        if (year == today.Year) warnings.Add($"{year} isn't over yet, so these W-2s are drafts. Regenerate them after the last payroll of the year.");
        if (string.IsNullOrWhiteSpace(tenant.EmployerEin)) warnings.Add("The employer EIN is missing (Payroll settings).");
        if (string.IsNullOrWhiteSpace(tenant.EmployerAddress)) warnings.Add("The employer address is missing (Payroll settings).");
        if (legacy.Count > 0)
            warnings.Add($"{Money.Usd(legacy.Values.Sum())} of {year} pay was processed before withholding existed, so no taxes were withheld on it. It's included as wages.");

        var wageBase = TaxTables.For(year).SocialSecurityWageBase;
        var forms = new List<W2Form>();
        foreach (var id in employeeIds)
        {
            var e = employees[id];
            var mine = lines.Where(l => l.EmployeeId == id).ToList();
            var old = legacy.GetValueOrDefault(id);
            if (e.SsnLast4 is null) warnings.Add($"{e.Name} has no SSN (last four digits) on file.");
            if (e.Address is null) warnings.Add($"{e.Name} has no address on file.");
            var box14 = mine.SelectMany(l => (l.OtherTaxDetail ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
                .Select(p => p.Split('=')).Where(p => p.Length == 2)
                .GroupBy(p => p[0]).Select(g => $"{g.Key} {g.Sum(p => decimal.Parse(p[1], CultureInfo.InvariantCulture)).ToString("0.00", CultureInfo.InvariantCulture)}");
            forms.Add(new W2Form
            {
                TaxYear = year,
                EmployeeId = id,
                EmployeeName = e.Name,
                EmployeeAddress = e.Address,
                SsnLast4 = e.SsnLast4,
                EmployerName = tenant.Name,
                EmployerAddress = tenant.EmployerAddress,
                EmployerEin = tenant.EmployerEin,
                StateCode = tenant.StateTaxMethod == StateTaxMethod.Oregon ? "OR" : null,
                StateEmployerId = tenant.StateEmployerId,
                Wages = mine.Sum(l => l.FederalTaxableWages) + old,
                FederalWithholding = mine.Sum(l => l.FederalWithholding),
                SocialSecurityWages = Math.Min(wageBase, mine.Sum(l => l.SocialSecurityWages) + old),
                SocialSecurityTax = mine.Sum(l => l.SocialSecurityTax),
                MedicareWages = mine.Sum(l => l.MedicareWages) + old,
                MedicareTax = mine.Sum(l => l.MedicareTax),
                Retirement401k = mine.Sum(l => l.Retirement),
                RetirementPlan = mine.Any(l => l.Retirement > 0 || l.EmployerMatch > 0),
                OtherTaxes = string.Join("; ", box14) is { Length: > 0 } text ? text : null,
                StateWages = tenant.StateTaxMethod == StateTaxMethod.None ? 0 : mine.Sum(l => l.StateTaxableWages) + old,
                StateWithholding = mine.Sum(l => l.StateWithholding),
                GeneratedUtc = clock.GetUtcNow().UtcDateTime,
            });
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.W2Forms.RemoveRange(await db.W2Forms.Where(w => w.TaxYear == year).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        db.W2Forms.AddRange(forms);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new W2BatchDto(year, forms.OrderBy(f => f.EmployeeName).Select(ToDto).ToList(), warnings);
    }

    public async Task<W2BatchDto> ListAsync(int year, CancellationToken ct = default) =>
        new(year, (await db.W2Forms.AsNoTracking().Where(w => w.TaxYear == year).OrderBy(w => w.EmployeeName).ToListAsync(ct)).Select(ToDto).ToList(), []);

    public async Task<IReadOnlyList<int>> YearsAsync(CancellationToken ct = default) =>
        await db.W2Forms.Select(w => w.TaxYear).Distinct().OrderByDescending(y => y).ToListAsync(ct);

    /// <summary>One W-2, or every W-2 for a year (one employee per page) when <paramref name="id"/> is null.</summary>
    public async Task<ExportFile> PdfAsync(int year, Guid? id, CancellationToken ct = default)
    {
        var q = db.W2Forms.AsNoTracking().Where(w => w.TaxYear == year);
        if (id is { } one) q = q.Where(w => w.Id == one);
        var forms = await q.OrderBy(w => w.EmployeeName).ToListAsync(ct);
        if (forms.Count == 0) throw new NotFoundException("W-2", id?.ToString() ?? year.ToString(CultureInfo.InvariantCulture));
        var slug = await db.Tenants.Where(t => t.Id == tenantContext.RequireTenantId()).Select(t => t.Slug).SingleAsync(ct);
        var name = id is null ? $"{slug}-w2-{year}.pdf" : $"{slug}-w2-{year}-{Slug(forms[0].EmployeeName)}.pdf";
        return new ExportFile(name, "application/pdf", W2PdfRenderer.Render(forms));
    }

    private static string Slug(string s) => new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');

    internal static W2Dto ToDto(W2Form w) => new(w.Id, w.TaxYear, w.EmployeeId, w.EmployeeName, w.SsnLast4, w.Wages, w.FederalWithholding,
        w.SocialSecurityWages, w.SocialSecurityTax, w.MedicareWages, w.MedicareTax, w.Retirement401k, w.RetirementPlan, w.OtherTaxes,
        w.StateCode, w.StateWages, w.StateWithholding, w.GeneratedUtc);
}
