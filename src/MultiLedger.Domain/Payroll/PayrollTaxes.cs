using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Payroll;

public enum W4Version
{
    /// <summary>Redesigned form: filing status, Step 2 checkbox, dependents credit, other adjustments.</summary>
    Form2020OrLater = 1,
    /// <summary>Older form with withholding allowances ("exemptions"); computed with the IRS computational bridge.</summary>
    Form2019OrEarlier = 2
}

public enum FederalFilingStatus
{
    /// <summary>Single or married filing separately (or "married, but withhold at the higher single rate").</summary>
    Single = 1,
    MarriedFilingJointly = 2,
    HeadOfHousehold = 3
}

public enum StateFilingStatus
{
    Single = 1,
    Married = 2
}

public enum DeferralType
{
    None = 0,
    /// <summary>A percentage of gross pay each pay period.</summary>
    Percent = 1,
    /// <summary>A fixed dollar amount each pay period.</summary>
    FixedAmount = 2
}

public enum StateTaxMethod
{
    /// <summary>No state income tax (e.g. Washington, Texas).</summary>
    None = 0,
    /// <summary>Oregon's published withholding formula.</summary>
    Oregon = 1,
    /// <summary>A flat percentage of taxable wages, for other states.</summary>
    FlatRate = 2
}

public sealed record EmployeeTaxProfile(
    DateOnly? BirthDate, string? SsnLast4, string? Address,
    W4Version W4Version, FederalFilingStatus FederalFilingStatus, bool MultipleJobs,
    decimal DependentsCredit, decimal OtherIncome, decimal Deductions, decimal ExtraWithholding, int FederalAllowances,
    StateFilingStatus StateFilingStatus, int StateAllowances, decimal ExtraStateWithholding,
    DeferralType RetirementDeferralType, decimal RetirementDeferralValue);

/// <summary>
/// An employer-configured employee-paid tax withheld as a percentage of gross wages, optionally up to an
/// annual wage base (e.g. Oregon statewide transit tax 0.1%; Paid Leave Oregon employee share 0.6% up to $184,500).
/// </summary>
public class OtherPayrollTax : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    /// <summary>Short label for W-2 box 14, e.g. "OR STT".</summary>
    public string W2Label { get; set; } = string.Empty;
    /// <summary>Percent of gross wages, e.g. 0.1 = 0.1%.</summary>
    public decimal RatePercent { get; set; }
    /// <summary>Wages above this amount in a year aren't taxed. Null means no limit.</summary>
    public decimal? AnnualWageBase { get; set; }
    public bool IsActive { get; set; } = true;

    public void Set(string name, string w2Label, decimal ratePercent, decimal? annualWageBase, bool isActive)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100) throw new DomainException("Tax name is required (max 100 characters).");
        if (string.IsNullOrWhiteSpace(w2Label) || w2Label.Length > 12) throw new DomainException("W-2 label is required (max 12 characters).");
        if (ratePercent <= 0 || ratePercent > 20) throw new DomainException("Rate must be greater than 0% and at most 20%.");
        if (decimal.Round(ratePercent, 4) != ratePercent) throw new DomainException("Rate can have at most four decimal places.");
        if (annualWageBase is <= 0) throw new DomainException("The wage base must be positive, or empty for no limit.");
        Name = name.Trim();
        W2Label = w2Label.Trim();
        RatePercent = ratePercent;
        AnnualWageBase = annualWageBase;
        IsActive = isActive;
    }
}

/// <summary>One employee's pay in one payroll run: gross, deductions, withholding and employer costs.</summary>
public class PayrollRunLine : TenantEntity
{
    public Guid PayrollRunId { get; set; }
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public decimal Hours { get; set; }
    public decimal BillableHours { get; set; }
    public decimal DirectLabor { get; set; }
    public decimal IndirectWages { get; set; }
    public decimal GrossPay { get; set; }
    /// <summary>Employee pre-tax 401(k) deferral (W-2 box 12, code D).</summary>
    public decimal Retirement { get; set; }
    public decimal EmployerMatch { get; set; }
    public decimal FederalTaxableWages { get; set; }
    public decimal FederalWithholding { get; set; }
    public decimal SocialSecurityWages { get; set; }
    public decimal SocialSecurityTax { get; set; }
    public decimal MedicareWages { get; set; }
    /// <summary>Employee Medicare, including the 0.9% additional Medicare tax.</summary>
    public decimal MedicareTax { get; set; }
    public decimal StateTaxableWages { get; set; }
    public decimal StateWithholding { get; set; }
    public decimal OtherTaxes { get; set; }
    /// <summary>Per-tax breakdown as "LABEL=amount;LABEL=amount" (W-2 box 14).</summary>
    public string? OtherTaxDetail { get; set; }
    public decimal EmployerSocialSecurity { get; set; }
    public decimal EmployerMedicare { get; set; }
    public decimal NetPay { get; set; }

    public decimal EmployeeDeductions => Retirement + FederalWithholding + SocialSecurityTax + MedicareTax + StateWithholding + OtherTaxes;
    public decimal EmployerTaxes => EmployerSocialSecurity + EmployerMedicare;
}

/// <summary>A stored Form W-2 for one employee and tax year (a snapshot of the payroll records when generated).</summary>
public class W2Form : TenantEntity
{
    public int TaxYear { get; set; }
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string? EmployeeAddress { get; set; }
    public string? SsnLast4 { get; set; }
    public string EmployerName { get; set; } = string.Empty;
    public string? EmployerAddress { get; set; }
    public string? EmployerEin { get; set; }
    public string? StateCode { get; set; }
    public string? StateEmployerId { get; set; }
    public decimal Wages { get; set; }                 // box 1
    public decimal FederalWithholding { get; set; }    // box 2
    public decimal SocialSecurityWages { get; set; }   // box 3
    public decimal SocialSecurityTax { get; set; }     // box 4
    public decimal MedicareWages { get; set; }         // box 5
    public decimal MedicareTax { get; set; }           // box 6
    public decimal Retirement401k { get; set; }        // box 12 code D
    public bool RetirementPlan { get; set; }           // box 13
    public string? OtherTaxes { get; set; }            // box 14
    public decimal StateWages { get; set; }            // box 16
    public decimal StateWithholding { get; set; }      // box 17
    public DateTime GeneratedUtc { get; set; }
}
