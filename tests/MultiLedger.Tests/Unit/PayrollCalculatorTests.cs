using MultiLedger.Domain.Payroll;

namespace MultiLedger.Tests.Unit;

/// <summary>
/// Withholding checked against hand calculations from IRS Pub 15-T (2026) Worksheet 1A and annual tables,
/// Oregon 150-206-436 (2026), and the 2026 FICA and 401(k) limits. All examples are biweekly (26 periods).
/// </summary>
public sealed class PayrollCalculatorTests
{
    private static readonly PayrollContext Biweekly = new(2026, 26, StateTaxMethod.Oregon, 0, 0, []);

    private static EmployeeTaxProfile Profile(
        FederalFilingStatus status = FederalFilingStatus.Single, W4Version version = W4Version.Form2020OrLater, bool multipleJobs = false,
        decimal dependents = 0, int allowances = 0, StateFilingStatus state = StateFilingStatus.Single, int stateAllowances = 0,
        DeferralType deferral = DeferralType.None, decimal deferralValue = 0, DateOnly? birth = null, decimal extra = 0) =>
        new(birth, null, null, version, status, multipleJobs, dependents, 0, 0, extra, allowances, state, stateAllowances, 0, deferral, deferralValue);

    [Theory]
    // Single: 2,000 × 26 = 52,000 − 8,600 (line 1g) = 43,400 → 1,240 + 12% × 23,500 = 4,060 ÷ 26
    [InlineData(FederalFilingStatus.Single, false, 0, 2000, 156.15)]
    // Married jointly: 78,000 − 12,900 = 65,100 → 2,480 + 12% × 21,000 = 5,000 ÷ 26 = 192.31, less 4,400 ÷ 26 dependents credit
    [InlineData(FederalFilingStatus.MarriedFilingJointly, false, 4400, 3000, 23.08)]
    // Head of household: 43,400 → 1,770 + 12% × 10,150 = 2,988 ÷ 26
    [InlineData(FederalFilingStatus.HeadOfHousehold, false, 0, 2000, 114.92)]
    // Step 2 checked (no line 1g), single checkbox table: 52,000 → 2,900 + 22% × 18,750 = 7,025 ÷ 26
    [InlineData(FederalFilingStatus.Single, true, 0, 2000, 270.19)]
    public void Federal_withholding_for_2020_and_later_forms(FederalFilingStatus status, bool multipleJobs, double dependents, double wages, double expected) =>
        Assert.Equal((decimal)expected, Math.Round(PayrollCalculator.FederalWithholding(Profile(status, multipleJobs: multipleJobs, dependents: (decimal)dependents), (decimal)wages, Biweekly), 2));

    [Fact]
    public void Federal_withholding_for_older_forms_uses_4300_per_allowance()
    {
        // 52,000 − 1 × 4,300 = 47,700 → 1,240 + 12% × 27,800 = 4,576 ÷ 26 = 176.00
        var oneAllowance = Profile(version: W4Version.Form2019OrEarlier, allowances: 1);
        Assert.Equal(176.00m, Math.Round(PayrollCalculator.FederalWithholding(oneAllowance, 2000, Biweekly), 2));
        // Extra withholding is added per period.
        Assert.Equal(201.00m, Math.Round(PayrollCalculator.FederalWithholding(oneAllowance with { ExtraWithholding = 25 }, 2000, Biweekly), 2));
        // Many allowances: no withholding, never negative.
        Assert.Equal(0m, PayrollCalculator.FederalWithholding(Profile(version: W4Version.Form2019OrEarlier, allowances: 20), 2000, Biweekly));
    }

