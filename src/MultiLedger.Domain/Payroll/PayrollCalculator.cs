using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Payroll;

public sealed record OtherTaxRule(string Name, string W2Label, decimal RatePercent, decimal? AnnualWageBase);

/// <summary>Organization-wide payroll settings that apply to one run.</summary>
public sealed record PayrollContext(
    int TaxYear, int PayPeriodsPerYear, StateTaxMethod StateMethod, decimal StateFlatRate, decimal MatchPercent,
    IReadOnlyList<OtherTaxRule> OtherTaxes)
{
    /// <summary>Computed (not stored) so a copy made with a different <see cref="TaxYear"/> gets that year's tables.</summary>
    public TaxTables Tables => TaxTables.For(TaxYear);
}

/// <summary>An employee's totals earlier in the same calendar year, before this paycheck.</summary>
public sealed record YearToDate(decimal Gross, decimal SocialSecurityWages, decimal MedicareWages, decimal Retirement, decimal EmployerMatch)
{
    public static readonly YearToDate Zero = new(0, 0, 0, 0, 0);
}

public enum NoticeLevel { Info = 1, Warning = 2 }

public sealed record PayrollNotice(NoticeLevel Level, string Message);

/// <summary>Everything for one employee's paycheck.</summary>
public sealed record PayCalculation(
    decimal Gross, decimal Retirement, decimal EmployerMatch,
    decimal FederalTaxableWages, decimal FederalWithholding,
    decimal SocialSecurityWages, decimal SocialSecurityTax, decimal MedicareWages, decimal MedicareTax,
    decimal StateTaxableWages, decimal StateWithholding,
    decimal OtherTaxes, string? OtherTaxDetail,
    decimal EmployerSocialSecurity, decimal EmployerMedicare, decimal NetPay,
    IReadOnlyList<PayrollNotice> Notices);

