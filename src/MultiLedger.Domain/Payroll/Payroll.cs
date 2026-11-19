using MultiLedger.Domain.Common;
using MultiLedger.Domain.Sales;

namespace MultiLedger.Domain.Payroll;

/// <summary>An hourly employee. Pay rate drives payroll cost; bill rate is what an hour is worth to a client.</summary>
public class Employee : TenantEntity
{
    public const decimal MaxRate = 1_000m;

    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string Title { get; set; } = string.Empty;
    /// <summary>Gross pay per hour.</summary>
    public decimal HourlyRate { get; set; }
    /// <summary>Price per billable hour, used to value billable time.</summary>
    public decimal BillRate { get; set; }
    public DateOnly HireDate { get; set; }
    public bool IsActive { get; set; } = true;

    // ---- W-2 details ----
    /// <summary>Used for 401(k) catch-up eligibility (age 50+, and the higher limit at 60–63).</summary>
    public DateOnly? BirthDate { get; set; }
    /// <summary>Last four digits of the SSN only. Employee W-2 copies may show a truncated SSN; the full number is never stored.</summary>
    public string? SsnLast4 { get; set; }
    public string? Address { get; set; }

    // ---- Federal Form W-4 ----
    public W4Version W4Version { get; set; } = W4Version.Form2020OrLater;
    public FederalFilingStatus FederalFilingStatus { get; set; } = FederalFilingStatus.Single;
    /// <summary>Step 2 checkbox (multiple jobs or spouse works). 2020+ forms only.</summary>
    public bool MultipleJobs { get; set; }
    /// <summary>Step 3 annual credit for dependents. 2020+ forms only.</summary>
    public decimal DependentsCredit { get; set; }
    /// <summary>Step 4(a) annual other income. 2020+ forms only.</summary>
    public decimal OtherIncome { get; set; }
    /// <summary>Step 4(b) annual deductions. 2020+ forms only.</summary>
    public decimal Deductions { get; set; }
    /// <summary>Step 4(c) (or line 6 on older forms) extra federal withholding per pay period.</summary>
    public decimal ExtraWithholding { get; set; }
    /// <summary>Withholding allowances ("exemptions") on a 2019-or-earlier Form W-4.</summary>
    public int FederalAllowances { get; set; }

    // ---- State (Oregon Form OR-W-4) ----
    public StateFilingStatus StateFilingStatus { get; set; } = StateFilingStatus.Single;
    public int StateAllowances { get; set; }
    public decimal ExtraStateWithholding { get; set; }

    // ---- 401(k) ----
    public DeferralType RetirementDeferralType { get; set; } = DeferralType.None;
    /// <summary>Percent of gross pay (e.g. 6 = 6%) or a fixed dollar amount per pay period.</summary>
    public decimal RetirementDeferralValue { get; set; }

    public void SetTaxProfile(EmployeeTaxProfile p)
    {
        if (!Enum.IsDefined(p.W4Version) || !Enum.IsDefined(p.FederalFilingStatus) || !Enum.IsDefined(p.StateFilingStatus) || !Enum.IsDefined(p.RetirementDeferralType))
            throw new DomainException("Choose a valid W-4 version, filing status and 401(k) deferral type.");
        if (p.SsnLast4 is { Length: > 0 } ssn && (ssn.Length != 4 || !ssn.All(char.IsAsciiDigit)))
            throw new DomainException("Enter only the last four digits of the Social Security number.");
        if (p.W4Version == W4Version.Form2019OrEarlier && p.FederalFilingStatus == FederalFilingStatus.HeadOfHousehold)
            throw new DomainException("Head of household isn't available on a 2019-or-earlier Form W-4; use single or married.");
        if (p.FederalAllowances is < 0 or > 99 || p.StateAllowances is < 0 or > 99) throw new DomainException("Allowances must be between 0 and 99.");
        foreach (var (amount, label) in new[] { (p.DependentsCredit, "Dependents credit"), (p.OtherIncome, "Other income"), (p.Deductions, "Deductions"),
                     (p.ExtraWithholding, "Extra federal withholding"), (p.ExtraStateWithholding, "Extra state withholding"), (p.RetirementDeferralValue, "401(k) deferral") })
        {
            if (amount < 0 || amount > 1_000_000) throw new DomainException($"{label} must be between 0 and 1,000,000.");
            if (Money.HasMoreThanTwoDecimals(amount)) throw new DomainException($"{label} cannot have more than two decimal places.");
        }
        if (p.RetirementDeferralType == DeferralType.Percent && p.RetirementDeferralValue > 100)
            throw new DomainException("A 401(k) deferral percentage can't be more than 100%.");
        if (p.BirthDate is { } b && (b > HireDate.AddYears(-14) || b.Year < 1900)) throw new DomainException("Enter a valid birth date.");
        if (p.Address?.Length > 300) throw new DomainException("Address can be at most 300 characters.");

        BirthDate = p.BirthDate;
        SsnLast4 = string.IsNullOrWhiteSpace(p.SsnLast4) ? null : p.SsnLast4;
        Address = string.IsNullOrWhiteSpace(p.Address) ? null : p.Address.Trim();
        W4Version = p.W4Version;
        FederalFilingStatus = p.FederalFilingStatus;
        var modern = p.W4Version == W4Version.Form2020OrLater;
        MultipleJobs = modern && p.MultipleJobs;
        DependentsCredit = modern ? p.DependentsCredit : 0;
        OtherIncome = modern ? p.OtherIncome : 0;
        Deductions = modern ? p.Deductions : 0;
        FederalAllowances = modern ? 0 : p.FederalAllowances;
        ExtraWithholding = p.ExtraWithholding;
        StateFilingStatus = p.StateFilingStatus;
        StateAllowances = p.StateAllowances;
        ExtraStateWithholding = p.ExtraStateWithholding;
        RetirementDeferralType = p.RetirementDeferralType;
        RetirementDeferralValue = p.RetirementDeferralType == DeferralType.None ? 0 : p.RetirementDeferralValue;
    }

