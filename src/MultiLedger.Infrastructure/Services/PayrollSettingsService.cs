using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Payroll;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Services;

/// <summary>The organization's payroll settings, other taxes and 401(k) match groups, loaded once per operation.</summary>
internal sealed class PayrollSetup
{
    public required Tenant Tenant { get; init; }
    public required List<OtherPayrollTax> OtherTaxes { get; init; }
    public required decimal[] Caps { get; init; }
    public required Dictionary<Guid, int> Groups { get; init; }

    public static async Task<PayrollSetup> LoadAsync(AppDbContext db, TenantContext tenantContext, CancellationToken ct)
    {
        var tenantId = tenantContext.RequireTenantId();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        var taxes = await db.OtherPayrollTaxes.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct);
        var active = await db.Employees.AsNoTracking().Where(e => e.IsActive).Select(e => new { e.Id, e.Name, e.HourlyRate }).ToListAsync(ct);
        var groups = Math.Max(1, tenant.RetirementMatchGroups);
        return new PayrollSetup
        {
            Tenant = tenant,
            OtherTaxes = taxes,
            Caps = ParseCaps(tenant.RetirementMatchCaps, groups),
            Groups = PayrollCalculator.AssignMatchGroups(active.Select(e => (e.Id, e.Name, AnnualPay(e.HourlyRate))).ToList(), groups),
        };
    }

    /// <summary>Annual pay used to rank employees into match groups: the pay rate at full time (2,080 hours).</summary>
    public static decimal AnnualPay(decimal hourlyRate) => hourlyRate * 2080;

    /// <summary>An employee's match group and cap. Inactive employees fall in the lowest-paid group.</summary>
    public (int Group, decimal Cap) MatchFor(Guid employeeId) => Groups.TryGetValue(employeeId, out var g) ? (g, Caps[g - 1]) : (1, Caps[0]);

    public PayrollContext Context(int taxYear) => new(taxYear, Tenant.PayPeriodsPerYear, Tenant.StateTaxMethod, Tenant.StateFlatRate,
        Tenant.RetirementMatchPercent, OtherTaxes.Where(t => t.IsActive).Select(t => new OtherTaxRule(t.Name, t.W2Label, t.RatePercent, t.AnnualWageBase)).ToList());

    public static decimal[] ParseCaps(string caps, int groups)
    {
        var values = caps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0).ToList();
        if (values.Count == 0) values.Add(0);
        while (values.Count < groups) values.Add(values[^1]);
        return values.Take(groups).ToArray();
    }
}

/// <summary>Payroll settings (pay frequency, state tax, employer IDs, 401(k) match and groups) and other taxes.</summary>
public sealed partial class PayrollSettingsService(AppDbContext db, TenantContext tenantContext, TimeProvider clock)
{
    public static readonly int[] PayFrequencies = [52, 26, 24, 12];
    public const int MaxMatchGroups = 20;

    public async Task<PayrollSettingsDto> GetAsync(CancellationToken ct = default) => ToDto(await PayrollSetup.LoadAsync(db, tenantContext, ct), await EmployeesAsync(ct));

    public async Task<PayrollSettingsDto> UpdateAsync(UpdatePayrollSettingsRequest req, CancellationToken ct = default)
    {
        if (!PayFrequencies.Contains(req.PayPeriodsPerYear)) throw new DomainException("Pay periods per year must be 52, 26, 24 or 12.");
        if (!Enum.IsDefined(req.StateTaxMethod)) throw new DomainException("Choose a state tax method.");
        if (req.StateFlatRate is < 0 or > 20) throw new DomainException("The flat state rate must be between 0% and 20%.");
        if (req.MatchPercent is < 0 or > 200) throw new DomainException("The match must be between 0% and 200% of deferrals.");
        if (req.MatchGroups is < 1 or > MaxMatchGroups) throw new DomainException($"Use between 1 and {MaxMatchGroups} match groups.");
        if (req.MatchCaps.Count != req.MatchGroups) throw new DomainException("Enter one match cap for each group.");
        if (req.MatchCaps.Any(c => c is < 0 or > 100)) throw new DomainException("Match caps must be between 0% and 100% of pay.");
        if (!string.IsNullOrWhiteSpace(req.EmployerEin) && !Ein().IsMatch(req.EmployerEin.Trim())) throw new DomainException("Enter the EIN as 12-3456789.");

        var tenant = await db.Tenants.SingleAsync(t => t.Id == tenantContext.RequireTenantId(), ct);
        tenant.PayPeriodsPerYear = req.PayPeriodsPerYear;
        tenant.StateTaxMethod = req.StateTaxMethod;
        tenant.StateFlatRate = req.StateTaxMethod == StateTaxMethod.FlatRate ? req.StateFlatRate : 0;
        tenant.EmployerEin = Clean(req.EmployerEin, 20);
        tenant.EmployerAddress = Clean(req.EmployerAddress, 300);
        tenant.StateEmployerId = Clean(req.StateEmployerId, 30);
        tenant.RetirementMatchPercent = req.MatchPercent;
        tenant.RetirementMatchGroups = req.MatchGroups;
        tenant.RetirementMatchCaps = string.Join(",", req.MatchCaps.Select(c => c.ToString("0.##", CultureInfo.InvariantCulture)));
        await db.SaveChangesAsync(ct);
        return await GetAsync(ct);
    }