/// <summary>
/// Calculates one paycheck: 401(k) deferral and employer match within IRS limits, federal income tax
/// (Pub 15-T percentage method for automated payroll, both W-4 versions), Social Security and Medicare
/// (including the additional 0.9% over $200,000), state withholding (Oregon formula or a flat rate) and
/// employer-defined other taxes. Pure and deterministic, so it can be tested against published examples.
/// </summary>
public static class PayrollCalculator
{
    public static PayCalculation Calculate(
        EmployeeTaxProfile e, string employeeName, decimal gross, decimal matchCapPercent, YearToDate ytd, PayrollContext ctx,
        decimal? priorYearSocialSecurityWages = null)
    {
        var t = ctx.Tables;
        var notices = new List<PayrollNotice>();
        if (!t.IsExact)
            notices.Add(new(NoticeLevel.Info, $"Withholding uses the built-in {t.Year} tax tables; {ctx.TaxYear} tables aren't available."));

        // ---- 401(k) deferral, limited by §402(g) (plus catch-up for age 50+) ----
        var requested = e.RetirementDeferralType switch
        {
            DeferralType.Percent => Money.Round(gross * e.RetirementDeferralValue / 100),
            DeferralType.FixedAmount => e.RetirementDeferralValue,
            _ => 0m,
        };
        var limit = t.DeferralLimitFor(e.BirthDate, ctx.TaxYear, out var catchUp);
        var room = Math.Max(0, limit - ytd.Retirement);
        var deferral = Math.Min(requested, Math.Min(room, gross));
        if (requested > gross && room >= gross)
            notices.Add(new(NoticeLevel.Warning, $"{employeeName}: the 401(k) deferral of {Money.Usd(requested)} is more than this paycheck's gross pay; reduced to {Money.Usd(deferral)}."));
        else if (deferral < requested)
            notices.Add(new(NoticeLevel.Warning, $"{employeeName}: 401(k) deferral reduced from {Money.Usd(requested)} to {Money.Usd(deferral)}; the {ctx.TaxYear} limit of {Money.Usd(limit)}{(catchUp > 0 ? $" (including {Money.Usd(catchUp)} catch-up)" : "")} is reached."));
        if (catchUp > 0 && priorYearSocialSecurityWages > t.RothCatchUpWageThreshold && ytd.Retirement + deferral > t.DeferralLimit)
            notices.Add(new(NoticeLevel.Warning, $"{employeeName}: earned over {Money.Usd(t.RothCatchUpWageThreshold)} last year, so catch-up contributions must be Roth. MultiLedger records all deferrals as pre-tax; have the plan administrator designate them as Roth."));

        PayCalculation Compute(decimal deferralAmount)
        {
            // ---- Employer match: % of deferral, capped at the group's % of pay, on pay up to §401(a)(17) ----
            var matchable = Math.Min(gross, Math.Max(0, t.CompensationLimit - ytd.Gross));
            var cap = Money.Round(matchable * matchCapPercent / 100);
            var match = Math.Min(Money.Round(deferralAmount * ctx.MatchPercent / 100), cap);
            // §415(c): employee deferrals (excluding catch-up) plus employer contributions.
            var deferralsCounted = Math.Min(ytd.Retirement + deferralAmount, t.DeferralLimit); // catch-up doesn't count
            var additionsRoom = Math.Max(0, t.AnnualAdditionsLimit - deferralsCounted - ytd.EmployerMatch);
            var localNotices = new List<PayrollNotice>();
            if (match > additionsRoom)
            {
                localNotices.Add(new(NoticeLevel.Warning, $"{employeeName}: employer match reduced from {Money.Usd(match)} to {Money.Usd(additionsRoom)}; the {ctx.TaxYear} limit of {Money.Usd(t.AnnualAdditionsLimit)} on total contributions is reached."));
                match = additionsRoom;
            }

            // ---- Federal income tax ----
            var federalTaxable = gross - deferralAmount;
            var federal = Money.Round(FederalWithholding(e, federalTaxable, ctx));

            // ---- Social Security and Medicare (401(k) deferrals are still FICA wages) ----
            var ssWages = Math.Min(gross, Math.Max(0, t.SocialSecurityWageBase - ytd.SocialSecurityWages));
            var ss = Money.Round(ssWages * t.SocialSecurityRate);
            var medicareWages = gross;
            var additionalWages = Math.Max(0, ytd.MedicareWages + medicareWages - Math.Max(t.AdditionalMedicareThreshold, ytd.MedicareWages));
            var medicare = Money.Round(medicareWages * t.MedicareRate + additionalWages * t.AdditionalMedicareRate);

            // ---- State ----
            var stateTaxable = gross - deferralAmount;
            var state = ctx.StateMethod switch
            {
                StateTaxMethod.Oregon => Money.Round(t.OregonAnnual(stateTaxable * ctx.PayPeriodsPerYear, federal * ctx.PayPeriodsPerYear, e.StateFilingStatus, e.StateAllowances) / ctx.PayPeriodsPerYear) + e.ExtraStateWithholding,
                StateTaxMethod.FlatRate => Money.Round(stateTaxable * ctx.StateFlatRate / 100) + e.ExtraStateWithholding,
                _ => 0m,
            };

            // ---- Other employee taxes (on gross wages, up to each tax's annual wage base) ----
            var details = new List<string>();
            decimal other = 0;
            foreach (var rule in ctx.OtherTaxes)
            {
                var subject = rule.AnnualWageBase is { } wageBase ? Math.Min(gross, Math.Max(0, wageBase - ytd.Gross)) : gross;
                var amount = Money.Round(subject * rule.RatePercent / 100);
                if (amount == 0) continue;
                other += amount;
                details.Add($"{rule.W2Label}={amount:0.00}");
            }

            var net = gross - deferralAmount - federal - ss - medicare - state - other;
            return new PayCalculation(gross, deferralAmount, match, federalTaxable, federal, ssWages, ss, medicareWages, medicare,
                stateTaxable, state, other, details.Count == 0 ? null : string.Join(";", details),
                Money.Round(ssWages * t.SocialSecurityRate), Money.Round(medicareWages * t.MedicareRate), net, localNotices);
        }

        var result = Compute(deferral);
        // Never pay a negative net: give up 401(k) first (taxes go up slightly as the deferral goes down).
        for (var i = 0; i < 5 && result.NetPay < 0 && result.Retirement > 0; i++)
            result = Compute(Math.Max(0, result.Retirement + result.NetPay - 0.01m));
        if (result.Retirement < deferral)
            notices.Add(new(NoticeLevel.Warning, $"{employeeName}: 401(k) deferral reduced to {Money.Usd(result.Retirement)} so take-home pay isn't negative."));
        if (result.NetPay < 0)
            notices.Add(new(NoticeLevel.Warning, $"{employeeName}: withholding is more than gross pay ({Money.Usd(result.NetPay)}); check extra withholding amounts."));
        return result with { Notices = notices.Concat(result.Notices).ToList() };
    }

