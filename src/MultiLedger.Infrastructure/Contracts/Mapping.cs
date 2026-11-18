using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Domain.Sales;
using MultiLedger.Domain.Tenancy;

namespace MultiLedger.Infrastructure.Contracts;

internal static class Mapping
{
    public static TenantDto ToDto(this Tenant t) => new(t.Id, t.Name, t.Slug);

    public static UserDto ToDto(this User u) => new(u.Id, u.Email, u.DisplayName, u.Role, u.IsActive, u.LastLoginUtc);

    public static AccountDto ToDto(this Account a) => new(a.Id, a.Code, a.Name, a.Type, a.SystemTag, a.Description, a.IsActive);

    public static ClientDto ToDto(this Client c) => new(c.Id, c.Name, c.Email, c.Phone, c.BillingAddress, c.IsActive);

    public static VendorDto ToDto(this Vendor v) => new(v.Id, v.Name, v.Email, v.Phone, v.Address, v.IsActive);

    public static LineItemDto ToDto(this LineItem l) => new(l.Description, l.Quantity, l.UnitPrice, l.LineTotal);

    public static List<LineItem> ToLineItems(this IEnumerable<LineItemInput>? lines) =>
        (lines ?? []).Select(l => new LineItem { Description = l.Description?.Trim() ?? "", Quantity = l.Quantity, UnitPrice = l.UnitPrice }).ToList();

    public static EstimateDto ToDto(this Estimate e) => new(
        e.Id, e.Number, e.ClientId, e.Client?.Name ?? "", e.IssueDate, e.ExpiryDate, e.Status, e.Notes, e.TaxRate,
        e.Lines.Select(ToDto).ToList(), e.Subtotal, e.TaxAmount, e.Total, e.ConvertedInvoiceId);

    public static InvoiceDto ToDto(this Invoice i) => new(
        i.Id, i.Number, i.ClientId, i.Client?.Name ?? "", i.EstimateId, i.Estimate?.Number, i.IssueDate, i.DueDate, i.Status, i.Notes, i.TaxRate,
        i.Lines.Select(ToDto).ToList(), i.Subtotal, i.TaxAmount, i.Total, i.AmountPaid, i.BalanceDue, i.JournalEntryId);

    public static PurchaseOrderDto ToDto(this PurchaseOrder p) => new(
        p.Id, p.Number, p.VendorId, p.Vendor?.Name ?? "", p.EstimateId, p.Estimate?.Number,
        p.ExpenseAccountId, p.ExpenseAccount?.Code ?? "", p.ExpenseAccount?.Name ?? "",
        p.OrderDate, p.ExpectedDate, p.Status, p.Notes, p.TaxRate,
        p.Lines.Select(ToDto).ToList(), p.Subtotal, p.TaxAmount, p.Total, p.AmountPaid, p.BalanceDue);

    public static PaymentDto ToDto(this Payment p) => new(
        p.Id, p.Number, p.Direction, p.Date, p.Amount, p.Method, p.Status, p.Reference, p.Memo,
        p.InvoiceId, p.Invoice?.Number, p.PurchaseOrderId, p.PurchaseOrder?.Number,
        p.ClientId, p.VendorId, p.Client?.Name ?? p.Vendor?.Name ?? "",
        p.OffsetAccountId, p.OffsetAccount?.Code, p.OffsetAccount?.Name,
        p.GatewayTransactionId, p.FailureReason, p.JournalEntryId);

    public static JournalEntryDto ToDto(this JournalEntry j) => new(
        j.Id, j.Number, j.Date, j.Memo, j.Status, j.Source, j.SourceId, j.ReversalOfId, j.ReversedById, j.PostedUtc,
        j.Lines.Select(l => new JournalLineDto(l.Id, l.AccountId, l.Account?.Code ?? "", l.Account?.Name ?? "", l.Debit, l.Credit, l.Description)).ToList(),
        j.TotalDebits, j.TotalCredits);
}