    [Fact]
    public void Oregon_matches_the_published_example_and_high_wage_rules()
    {
        var t = TaxTables.Y2026;
        // 150-206-436 example 1: wages 25,000, federal 1,000, single, 0 allowances → BASE 21,090 → 941 + 0.0875 × 9,690
        Assert.Equal(1_788.875m, t.OregonAnnual(25_000, 1_000, StateFilingStatus.Single, 0));
        // Single, 4 allowances (married table), wages 132,000: subtraction phased out to 5,250, allowances disallowed over 100,000
        // BASE = 132,000 − 5,250 − 5,820 = 120,930 → 1,357 + 0.0875 × 98,130
        Assert.Equal(9_943.375m, t.OregonAnnual(132_000, 21_098, StateFilingStatus.Single, 4));
        // Married, wages 300,000: no federal subtraction, no allowances; BASE = 294,180 → 21,237 + 0.099 × 44,180
        Assert.Equal(25_610.82m, t.OregonAnnual(300_000, 60_000, StateFilingStatus.Married, 2));
        Assert.Equal(0m, t.OregonAnnual(1_000, 0, StateFilingStatus.Single, 5));
    }

    [Fact]
    public void Calculates_a_complete_paycheck()
    {
        var ctx = new PayrollContext(2026, 26, StateTaxMethod.Oregon, 0, MatchPercent: 50,
            [new("Oregon statewide transit tax", "OR STT", 0.1m, null), new("Paid Leave Oregon", "OR PFMLI", 0.6m, 184_500)]);
        var p = PayrollCalculator.Calculate(Profile(stateAllowances: 1, deferral: DeferralType.Percent, deferralValue: 5), "Pat", 2_000, matchCapPercent: 6, YearToDate.Zero, ctx);

        Assert.Equal(100m, p.Retirement);              // 5%
        Assert.Equal(50m, p.EmployerMatch);            // 50% of 100, under the 6% (120) cap
        Assert.Equal(1_900m, p.FederalTaxableWages);   // 401(k) is pre-tax for income tax...
        Assert.Equal(144.15m, p.FederalWithholding);   // 49,400 − 8,600 = 40,800 → 1,240 + 12% × 20,900 = 3,748 ÷ 26
        Assert.Equal(2_000m, p.SocialSecurityWages);   // ...but not for FICA
        Assert.Equal(124.00m, p.SocialSecurityTax);
        Assert.Equal(29.00m, p.MedicareTax);
        Assert.Equal(131.56m, p.StateWithholding);     // BASE 49,400 − 3,747.90 − 2,910 → 941 + 0.0875 × 31,342.10 − 263, ÷ 26
        Assert.Equal(14.00m, p.OtherTaxes);            // 2.00 + 12.00
        Assert.Equal("OR STT=2.00;OR PFMLI=12.00", p.OtherTaxDetail);
        Assert.Equal(1_457.29m, p.NetPay);
        Assert.Equal((124.00m, 29.00m), (p.EmployerSocialSecurity, p.EmployerMedicare));
        Assert.Empty(p.Notices);
    }

    [Fact]
    public void Social_security_stops_at_the_wage_base_and_additional_medicare_starts_over_200000()
    {
        var ytd = new YearToDate(Gross: 199_000, SocialSecurityWages: 184_000, MedicareWages: 199_000, 0, 0);
        var p = PayrollCalculator.Calculate(Profile(), "Pat", 3_000, 0, ytd, Biweekly);
        Assert.Equal((500m, 31.00m), (p.SocialSecurityWages, p.SocialSecurityTax));
        Assert.Equal(61.50m, p.MedicareTax);           // 1.45% × 3,000 + 0.9% × 2,000 over 200,000
        Assert.Equal((31.00m, 43.50m), (p.EmployerSocialSecurity, p.EmployerMedicare)); // employer pays no additional Medicare
    }

    [Fact]
    public void Deferrals_stop_at_the_annual_limit_with_a_warning_and_catch_up_raises_it()
    {
        var tenPercent = Profile(deferral: DeferralType.Percent, deferralValue: 10);
        var capped = PayrollCalculator.Calculate(tenPercent, "Pat", 3_000, 0, new YearToDate(80_000, 80_000, 80_000, Retirement: 24_400, 0), Biweekly);
        Assert.Equal(100m, capped.Retirement);
        Assert.Contains(capped.Notices, n => n.Level == NoticeLevel.Warning && n.Message.Contains("limit of $24,500.00"));

        var age55 = tenPercent with { BirthDate = new DateOnly(1971, 5, 1) };
        var withCatchUp = PayrollCalculator.Calculate(age55, "Pat", 3_000, 0, new YearToDate(80_000, 80_000, 80_000, Retirement: 24_400, 0), Biweekly);
        Assert.Equal(300m, withCatchUp.Retirement); // limit 32,500
        Assert.Empty(withCatchUp.Notices);

        Assert.Equal(35_750m, TaxTables.Y2026.DeferralLimitFor(new DateOnly(1964, 1, 1), 2026, out var superCatchUp)); // age 62
        Assert.Equal(11_250m, superCatchUp);
    }

