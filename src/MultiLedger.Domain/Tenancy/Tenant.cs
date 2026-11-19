using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Tenancy;

/// <summary>Background color of the safety paper shown when writing checks.</summary>
public enum CheckPaperColor
{
    Blue = 1,
    Green = 2
}

/// <summary>A customer organization that subscribes to the accounting service.</summary>
public class Tenant : Entity
{
    public const int MaxUsers = 100;

    public string Name { get; set; } = string.Empty;

    /// <summary>Unique, URL-safe identifier users type at sign-in.</summary>
    public string Slug { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    /// <summary>Safety-paper color used for the on-screen check when paying by check. Set by an administrator.</summary>
    public CheckPaperColor CheckPaperColor { get; set; } = CheckPaperColor.Blue;

    // ---- Payroll (set by an administrator) ----
    /// <summary>26 = every two weeks; also 52, 24 or 12.</summary>
    public int PayPeriodsPerYear { get; set; } = 26;
    public Payroll.StateTaxMethod StateTaxMethod { get; set; } = Payroll.StateTaxMethod.Oregon;
    /// <summary>Percent of taxable wages when <see cref="StateTaxMethod"/> is FlatRate.</summary>
    public decimal StateFlatRate { get; set; }
    public string? EmployerEin { get; set; }
    public string? EmployerAddress { get; set; }
    public string? StateEmployerId { get; set; }
    /// <summary>Employer 401(k) match as a percent of each employee's deferral (e.g. 100 = dollar for dollar). 0 = no match.</summary>
    public decimal RetirementMatchPercent { get; set; }
    /// <summary>Number of pay-rate groups (1 = everyone, 4 = quartiles, 5 = quintiles, ...).</summary>
    public int RetirementMatchGroups { get; set; } = 1;
    /// <summary>Match cap per group as a percent of pay, comma-separated, lowest-paid group first (e.g. "6,5,4").</summary>
    public string RetirementMatchCaps { get; set; } = "0";
}
