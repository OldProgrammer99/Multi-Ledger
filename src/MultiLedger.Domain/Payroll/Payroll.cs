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