    [Fact]
    public void Match_is_capped_by_group_and_by_the_total_contribution_limit()
    {
        var ctx = Biweekly with { MatchPercent = 100 };
        var sixPercent = Profile(deferral: DeferralType.Percent, deferralValue: 6);
        Assert.Equal(80m, PayrollCalculator.Calculate(sixPercent, "Pat", 2_000, matchCapPercent: 4, YearToDate.Zero, ctx).EmployerMatch); // 4% of pay

        var nearLimit = new YearToDate(200_000, 184_500, 200_000, Retirement: 24_000, EmployerMatch: 47_900);
        var p = PayrollCalculator.Calculate(sixPercent, "Pat", 5_000, matchCapPercent: 6, nearLimit, ctx);
        Assert.Equal(300m, p.Retirement);
        Assert.Equal(0m, p.EmployerMatch); // 72,000 − 24,300 − 47,900 < 0
        Assert.Contains(p.Notices, n => n.Message.Contains("total contributions"));
    }

    [Fact]
    public void Take_home_pay_never_goes_negative()
    {
        var fixedTooHigh = Profile(deferral: DeferralType.FixedAmount, deferralValue: 5_000);
        var p = PayrollCalculator.Calculate(fixedTooHigh, "Pat", 1_000, 0, YearToDate.Zero, Biweekly);
        Assert.True(p.NetPay >= 0);
        Assert.True(p.Retirement < 1_000);
        Assert.Contains(p.Notices, n => n.Message.Contains("more than this paycheck's gross pay"));
    }

    [Fact]
    public void Splits_employees_into_pay_groups()
    {
        var people = Enumerable.Range(1, 6).Select(i => (Guid.NewGuid(), $"E{i}", 10_000m * i)).ToList();
        var thirds = PayrollCalculator.AssignMatchGroups(people, 3);
        Assert.Equal([1, 1, 2, 2, 3, 3], people.Select(p => thirds[p.Item1]));
        var quartiles = PayrollCalculator.AssignMatchGroups(people, 4);
        Assert.Equal([1, 1, 2, 3, 3, 4], people.Select(p => quartiles[p.Item1]));
        Assert.All(PayrollCalculator.AssignMatchGroups(people, 1).Values, g => Assert.Equal(1, g));
    }

    [Fact]
    public void Warns_about_elections_that_are_too_high()
    {
        var w = PayrollCalculator.ProjectElection(Profile(deferral: DeferralType.Percent, deferralValue: 30), "Pat", 45m, 26, 100, 6, 2026);
        Assert.Contains(w, m => m.Contains("more than the 2026 limit of $24,500.00")); // 30% × 93,600 = 28,080
        var fixedAmount = PayrollCalculator.ProjectElection(Profile(deferral: DeferralType.FixedAmount, deferralValue: 2_000), "Pat", 20m, 26, 0, 0, 2026);
        Assert.Contains(fixedAmount, m => m.Contains("more than full-time pay"));
        Assert.Empty(PayrollCalculator.ProjectElection(Profile(deferral: DeferralType.Percent, deferralValue: 6), "Pat", 30m, 26, 100, 6, 2026));
    }

    [Fact]
    public void Flags_years_without_built_in_tables()
    {
        var p = PayrollCalculator.Calculate(Profile(), "Pat", 1_000, 0, YearToDate.Zero, Biweekly with { TaxYear = 2025 });
        Assert.Contains(p.Notices, n => n.Level == NoticeLevel.Info && n.Message.Contains("2026 tax tables"));
    }
}