    public EmployeeTaxProfile TaxProfile => new(BirthDate, SsnLast4, Address, W4Version, FederalFilingStatus, MultipleJobs, DependentsCredit, OtherIncome,
        Deductions, ExtraWithholding, FederalAllowances, StateFilingStatus, StateAllowances, ExtraStateWithholding, RetirementDeferralType, RetirementDeferralValue);

    public void Set(string name, string? email, string title, decimal hourlyRate, decimal billRate, DateOnly hireDate, bool isActive)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200) throw new DomainException("Employee name is required (max 200 characters).");
        if (string.IsNullOrWhiteSpace(title) || title.Length > 100) throw new DomainException("Job title is required (max 100 characters).");
        ValidateRate(hourlyRate, "Hourly pay rate");
        ValidateRate(billRate, "Bill rate");
        Name = name.Trim();
        Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        Title = title.Trim();
        HourlyRate = hourlyRate;
        BillRate = billRate;
        HireDate = hireDate;
        IsActive = isActive;
    }

    private static void ValidateRate(decimal rate, string label)
    {
        if (rate <= 0 || rate > MaxRate) throw new DomainException($"{label} must be greater than 0 and at most {MaxRate:0}.");
        if (Money.HasMoreThanTwoDecimals(rate)) throw new DomainException($"{label} cannot have more than two decimal places.");
    }
}

/// <summary>
/// Hours one employee worked on one day. Billable time is charged to a job (an estimate) and costed as
/// direct labor; other time (shop, travel, estimating) is overhead. Once paid in a payroll run it can't change.
/// </summary>
public class Timecard : TenantEntity
{
    public const decimal MaxHoursPerDay = 24m;

    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public DateOnly Date { get; set; }
    public decimal Hours { get; set; }
    public bool Billable { get; set; }
    /// <summary>The job (estimate) the time was spent on. Required for billable time.</summary>
    public Guid? EstimateId { get; set; }
    public Estimate? Estimate { get; set; }
    public string? Description { get; set; }
    /// <summary>The employee's pay rate when the time was recorded, so later raises don't change past costs.</summary>
    public decimal HourlyRate { get; set; }
    public Guid? PayrollRunId { get; set; }

    public bool IsPaid => PayrollRunId.HasValue;
    public decimal Cost => Money.Round(Hours * HourlyRate);

    public void Set(DateOnly date, decimal hours, bool billable, Guid? estimateId, string? description)
    {
        EnsureUnpaid();
        if (hours <= 0 || hours > MaxHoursPerDay) throw new DomainException($"Hours must be greater than 0 and at most {MaxHoursPerDay:0}.");
        if (Money.HasMoreThanTwoDecimals(hours)) throw new DomainException("Hours cannot have more than two decimal places.");
        if (billable && estimateId is null) throw new DomainException("Billable time must be charged to a job.");
        if (description?.Length > 200) throw new DomainException("Description can be at most 200 characters.");
        Date = date;
        Hours = hours;
        Billable = billable;
        EstimateId = estimateId;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }

    public void EnsureUnpaid()
    {
        if (IsPaid) throw new DomainException("This time has already been paid in a payroll run and can't be changed.");
    }
}

/// <summary>
/// Gross wages for every unpaid timecard in a pay period, posted as one journal entry:
/// Dr Direct Labor (billable time) / Dr Wages Expense (other time) / Cr Cash.
/// </summary>
public class PayrollRun : TenantEntity
{
    public int Number { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public DateOnly PayDate { get; set; }
    public decimal TotalHours { get; set; }
    public decimal BillableHours { get; set; }
    public decimal DirectLabor { get; set; }
    public decimal IndirectWages { get; set; }
    public decimal GrossPay { get; set; }
    public Guid JournalEntryId { get; set; }

    public static void ValidatePeriod(DateOnly start, DateOnly end, DateOnly payDate)
    {
        if (end < start) throw new DomainException("The pay period must end on or after it starts.");
        if (end.DayNumber - start.DayNumber > 31) throw new DomainException("A pay period can be at most 31 days.");
        if (payDate < end) throw new DomainException("The pay date can't be before the end of the pay period.");
    }
}
