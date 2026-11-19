using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Payroll;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Domain.Sales;
using MultiLedger.Domain.Tenancy;

namespace MultiLedger.Infrastructure.Contracts;

// ---------- Auth / tenancy ----------
public record RegisterTenantRequest(string OrganizationName, string Slug, string AdminEmail, string AdminName, string Password, string? RegistrationCode = null);
public record LoginRequest(string TenantSlug, string Email, string Password);
public record TenantDto(Guid Id, string Name, string Slug);
public record OrganizationSettingsDto(string Name, string Slug, CheckPaperColor CheckPaperColor);
public record UpdateOrganizationSettingsRequest(CheckPaperColor CheckPaperColor);
public record UserDto(Guid Id, string Email, string DisplayName, UserRole Role, bool IsActive, DateTime? LastLoginUtc);
public record AuthResponse(string Token, DateTime ExpiresUtc, UserDto User, TenantDto Tenant);
public record CreateUserRequest(string Email, string DisplayName, string Password, UserRole Role);
public record UpdateUserRequest(string DisplayName, UserRole Role, bool IsActive);
public record ResetPasswordRequest(string NewPassword);

// ---------- Chart of accounts ----------
public record AccountDto(Guid Id, string Code, string Name, AccountType Type, SystemAccountTag SystemTag, string? Description, bool IsActive);
public record UpsertAccountRequest(string Code, string Name, AccountType Type, string? Description, bool IsActive = true);

// ---------- Clients ----------
public record ClientDto(Guid Id, string Name, string? Email, string? Phone, string? BillingAddress, bool IsActive);
public record UpsertClientRequest(string Name, string? Email, string? Phone, string? BillingAddress, bool IsActive = true);

// ---------- Line items ----------
public record LineItemInput(string Description, decimal Quantity, decimal UnitPrice);
public record LineItemDto(string Description, decimal Quantity, decimal UnitPrice, decimal LineTotal);

// ---------- Estimates ----------
public record UpsertEstimateRequest(Guid ClientId, DateOnly IssueDate, DateOnly? ExpiryDate, string? Notes, decimal TaxRate, IReadOnlyList<LineItemInput> Lines);
public record EstimateDto(
    Guid Id, int Number, Guid ClientId, string ClientName, DateOnly IssueDate, DateOnly? ExpiryDate,
    EstimateStatus Status, string? Notes, decimal TaxRate, IReadOnlyList<LineItemDto> Lines,
    decimal Subtotal, decimal TaxAmount, decimal Total, Guid? ConvertedInvoiceId);

// ---------- Invoices ----------
/// <param name="EstimateId">Optional link to an estimate for the same client.</param>
public record UpsertInvoiceRequest(Guid ClientId, DateOnly IssueDate, DateOnly DueDate, string? Notes, decimal TaxRate, IReadOnlyList<LineItemInput> Lines, Guid? EstimateId = null);
public record InvoiceDto(
    Guid Id, int Number, Guid ClientId, string ClientName, Guid? EstimateId, int? EstimateNumber, DateOnly IssueDate, DateOnly DueDate,
    InvoiceStatus Status, string? Notes, decimal TaxRate, IReadOnlyList<LineItemDto> Lines,
    decimal Subtotal, decimal TaxAmount, decimal Total, decimal AmountPaid, decimal BalanceDue, Guid? JournalEntryId);

// ---------- Vendors & purchase orders ----------
public record VendorDto(Guid Id, string Name, string? Email, string? Phone, string? Address, bool IsActive);
public record UpsertVendorRequest(string Name, string? Email, string? Phone, string? Address, bool IsActive = true);

/// <param name="EstimateId">Optional link to the estimate this order supports.</param>
/// <param name="ExpenseAccountId">Account debited when the order is paid (expense or non-cash asset).</param>
public record UpsertPurchaseOrderRequest(
    Guid VendorId, Guid? EstimateId, Guid ExpenseAccountId, DateOnly OrderDate, DateOnly? ExpectedDate,
    string? Notes, decimal TaxRate, IReadOnlyList<LineItemInput> Lines);
