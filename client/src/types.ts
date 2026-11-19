// Mirrors the API contracts in MultiLedger.Infrastructure/Contracts/Dtos.cs

export type UserRole = 'Admin' | 'Accountant' | 'Viewer';
export type AccountType = 'Asset' | 'Liability' | 'Equity' | 'Revenue' | 'Expense';
export type EstimateStatus = 'Draft' | 'Sent' | 'Accepted' | 'Rejected' | 'Converted';
export type InvoiceStatus = 'Draft' | 'Issued' | 'PartiallyPaid' | 'Paid' | 'Void';
export type PaymentMethod = 'Cash' | 'Check' | 'BankTransfer' | 'Card';
export type PaymentStatus = 'Succeeded' | 'Failed';
export type JournalStatus = 'Draft' | 'Posted';

export interface TenantDto { id: string; name: string; slug: string }
export type CheckPaperColor = 'Blue' | 'Green';
export interface OrganizationSettingsDto { name: string; slug: string; checkPaperColor: CheckPaperColor }
export interface UserDto { id: string; email: string; displayName: string; role: UserRole; isActive: boolean; lastLoginUtc: string | null }
export interface AuthResponse { token: string; expiresUtc: string; user: UserDto; tenant: TenantDto }

export interface AccountDto { id: string; code: string; name: string; type: AccountType; systemTag: string; description: string | null; isActive: boolean }
export interface ClientDto { id: string; name: string; email: string | null; phone: string | null; billingAddress: string | null; isActive: boolean }

export interface LineItemInput { description: string; quantity: number; unitPrice: number }
export interface LineItemDto extends LineItemInput { lineTotal: number }

export interface EstimateDto {
  id: string; number: number; clientId: string; clientName: string; issueDate: string; expiryDate: string | null;
  status: EstimateStatus; notes: string | null; taxRate: number; lines: LineItemDto[];
  subtotal: number; taxAmount: number; total: number; convertedInvoiceId: string | null;
}

export interface InvoiceDto {
  id: string; number: number; clientId: string; clientName: string; estimateId: string | null; estimateNumber: number | null;
  issueDate: string; dueDate: string;
  status: InvoiceStatus; notes: string | null; taxRate: number; lines: LineItemDto[];
  subtotal: number; taxAmount: number; total: number; amountPaid: number; balanceDue: number; journalEntryId: string | null;
}

export interface VendorDto { id: string; name: string; email: string | null; phone: string | null; address: string | null; isActive: boolean }

export type PurchaseOrderStatus = 'Draft' | 'Issued' | 'PartiallyPaid' | 'Paid' | 'Cancelled';
export interface PurchaseOrderDto {
  id: string; number: number; vendorId: string; vendorName: string; estimateId: string | null; estimateNumber: number | null;
  expenseAccountId: string; expenseAccountCode: string; expenseAccountName: string;
  orderDate: string; expectedDate: string | null; status: PurchaseOrderStatus; notes: string | null; taxRate: number;
  lines: LineItemDto[]; subtotal: number; taxAmount: number; total: number; amountPaid: number; balanceDue: number;
}

export type PaymentDirection = 'Incoming' | 'Outgoing';
export interface PaymentDto {
  id: string; number: number; direction: PaymentDirection; date: string; amount: number; method: PaymentMethod; status: PaymentStatus;
  reference: string | null; memo: string | null;
  invoiceId: string | null; invoiceNumber: number | null; purchaseOrderId: string | null; purchaseOrderNumber: number | null;
  clientId: string | null; vendorId: string | null; partyName: string;
  offsetAccountId: string | null; offsetAccountCode: string | null; offsetAccountName: string | null;
  gatewayTransactionId: string | null; failureReason: string | null; journalEntryId: string | null;
}

export interface JournalLineInput { accountId: string; debit: number; credit: number; description: string | null }
export interface JournalLineDto extends JournalLineInput { id: string; accountCode: string; accountName: string }
export interface JournalEntryDto {
  id: string; number: number; date: string; memo: string; status: JournalStatus; source: string; sourceId: string | null;
  reversalOfId: string | null; reversedById: string | null; postedUtc: string | null; lines: JournalLineDto[];
  totalDebits: number; totalCredits: number;
}

export interface LedgerLineDto { date: string; journalEntryId: string; journalNumber: number; memo: string; description: string | null; debit: number; credit: number; runningBalance: number }
export interface AccountLedgerDto {
  accountId: string; code: string; name: string; type: AccountType; from: string | null; to: string | null;
  openingBalance: number; lines: LedgerLineDto[]; totalDebits: number; totalCredits: number; closingBalance: number;
}
export interface TrialBalanceRowDto { accountId: string; code: string; name: string; type: AccountType; debit: number; credit: number }
export interface TrialBalanceDto { asOf: string; rows: TrialBalanceRowDto[]; totalDebit: number; totalCredit: number; isBalanced: boolean }
export interface DashboardDto {
  cashBalance: number; accountsReceivable: number; revenueYearToDate: number;
  openInvoices: number; overdueInvoices: number; openEstimates: number; activeClients: number;
  openPurchaseOrders: number; purchaseOrderCommitments: number;
}

