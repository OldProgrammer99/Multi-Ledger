using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Ledger;

public enum AccountType
{
    Asset = 1,
    Liability = 2,
    Equity = 3,
    Revenue = 4,
    Expense = 5
}

/// <summary>Identifies accounts the system posts to automatically.</summary>
public enum SystemAccountTag
{
    None = 0,
    Cash = 1,
    AccountsReceivable = 2,
    SalesRevenue = 3,
    SalesTaxPayable = 4,
    /// <summary>Default credit account for incoming payments not (yet) linked to an invoice.</summary>
    CustomerDeposits = 5,
    /// <summary>Payroll cost of billable (job) time: part of cost of goods sold.</summary>
    DirectLabor = 6,
    /// <summary>Payroll cost of non-billable time (shop, travel, estimating).</summary>
    WagesExpense = 7,
    /// <summary>Employer Social Security and Medicare.</summary>
    PayrollTaxExpense = 8,
    /// <summary>Employer 401(k) matching contributions.</summary>
    RetirementMatchExpense = 9,
    /// <summary>Federal income tax withheld plus employee and employer Social Security and Medicare (Form 941 deposits).</summary>
    FederalPayrollTaxesPayable = 10,
    StatePayrollTaxesPayable = 11,
    OtherPayrollTaxesPayable = 12,
    /// <summary>Employee 401(k) deferrals and employer match owed to the plan.</summary>
    RetirementPayable = 13
}

public class Account : TenantEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public AccountType Type { get; set; }
    public SystemAccountTag SystemTag { get; set; } = SystemAccountTag.None;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Assets and expenses increase with debits; all other types increase with credits.</summary>
    public static bool IsDebitNormal(AccountType type) => type is AccountType.Asset or AccountType.Expense;

    /// <summary>Signed balance in the account's normal direction.</summary>
    public static decimal NormalBalance(AccountType type, decimal debits, decimal credits) =>
        IsDebitNormal(type) ? debits - credits : credits - debits;
}

public static class DefaultChartOfAccounts
{
    public static IReadOnlyList<Account> Create() =>
    [
        new() { Code = "1000", Name = "Cash", Type = AccountType.Asset, SystemTag = SystemAccountTag.Cash },
        new() { Code = "1100", Name = "Accounts Receivable", Type = AccountType.Asset, SystemTag = SystemAccountTag.AccountsReceivable },
        new() { Code = "1500", Name = "Equipment", Type = AccountType.Asset },
        new() { Code = "2000", Name = "Accounts Payable", Type = AccountType.Liability },
        new() { Code = "2200", Name = "Sales Tax Payable", Type = AccountType.Liability, SystemTag = SystemAccountTag.SalesTaxPayable },
        new() { Code = "2300", Name = "Customer Deposits", Type = AccountType.Liability, SystemTag = SystemAccountTag.CustomerDeposits },
        new() { Code = "2310", Name = "Federal Payroll Taxes Payable", Type = AccountType.Liability, SystemTag = SystemAccountTag.FederalPayrollTaxesPayable },
        new() { Code = "2320", Name = "State Withholding Payable", Type = AccountType.Liability, SystemTag = SystemAccountTag.StatePayrollTaxesPayable },
        new() { Code = "2330", Name = "Other Payroll Taxes Payable", Type = AccountType.Liability, SystemTag = SystemAccountTag.OtherPayrollTaxesPayable },
        new() { Code = "2340", Name = "401(k) Contributions Payable", Type = AccountType.Liability, SystemTag = SystemAccountTag.RetirementPayable },
        new() { Code = "3000", Name = "Owner's Equity", Type = AccountType.Equity },
        new() { Code = "3900", Name = "Retained Earnings", Type = AccountType.Equity },
        new() { Code = "4000", Name = "Sales Revenue", Type = AccountType.Revenue, SystemTag = SystemAccountTag.SalesRevenue },
        new() { Code = "5000", Name = "Cost of Goods Sold", Type = AccountType.Expense },
        new() { Code = "5100", Name = "Direct Labor", Type = AccountType.Expense, SystemTag = SystemAccountTag.DirectLabor },
        new() { Code = "6000", Name = "Operating Expenses", Type = AccountType.Expense },
        new() { Code = "6100", Name = "Wages Expense", Type = AccountType.Expense, SystemTag = SystemAccountTag.WagesExpense },
        new() { Code = "6150", Name = "Payroll Tax Expense", Type = AccountType.Expense, SystemTag = SystemAccountTag.PayrollTaxExpense },
        new() { Code = "6160", Name = "401(k) Match Expense", Type = AccountType.Expense, SystemTag = SystemAccountTag.RetirementMatchExpense },
    ];
}