    /// <summary>Federal income tax for one pay period (Pub 15-T Worksheet 1A, automated payroll).</summary>
    public static decimal FederalWithholding(EmployeeTaxProfile e, decimal taxableWages, PayrollContext ctx)
    {
        var t = ctx.Tables;
        var periods = ctx.PayPeriodsPerYear;
        var annual = taxableWages * periods;                                            // 1c
        decimal adjusted;
        IReadOnlyList<TaxBracket> table;
        if (e.W4Version == W4Version.Form2019OrEarlier)
        {
            adjusted = Math.Max(0, annual - e.FederalAllowances * t.AllowanceValue);   // 1j–1l
            table = e.FederalFilingStatus == FederalFilingStatus.MarriedFilingJointly ? t.StandardMarried : t.StandardSingle;
        }
        else
        {
            var line1e = annual + e.OtherIncome;
            var line1g = e.MultipleJobs ? 0 : e.FederalFilingStatus == FederalFilingStatus.MarriedFilingJointly ? t.Line1gMarried : t.Line1gOther;
            adjusted = Math.Max(0, line1e - (e.Deductions + line1g));                  // 1i
            table = (e.FederalFilingStatus, e.MultipleJobs) switch
            {
                (FederalFilingStatus.MarriedFilingJointly, false) => t.StandardMarried,
                (FederalFilingStatus.MarriedFilingJointly, true) => t.CheckboxMarried,
                (FederalFilingStatus.HeadOfHousehold, false) => t.StandardHeadOfHousehold,
                (FederalFilingStatus.HeadOfHousehold, true) => t.CheckboxHeadOfHousehold,
                (_, false) => t.StandardSingle,
                (_, true) => t.CheckboxSingle,
            };
        }
        var tentative = TaxTables.Apply(table, adjusted) / periods;                     // 2h
        var afterCredits = Math.Max(0, tentative - (e.W4Version == W4Version.Form2020OrLater ? e.DependentsCredit / periods : 0)); // 3c
        return afterCredits + e.ExtraWithholding;                                       // 4b
    }

    /// <summary>
    /// Splits employees into <paramref name="groups"/> equal-size groups by annual pay (group 1 = lowest paid),
    /// e.g. 4 = quartiles, 5 = quintiles. Ties are broken by name so the result is stable.
    /// </summary>
    public static Dictionary<Guid, int> AssignMatchGroups(IReadOnlyList<(Guid Id, string Name, decimal AnnualPay)> employees, int groups)
    {
        var ordered = employees.OrderBy(e => e.AnnualPay).ThenBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.Id).ToList();
        var n = Math.Max(1, groups);
        return ordered.Select((e, i) => (e.Id, Group: Math.Min(n, i * n / Math.Max(1, ordered.Count) + 1))).ToDictionary(x => x.Id, x => x.Group);
    }

    /// <summary>Warnings for an employee's 401(k) election, projected over a full year at their current pay rate.</summary>
    public static IReadOnlyList<string> ProjectElection(EmployeeTaxProfile e, string name, decimal hourlyRate, int payPeriodsPerYear,
        decimal matchPercent, decimal matchCapPercent, int taxYear)
    {
        var t = TaxTables.For(taxYear);
        var warnings = new List<string>();
        if (e.RetirementDeferralType == DeferralType.None) return warnings;
        var annualPay = hourlyRate * 2080;
        var perPeriodPay = annualPay / payPeriodsPerYear;
        var annualDeferral = e.RetirementDeferralType == DeferralType.Percent ? annualPay * e.RetirementDeferralValue / 100 : e.RetirementDeferralValue * payPeriodsPerYear;
        var limit = t.DeferralLimitFor(e.BirthDate, taxYear, out var catchUp);
        if (e.RetirementDeferralType == DeferralType.FixedAmount && e.RetirementDeferralValue > perPeriodPay)
            warnings.Add($"{name}: {Money.Usd(e.RetirementDeferralValue)} per pay period is more than full-time pay of about {Money.Usd(perPeriodPay)}; deferrals will be limited to gross pay.");
        if (annualDeferral > limit)
            warnings.Add($"{name}: this election would defer about {Money.Usd(annualDeferral)} a year, more than the {taxYear} limit of {Money.Usd(limit)}{(catchUp > 0 ? $" (including {Money.Usd(catchUp)} catch-up)" : catchUp == 0 && e.BirthDate is null ? " (no birth date, so no catch-up)" : "")}. Deferrals will stop when the limit is reached.");
        else if (e.RetirementDeferralType == DeferralType.Percent && e.RetirementDeferralValue > 50)
            warnings.Add($"{name}: deferring {e.RetirementDeferralValue}% of pay leaves little take-home pay after taxes.");
        var annualMatch = Math.Min(Math.Min(annualDeferral, limit) * matchPercent / 100, Math.Min(annualPay, t.CompensationLimit) * matchCapPercent / 100);
        if (Math.Min(annualDeferral, t.DeferralLimit) + annualMatch > t.AnnualAdditionsLimit)
            warnings.Add($"{name}: deferrals plus employer match (about {Money.Usd(Math.Min(annualDeferral, t.DeferralLimit) + annualMatch)}) would exceed the {taxYear} limit of {Money.Usd(t.AnnualAdditionsLimit)} on total contributions; the match will be reduced.");
        return warnings;
    }
}