// ---------- Payroll ----------
export type W4Version = 'Form2020OrLater' | 'Form2019OrEarlier';
export type FederalFilingStatus = 'Single' | 'MarriedFilingJointly' | 'HeadOfHousehold';
export type StateFilingStatus = 'Single' | 'Married';
export type DeferralType = 'None' | 'Percent' | 'FixedAmount';
export type StateTaxMethod = 'None' | 'Oregon' | 'FlatRate';
export interface EmployeeTaxProfile {
  birthDate: string | null; ssnLast4: string | null; address: string | null;
  w4Version: W4Version; federalFilingStatus: FederalFilingStatus; multipleJobs: boolean;
  dependentsCredit: number; otherIncome: number; deductions: number; extraWithholding: number; federalAllowances: number;
  stateFilingStatus: StateFilingStatus; stateAllowances: number; extraStateWithholding: number;
  retirementDeferralType: DeferralType; retirementDeferralValue: number;
}
export interface EmployeeDto {
  id: string; name: string; email: string | null; title: string; hourlyRate: number; billRate: number; hireDate: string; isActive: boolean;
  tax: EmployeeTaxProfile; matchGroup: number; matchCapPercent: number; warnings: string[];
}
export interface TimecardDto {
  id: string; employeeId: string; employeeName: string; date: string; hours: number; billable: boolean;
  estimateId: string | null; estimateNumber: number | null; clientName: string | null; description: string | null;
  hourlyRate: number; cost: number; payrollRunId: string | null;
}
export interface PayrollLineDto {
  employeeId: string; employeeName: string; hours: number; billableHours: number; directLabor: number; indirectWages: number; grossPay: number;
  retirement: number; employerMatch: number; federalWithholding: number; socialSecurityTax: number; medicareTax: number;
  stateWithholding: number; otherTaxes: number; netPay: number; employerTaxes: number;
}
export interface PayrollPreviewDto {
  periodStart: string; periodEnd: string; payDate: string; lines: PayrollLineDto[];
  totalHours: number; billableHours: number; directLabor: number; indirectWages: number; grossPay: number;
  retirement: number; employerMatch: number; employeeTaxes: number; employerTaxes: number; netPay: number; warnings: string[];
}
export interface PayrollRunDto extends PayrollPreviewDto { id: string; number: number; journalEntryId: string; withholdingApplied: boolean }
export interface OtherTaxDto { id: string; name: string; w2Label: string; ratePercent: number; annualWageBase: number | null; isActive: boolean }
export interface MatchGroupMemberDto { employeeId: string; name: string; annualPay: number; group: number; capPercent: number }
export interface PayrollSettingsDto {
  payPeriodsPerYear: number; stateTaxMethod: StateTaxMethod; stateFlatRate: number;
  employerEin: string | null; employerAddress: string | null; stateEmployerId: string | null;
  matchPercent: number; matchGroups: number; matchCaps: number[];
  members: MatchGroupMemberDto[]; otherTaxes: OtherTaxDto[]; warnings: string[];
}
export interface W2Dto {
  id: string; taxYear: number; employeeId: string; employeeName: string; ssnLast4: string | null;
  wages: number; federalWithholding: number; socialSecurityWages: number; socialSecurityTax: number;
  medicareWages: number; medicareTax: number; retirement401k: number; retirementPlan: boolean; otherTaxes: string | null;
  stateCode: string | null; stateWages: number; stateWithholding: number; generatedUtc: string;
}
export interface W2BatchDto { taxYear: number; forms: W2Dto[]; warnings: string[] }
export interface PayStubLineDto { label: string; hours: number | null; rate: number | null; current: number; yearToDate: number }
export interface PayStubDto {
  payrollRunId: string; runNumber: number; employeeId: string; employeeName: string; title: string; employeeAddress: string | null; ssnLast4: string | null;
  employerName: string; employerAddress: string | null; employerEin: string | null;
  periodStart: string; periodEnd: string; payDate: string; withholdingApplied: boolean; taxSettings: string[];
  earnings: PayStubLineDto[]; deductions: PayStubLineDto[]; employerContributions: PayStubLineDto[];
  gross: PayStubLineDto; federalTaxableWages: PayStubLineDto; totalDeductions: PayStubLineDto; netPay: PayStubLineDto;
}
export interface HoursSummaryRowDto {
  employeeId: string; employeeName: string; title: string; totalHours: number; billableHours: number; nonBillableHours: number;
  utilization: number; laborCost: number; billableValue: number;
}
export interface HoursSummaryDto { from: string; to: string; rows: HoursSummaryRowDto[]; totalHours: number; billableHours: number; utilization: number; laborCost: number; billableValue: number }
export interface JobCostDto {
  estimateId: string; estimateNumber: number; clientName: string; issueDate: string; status: string;
  price: number; materials: number; laborHours: number; labor: number; profit: number; margin: number; invoiced: boolean;
}