public record PurchaseOrderDto(
    Guid Id, int Number, Guid VendorId, string VendorName, Guid? EstimateId, int? EstimateNumber,
    Guid ExpenseAccountId, string ExpenseAccountCode, string ExpenseAccountName,
    DateOnly OrderDate, DateOnly? ExpectedDate, PurchaseOrderStatus Status, string? Notes, decimal TaxRate,
    IReadOnlyList<LineItemDto> Lines, decimal Subtotal, decimal TaxAmount, decimal Total, decimal AmountPaid, decimal BalanceDue);

// ---------- Payments ----------
/// <summary>
/// Records an incoming (receipt) or outgoing (disbursement) payment. All links are optional:
/// incoming payments may reference an invoice and/or client; outgoing payments a purchase order and/or vendor.
/// </summary>
/// <param name="CardToken">Tokenized card from the payment provider's client SDK (incoming card payments only). Raw card numbers are never accepted.</param>
/// <param name="AccountId">Offset account for payments not linked to a document (incoming default: Customer Deposits; outgoing: required unless linked to a PO).</param>
public record RecordPaymentRequest(
    Guid? InvoiceId, DateOnly Date, decimal Amount, PaymentMethod Method, string? Reference, string? CardToken,
    PaymentDirection Direction = PaymentDirection.Incoming,
    Guid? PurchaseOrderId = null, Guid? ClientId = null, Guid? VendorId = null, Guid? AccountId = null, string? Memo = null);

/// <summary>Links an existing unlinked payment to an invoice (incoming) or purchase order (outgoing).</summary>
public record LinkPaymentRequest(Guid? InvoiceId, Guid? PurchaseOrderId);

public record PaymentDto(
    Guid Id, int Number, PaymentDirection Direction, DateOnly Date, decimal Amount, PaymentMethod Method, PaymentStatus Status,
    string? Reference, string? Memo,
    Guid? InvoiceId, int? InvoiceNumber, Guid? PurchaseOrderId, int? PurchaseOrderNumber,
    Guid? ClientId, Guid? VendorId, string PartyName,
    Guid? OffsetAccountId, string? OffsetAccountCode, string? OffsetAccountName,
    string? GatewayTransactionId, string? FailureReason, Guid? JournalEntryId);

// ---------- General journal ----------
public record JournalLineInput(Guid AccountId, decimal Debit, decimal Credit, string? Description);
public record UpsertJournalEntryRequest(DateOnly Date, string Memo, IReadOnlyList<JournalLineInput> Lines);
public record ReverseJournalEntryRequest(DateOnly? Date, string? Memo);
public record JournalLineDto(Guid Id, Guid AccountId, string AccountCode, string AccountName, decimal Debit, decimal Credit, string? Description);
public record JournalEntryDto(
    Guid Id, int Number, DateOnly Date, string Memo, JournalStatus Status, JournalSource Source, Guid? SourceId,
    Guid? ReversalOfId, Guid? ReversedById, DateTime? PostedUtc, IReadOnlyList<JournalLineDto> Lines, decimal TotalDebits, decimal TotalCredits);

// ---------- General ledger / reports ----------
public record LedgerLineDto(DateOnly Date, Guid JournalEntryId, int JournalNumber, string Memo, string? Description, decimal Debit, decimal Credit, decimal RunningBalance);
public record AccountLedgerDto(
    Guid AccountId, string Code, string Name, AccountType Type, DateOnly? From, DateOnly? To,
    decimal OpeningBalance, IReadOnlyList<LedgerLineDto> Lines, decimal TotalDebits, decimal TotalCredits, decimal ClosingBalance);
public record TrialBalanceRowDto(Guid AccountId, string Code, string Name, AccountType Type, decimal Debit, decimal Credit);
public record TrialBalanceDto(DateOnly AsOf, IReadOnlyList<TrialBalanceRowDto> Rows, decimal TotalDebit, decimal TotalCredit, bool IsBalanced);
public record DashboardDto(decimal CashBalance, decimal AccountsReceivable, decimal RevenueYearToDate, int OpenInvoices, int OverdueInvoices, int OpenEstimates, int ActiveClients, int OpenPurchaseOrders, decimal PurchaseOrderCommitments);

