namespace MultiLedger.Domain.Payroll;

/// <summary>Tax on an amount: <see cref="Base"/> plus <see cref="Rate"/> times the amount over <see cref="Over"/>.</summary>
public sealed record TaxBracket(decimal Over, decimal Base, decimal Rate);

/// <summary>
/// Withholding tables and limits for one tax year. Sources (2026):
/// IRS Publication 15-T (2026), Worksheet 1A and the Annual Percentage Method Tables for Automated Payroll Systems;
/// SSA 2026 wage base; IRS 2026 retirement plan cost-of-living limits; Oregon DOR 150-206-436 (Rev. 12-31-25).
/// </summary>
public sealed class TaxTables
{
    public required int Year { get; init; }

    // ---- Federal income tax withholding (Pub 15-T) ----
    public required IReadOnlyList<TaxBracket> StandardSingle { get; init; }
    public required IReadOnlyList<TaxBracket> StandardMarried { get; init; }
    public required IReadOnlyList<TaxBracket> StandardHeadOfHousehold { get; init; }
    public required IReadOnlyList<TaxBracket> CheckboxSingle { get; init; }
    public required IReadOnlyList<TaxBracket> CheckboxMarried { get; init; }
    public required IReadOnlyList<TaxBracket> CheckboxHeadOfHousehold { get; init; }
    /// <summary>Worksheet 1A line 1g when the Step 2 box isn't checked.</summary>
    public required decimal Line1gMarried { get; init; }
    public required decimal Line1gOther { get; init; }
    /// <summary>Value of one allowance on a 2019-or-earlier Form W-4 (computational bridge, line 1k).</summary>
    public required decimal AllowanceValue { get; init; }

    // ---- FICA ----
    public required decimal SocialSecurityWageBase { get; init; }
    public decimal SocialSecurityRate { get; init; } = 0.062m;
    public decimal MedicareRate { get; init; } = 0.0145m;
    public decimal AdditionalMedicareRate { get; init; } = 0.009m;
    /// <summary>Employers withhold additional Medicare on wages over $200,000 regardless of filing status.</summary>
    public decimal AdditionalMedicareThreshold { get; init; } = 200_000m;

    // ---- 401(k) ----
    /// <summary>§402(g) elective deferral limit.</summary>
    public required decimal DeferralLimit { get; init; }
    public required decimal CatchUpAge50 { get; init; }
    /// <summary>SECURE 2.0 higher catch-up for ages 60–63.</summary>
    public required decimal CatchUpAge60To63 { get; init; }
    /// <summary>§415(c) limit on employee plus employer contributions (catch-up excluded).</summary>
    public required decimal AnnualAdditionsLimit { get; init; }
    /// <summary>§401(a)(17) limit on compensation counted for the match.</summary>
    public required decimal CompensationLimit { get; init; }
    /// <summary>Prior-year FICA wages above which catch-up contributions must be Roth.</summary>
    public required decimal RothCatchUpWageThreshold { get; init; }

    // ---- Oregon (150-206-436) ----
    public required decimal OregonStandardDeductionSingle { get; init; }
    public required decimal OregonStandardDeductionMarried { get; init; }
    public required decimal OregonAllowanceCredit { get; init; }
    public required decimal OregonFederalSubtractionCap { get; init; }

    /// <summary>True when these are the actual tables for the requested year rather than the nearest available.</summary>
    public bool IsExact { get; init; } = true;

    public static readonly TaxTables Y2026 = new()
    {
        Year = 2026,
        StandardMarried =
        [
            new(0, 0, 0), new(19_300, 0, 0.10m), new(44_100, 2_480, 0.12m), new(120_100, 11_600, 0.22m), new(230_700, 35_932, 0.24m),
            new(422_850, 82_048, 0.32m), new(531_750, 116_896, 0.35m), new(788_000, 206_583.50m, 0.37m),
        ],
        StandardSingle =
        [
            new(0, 0, 0), new(7_500, 0, 0.10m), new(19_900, 1_240, 0.12m), new(57_900, 5_800, 0.22m), new(113_200, 17_966, 0.24m),
            new(209_275, 41_024, 0.32m), new(263_725, 58_448, 0.35m), new(648_100, 192_979.25m, 0.37m),
        ],
        StandardHeadOfHousehold =
        [
            new(0, 0, 0), new(15_550, 0, 0.10m), new(33_250, 1_770, 0.12m), new(83_000, 7_740, 0.22m), new(121_250, 16_155, 0.24m),
            new(217_300, 39_207, 0.32m), new(271_750, 56_631, 0.35m), new(656_150, 191_171, 0.37m),
        ],
        CheckboxMarried =
        [
            new(0, 0, 0), new(16_100, 0, 0.10m), new(28_500, 1_240, 0.12m), new(66_500, 5_800, 0.22m), new(121_800, 17_966, 0.24m),
            new(217_875, 41_024, 0.32m), new(272_325, 58_448, 0.35m), new(400_450, 103_291.75m, 0.37m),
        ],
        CheckboxSingle =
        [
            new(0, 0, 0), new(8_050, 0, 0.10m), new(14_250, 620, 0.12m), new(33_250, 2_900, 0.22m), new(60_900, 8_983, 0.24m),
            new(108_938, 20_512, 0.32m), new(136_163, 29_224, 0.35m), new(328_350, 96_489.63m, 0.37m),
        ],
        CheckboxHeadOfHousehold =
        [
            new(0, 0, 0), new(12_075, 0, 0.10m), new(20_925, 885, 0.12m), new(45_800, 3_870, 0.22m), new(64_925, 8_077.50m, 0.24m),
            new(112_950, 19_603.50m, 0.32m), new(140_175, 28_315.50m, 0.35m), new(332_375, 95_585.50m, 0.37m),
        ],
        Line1gMarried = 12_900,
        Line1gOther = 8_600,
        AllowanceValue = 4_300,
        SocialSecurityWageBase = 184_500,
        DeferralLimit = 24_500,
        CatchUpAge50 = 8_000,
        CatchUpAge60To63 = 11_250,
        AnnualAdditionsLimit = 72_000,
        CompensationLimit = 360_000,
        RothCatchUpWageThreshold = 150_000,
        OregonStandardDeductionSingle = 2_910,
        OregonStandardDeductionMarried = 5_820,
        OregonAllowanceCredit = 263,
        OregonFederalSubtractionCap = 8_750,
    };

