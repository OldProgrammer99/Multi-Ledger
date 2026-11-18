using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Sales;

namespace MultiLedger.Domain.Purchasing;

public enum PurchaseOrderStatus
{
    Draft = 1,
    Issued = 2,
    PartiallyPaid = 3,
    Paid = 4,
    Cancelled = 5
}

/// <summary>
/// An order placed with a vendor. A purchase order is a commitment, not an accounting transaction,
/// so it does not post to the ledger; outgoing payments made against it do
/// (Dr <see cref="ExpenseAccountId"/> / Cr Cash). It may optionally be associated with an estimate
/// (e.g. materials bought for a quoted job).
/// </summary>
public class PurchaseOrder : TenantEntity
{
    public int Number { get; set; }
    public Guid VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public Guid? EstimateId { get; set; }
    public Estimate? Estimate { get; set; }

    /// <summary>Account debited when the order is paid (an expense, or an asset such as inventory/equipment).</summary>
    public Guid ExpenseAccountId { get; set; }
    public Account? ExpenseAccount { get; set; }

    public DateOnly OrderDate { get; set; }
    public DateOnly? ExpectedDate { get; set; }
    public PurchaseOrderStatus Status { get; set; } = PurchaseOrderStatus.Draft;
    public string? Notes { get; set; }
    public decimal TaxRate { get; set; }
    public List<LineItem> Lines { get; set; } = [];
    public decimal Subtotal { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal Total { get; set; }
    public decimal AmountPaid { get; set; }

    public decimal BalanceDue => Total - AmountPaid;

    public void SetLines(IReadOnlyCollection<LineItem> lines, decimal taxRatePercent)
    {
        EnsureDraft();
        DocumentTotals.ValidateLines(lines);
        var totals = DocumentTotals.Calculate(lines, taxRatePercent);
        Lines = lines.Select(l => l.Clone()).ToList();
        TaxRate = taxRatePercent;
        (Subtotal, TaxAmount, Total) = (totals.Subtotal, totals.TaxAmount, totals.Total);
    }

    public void SetDates(DateOnly orderDate, DateOnly? expectedDate)
    {
        EnsureDraft();
        if (expectedDate.HasValue && expectedDate.Value < orderDate)
            throw new DomainException("Expected date cannot be before the order date.");
        OrderDate = orderDate;
        ExpectedDate = expectedDate;
    }

    /// <summary>Marks the order as placed with the vendor; it can then be paid but no longer edited.</summary>
    public void Issue()
    {
        if (Status != PurchaseOrderStatus.Draft) throw new DomainException("Only draft purchase orders can be issued.");
        if (Total <= 0) throw new DomainException("A purchase order must have a positive total to be issued.");
        Status = PurchaseOrderStatus.Issued;
    }

    public void ValidatePayment(decimal amount)
    {
        if (Status is not (PurchaseOrderStatus.Issued or PurchaseOrderStatus.PartiallyPaid))
            throw new DomainException($"Payments cannot be made against a purchase order in status {Status}.");
        if (amount <= 0) throw new DomainException("Payment amount must be greater than zero.");
        if (Money.HasMoreThanTwoDecimals(amount)) throw new DomainException("Payment amount cannot have more than two decimal places.");
        if (amount > BalanceDue) throw new DomainException($"Payment of {amount:0.00} exceeds the purchase order balance of {BalanceDue:0.00}.");
    }

    public void ApplyPayment(decimal amount)
    {
        ValidatePayment(amount);
        AmountPaid += amount;
        Status = BalanceDue == 0 ? PurchaseOrderStatus.Paid : PurchaseOrderStatus.PartiallyPaid;
    }

    public void Cancel()
    {
        if (Status == PurchaseOrderStatus.Cancelled) throw new DomainException("Purchase order is already cancelled.");
        if (AmountPaid > 0) throw new DomainException("A purchase order with payments made against it cannot be cancelled.");
        Status = PurchaseOrderStatus.Cancelled;
    }

    private void EnsureDraft()
    {
        if (Status != PurchaseOrderStatus.Draft) throw new DomainException("Only draft purchase orders can be edited.");
    }
}