// ---------- Exports ----------
public record ExportFile(string FileName, string ContentType, byte[] Content);

// ---------- Payroll ----------
/// <param name="MatchGroup">The employee's 401(k) match group (1 = lowest paid) and that group's cap as a percent of pay.</param>
/// <param name="Warnings">Problems with the 401(k) election projected over a year, e.g. exceeding the IRS limit.</param>
public record EmployeeDto(
    Guid Id, string Name, string? Email, string Title, decimal HourlyRate, decimal BillRate, DateOnly HireDate, bool IsActive,
    EmployeeTaxProfile Tax, int MatchGroup, decimal MatchCapPercent, IReadOnlyList<string> Warnings);
/// <param name="Tax">W-4, state and 401(k) settings. Omit to keep the current settings (new employees: single, no deferral).</param>
public record UpsertEmployeeRequest(string Name, string? Email, string Title, decimal HourlyRate, decimal BillRate, DateOnly HireDate, bool IsActive = true,
    EmployeeTaxProfile? Tax = null);

public record TimecardDto(
    Guid Id, Guid EmployeeId, string EmployeeName, DateOnly Date, decimal Hours, bool Billable,
    Guid? EstimateId, int? EstimateNumber, string? ClientName, string? Description,
    decimal HourlyRate, decimal Cost, Guid? PayrollRunId);
/// <param name="EstimateId">The job (an accepted or converted estimate). Required for billable time.</param>
public record UpsertTimecardRequest(Guid EmployeeId, DateOnly Date, decimal Hours, bool Billable, Guid? EstimateId, string? Description);

public record PayrollPeriodRequest(DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly PayDate);
/// <param name="EmployerTaxes">Employer Social Security and Medicare (a cost to the employer, not deducted from pay).</param>
public record PayrollLineDto(
    Guid EmployeeId, string EmployeeName, decimal Hours, decimal BillableHours, decimal DirectLabor, decimal IndirectWages, decimal GrossPay,
    decimal Retirement, decimal EmployerMatch, decimal FederalWithholding, decimal SocialSecurityTax, decimal MedicareTax,
    decimal StateWithholding, decimal OtherTaxes, decimal NetPay, decimal EmployerTaxes);
/// <param name="Warnings">Limits reached or amounts adjusted (401(k) caps, match reductions, missing tax tables, ...).</param>
public record PayrollPreviewDto(
    DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly PayDate, IReadOnlyList<PayrollLineDto> Lines,
    decimal TotalHours, decimal BillableHours, decimal DirectLabor, decimal IndirectWages, decimal GrossPay,
    decimal Retirement, decimal EmployerMatch, decimal EmployeeTaxes, decimal EmployerTaxes, decimal NetPay, IReadOnlyList<string> Warnings);
/// <param name="WithholdingApplied">False for runs made before withholding existed (gross pay only).</param>
public record PayrollRunDto(
    Guid Id, int Number, DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly PayDate,
    decimal TotalHours, decimal BillableHours, decimal DirectLabor, decimal IndirectWages, decimal GrossPay,
    decimal Retirement, decimal EmployerMatch, decimal EmployeeTaxes, decimal EmployerTaxes, decimal NetPay,
    Guid JournalEntryId, bool WithholdingApplied, IReadOnlyList<PayrollLineDto> Lines, IReadOnlyList<string> Warnings);