    public async Task<OtherTaxDto> CreateTaxAsync(UpsertOtherTaxRequest req, CancellationToken ct = default)
    {
        var tax = new OtherPayrollTax();
        tax.Set(req.Name, req.W2Label, req.RatePercent, req.AnnualWageBase, req.IsActive);
        db.OtherPayrollTaxes.Add(tax);
        await db.SaveChangesAsync(ct);
        return ToDto(tax);
    }

    public async Task<OtherTaxDto> UpdateTaxAsync(Guid id, UpsertOtherTaxRequest req, CancellationToken ct = default)
    {
        var tax = await db.OtherPayrollTaxes.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Tax", id);
        tax.Set(req.Name, req.W2Label, req.RatePercent, req.AnnualWageBase, req.IsActive);
        await db.SaveChangesAsync(ct);
        return ToDto(tax);
    }

    /// <summary>Adds Oregon's employee-paid payroll taxes for 2026 if they aren't set up yet.</summary>
    public async Task<IReadOnlyList<OtherTaxDto>> AddOregonTaxesAsync(CancellationToken ct = default)
    {
        var existing = await db.OtherPayrollTaxes.Select(t => t.W2Label).ToListAsync(ct);
        foreach (var (name, label, rate, wageBase) in OregonTaxes)
        {
            if (existing.Contains(label)) continue;
            var tax = new OtherPayrollTax();
            tax.Set(name, label, rate, wageBase, true);
            db.OtherPayrollTaxes.Add(tax);
        }
        await db.SaveChangesAsync(ct);
        return (await db.OtherPayrollTaxes.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct)).Select(ToDto).ToList();
    }

    /// <summary>Oregon statewide transit tax (0.1% of wages) and the Paid Leave Oregon employee share (60% of 1%, up to $184,500), 2026.</summary>
    public static readonly (string Name, string Label, decimal Rate, decimal? WageBase)[] OregonTaxes =
    [
        ("Oregon statewide transit tax", "OR STT", 0.1m, null),
        ("Paid Leave Oregon (employee share)", "OR PFMLI", 0.6m, 184_500m),
    ];

    private async Task<List<Employee>> EmployeesAsync(CancellationToken ct) =>
        await db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.Name).ToListAsync(ct);

    private PayrollSettingsDto ToDto(PayrollSetup setup, List<Employee> employees)
    {
        var t = setup.Tenant;
        var members = employees
            .Select(e => (e, setup.MatchFor(e.Id)))
            .OrderBy(x => x.Item2.Group).ThenBy(x => x.e.HourlyRate).ThenBy(x => x.e.Name)
            .Select(x => new MatchGroupMemberDto(x.e.Id, x.e.Name, PayrollSetup.AnnualPay(x.e.HourlyRate), x.Item2.Group, x.Item2.Cap)).ToList();

        var warnings = new List<string>();
        var caps = setup.Caps;
        for (var i = 1; i < caps.Length; i++)
            if (caps[i] > caps[i - 1])
            {
                warnings.Add($"Group {i + 1} (higher paid) has a larger match cap ({caps[i]}%) than group {i} ({caps[i - 1]}%). Matching higher earners at a higher rate can fail the plan's nondiscrimination (ACP) test.");
                break;
            }
        if (t.RetirementMatchPercent > 0 && caps.All(c => c == 0)) warnings.Add("The match percent is set, but every group's cap is 0%, so no match will be paid.");
        if (t.RetirementMatchGroups > Math.Max(1, employees.Count)) warnings.Add($"There are more match groups ({t.RetirementMatchGroups}) than active employees ({employees.Count}); some groups are empty.");
        if (string.IsNullOrWhiteSpace(t.EmployerEin)) warnings.Add("Enter the employer EIN; it's required on W-2s.");
        var year = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).Year;
        foreach (var e in employees)
            warnings.AddRange(PayrollCalculator.ProjectElection(e.TaxProfile, e.Name, e.HourlyRate, t.PayPeriodsPerYear, t.RetirementMatchPercent, setup.MatchFor(e.Id).Cap, year));

        return new PayrollSettingsDto(t.PayPeriodsPerYear, t.StateTaxMethod, t.StateFlatRate, t.EmployerEin, t.EmployerAddress, t.StateEmployerId,
            t.RetirementMatchPercent, t.RetirementMatchGroups, caps, members, setup.OtherTaxes.Select(ToDto).ToList(), warnings);
    }

    private static OtherTaxDto ToDto(OtherPayrollTax t) => new(t.Id, t.Name, t.W2Label, t.RatePercent, t.AnnualWageBase, t.IsActive);
    private static string? Clean(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];

    [GeneratedRegex(@"^\d{2}-\d{7}$")]
    private static partial Regex Ein();
}