    /// <summary>The tables for <paramref name="year"/>, or the nearest built-in year (flagged with <see cref="IsExact"/> = false).</summary>
    public static TaxTables For(int year) => year == Y2026.Year ? Y2026 : new TaxTables
    {
        Year = Y2026.Year, IsExact = false,
        StandardSingle = Y2026.StandardSingle, StandardMarried = Y2026.StandardMarried, StandardHeadOfHousehold = Y2026.StandardHeadOfHousehold,
        CheckboxSingle = Y2026.CheckboxSingle, CheckboxMarried = Y2026.CheckboxMarried, CheckboxHeadOfHousehold = Y2026.CheckboxHeadOfHousehold,
        Line1gMarried = Y2026.Line1gMarried, Line1gOther = Y2026.Line1gOther, AllowanceValue = Y2026.AllowanceValue,
        SocialSecurityWageBase = Y2026.SocialSecurityWageBase, DeferralLimit = Y2026.DeferralLimit, CatchUpAge50 = Y2026.CatchUpAge50,
        CatchUpAge60To63 = Y2026.CatchUpAge60To63, AnnualAdditionsLimit = Y2026.AnnualAdditionsLimit, CompensationLimit = Y2026.CompensationLimit,
        RothCatchUpWageThreshold = Y2026.RothCatchUpWageThreshold, OregonStandardDeductionSingle = Y2026.OregonStandardDeductionSingle,
        OregonStandardDeductionMarried = Y2026.OregonStandardDeductionMarried, OregonAllowanceCredit = Y2026.OregonAllowanceCredit,
        OregonFederalSubtractionCap = Y2026.OregonFederalSubtractionCap,
    };

    public static decimal Apply(IReadOnlyList<TaxBracket> table, decimal amount)
    {
        var bracket = table.Last(b => amount >= b.Over);
        return bracket.Base + (amount - bracket.Over) * bracket.Rate;
    }

    /// <summary>401(k) elective deferral limit for someone born on <paramref name="birthDate"/>, including any catch-up.</summary>
    public decimal DeferralLimitFor(DateOnly? birthDate, int taxYear, out decimal catchUp)
    {
        var age = birthDate is { } b ? taxYear - b.Year : 0; // age attained by December 31
        catchUp = age is >= 60 and <= 63 ? CatchUpAge60To63 : age >= 50 ? CatchUpAge50 : 0;
        return DeferralLimit + catchUp;
    }

    /// <summary>
    /// Annual Oregon withholding (150-206-436). <paramref name="wages"/> are annual taxable wages (after pre-tax 401(k));
    /// <paramref name="federalWithheld"/> is annual federal income tax withheld.
    /// </summary>
    public decimal OregonAnnual(decimal wages, decimal federalWithheld, StateFilingStatus status, int allowances)
    {
        var marriedTable = status == StateFilingStatus.Married || allowances >= 3;
        var standard = marriedTable ? OregonStandardDeductionMarried : OregonStandardDeductionSingle;
        // Phase-out of the federal subtraction: married amounts only for employees who check "Married".
        decimal cap;
        if (wages < 50_000) cap = OregonFederalSubtractionCap;
        else if (status == StateFilingStatus.Married)
            cap = wages switch { < 250_000 => 8_750, < 260_000 => 7_000, < 270_000 => 5_250, < 280_000 => 3_500, < 290_000 => 1_750, _ => 0 };
        else
            cap = wages switch { < 125_000 => 8_750, < 130_000 => 7_000, < 135_000 => 5_250, < 140_000 => 3_500, < 145_000 => 1_750, _ => 0 };
        if (wages >= 50_000) cap = Math.Min(cap, OregonFederalSubtractionCap);

        var effectiveAllowances = status == StateFilingStatus.Married ? (wages > 200_000 ? 0 : allowances) : (wages > 100_000 ? 0 : allowances);
        var b = Math.Max(0, wages - Math.Min(federalWithheld, cap) - standard);
        decimal tax;
        if (wages < 50_000)
            tax = marriedTable
                ? b <= 9_100 ? 263 + b * 0.0475m : b <= 22_800 ? 695 + (b - 9_100) * 0.0675m : 1_620 + (b - 22_800) * 0.0875m
                : b <= 4_550 ? 263 + b * 0.0475m : b <= 11_400 ? 479 + (b - 4_550) * 0.0675m : 941 + (b - 11_400) * 0.0875m;
        else
            tax = marriedTable
                ? b <= 250_000 ? 1_357 + (b - 22_800) * 0.0875m : 21_237 + (b - 250_000) * 0.099m
                : b <= 125_000 ? 678 + (b - 11_400) * 0.0875m : 10_618 + (b - 125_000) * 0.099m;
        return Math.Max(0, tax - OregonAllowanceCredit * effectiveAllowances);
    }
}