public record OtherTaxDto(Guid Id, string Name, string W2Label, decimal RatePercent, decimal? AnnualWageBase, bool IsActive);
public record UpsertOtherTaxRequest(string Name, string W2Label, decimal RatePercent, decimal? AnnualWageBase, bool IsActive = true);
public record MatchGroupMemberDto(Guid EmployeeId, string Name, decimal AnnualPay, int Group, decimal CapPercent);
/// <param name="MatchPercent">Employer match as a percent of each employee's deferral (100 = dollar for dollar).</param>
/// <param name="MatchCaps">Cap on the match as a percent of pay, one per group, lowest-paid group first.</param>
public record PayrollSettingsDto(
    int PayPeriodsPerYear, StateTaxMethod StateTaxMethod, decimal StateFlatRate,
    string? EmployerEin, string? EmployerAddress, string? StateEmployerId,
    decimal MatchPercent, int MatchGroups, IReadOnlyList<decimal> MatchCaps,
    IReadOnlyList<MatchGroupMemberDto> Members, IReadOnlyList<OtherTaxDto> OtherTaxes, IReadOnlyList<string> Warnings);
public record UpdatePayrollSettingsRequest(
    int PayPeriodsPerYear, StateTaxMethod StateTaxMethod, decimal StateFlatRate,
    string? EmployerEin, string? EmployerAddress, string? StateEmployerId,
    decimal MatchPercent, int MatchGroups, IReadOnlyList<decimal> MatchCaps);

public record W2Dto(
    Guid Id, int TaxYear, Guid EmployeeId, string EmployeeName, string? SsnLast4,
    decimal Wages, decimal FederalWithholding, decimal SocialSecurityWages, decimal SocialSecurityTax,
    decimal MedicareWages, decimal MedicareTax, decimal Retirement401k, bool RetirementPlan, string? OtherTaxes,
    string? StateCode, decimal StateWages, decimal StateWithholding, DateTime GeneratedUtc);
public record W2BatchDto(int TaxYear, IReadOnlyList<W2Dto> Forms, IReadOnlyList<string> Warnings);

/// <summary>One line of a pay stub: this paycheck and the calendar year to date (through this paycheck).</summary>
/// <param name="Rate">Hourly rate, when every hour in the period was paid at the same rate.</param>
public record PayStubLineDto(string Label, decimal? Hours, decimal? Rate, decimal Current, decimal YearToDate);
/// <summary>An employee's pay stub for one payroll run, built from the stored payroll records.</summary>
/// <param name="TaxSettings">The employee's current W-4, state and 401(k) settings, in words.</param>
/// <param name="WithholdingApplied">False for runs made before withholding existed (gross pay, nothing withheld).</param>
public record PayStubDto(
    Guid PayrollRunId, int RunNumber, Guid EmployeeId, string EmployeeName, string Title, string? EmployeeAddress, string? SsnLast4,
    string EmployerName, string? EmployerAddress, string? EmployerEin,
    DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly PayDate, bool WithholdingApplied, IReadOnlyList<string> TaxSettings,
    IReadOnlyList<PayStubLineDto> Earnings, IReadOnlyList<PayStubLineDto> Deductions, IReadOnlyList<PayStubLineDto> EmployerContributions,
    PayStubLineDto Gross, PayStubLineDto FederalTaxableWages, PayStubLineDto TotalDeductions, PayStubLineDto NetPay);

/// <param name="Utilization">Billable hours ÷ total hours (0–1).</param>
/// <param name="BillableValue">Billable hours × each employee's bill rate.</param>
public record HoursSummaryRowDto(
    Guid EmployeeId, string EmployeeName, string Title, decimal TotalHours, decimal BillableHours, decimal NonBillableHours,
    decimal Utilization, decimal LaborCost, decimal BillableValue);
public record HoursSummaryDto(DateOnly From, DateOnly To, IReadOnlyList<HoursSummaryRowDto> Rows,
    decimal TotalHours, decimal BillableHours, decimal Utilization, decimal LaborCost, decimal BillableValue);

/// <summary>Profitability of one job: the estimate price against purchase orders (materials) and billable labor.</summary>
public record JobCostDto(
    Guid EstimateId, int EstimateNumber, string ClientName, DateOnly IssueDate, string Status,
    decimal Price, decimal Materials, decimal LaborHours, decimal Labor, decimal Profit, decimal Margin, bool Invoiced);
