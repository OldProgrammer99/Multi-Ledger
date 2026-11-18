using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Sales;

public enum InvoiceStatus
{
    Draft = 1,
    Issued = 2,
    PartiallyPaid = 3,
    Paid = 4,
    Void = 5
}

public class Invoice : TenantEntity
{
    public int Number { get; set; }
    public Guid ClientId { get; set; }
    public Client? Client { get; set; }
    /// <summary>Optional link to the estimate this invoice bills (must be for the same client).</summary>
    public Guid? EstimateId { get; set; }
    public Estimate? Estimate { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly DueDate { get; set; }
    public InvoiceStatus Status { get; set; } = InvoiceStatus.Draft;
    public string? Notes { get; set; }
    public decimal TaxRate { get; set; }
    public List<LineItem> Lines { get; set; } = [];
    public decimal Subtotal { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal Total { get; set; }
    public decimal AmountPaid { get; set; }
    public Guid? JournalEntryId { get; set; }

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

    public void SetDates(DateOnly issueDate, DateOnly dueDate)
    {
        EnsureDraft();
        if (dueDate < issueDate) throw new DomainException("Due date cannot be before the issue date.");
        IssueDate = issueDate;
        DueDate = dueDate;
    }

    public void Issue(Guid journalEntryId)
    {
        if (Status != InvoiceStatus.Draft) throw new DomainException("Only draft invoices can be issued.");
        if (Total <= 0) throw new DomainException("An invoice must have a positive total to be issued.");
        Status = InvoiceStatus.Issued;
        JournalEntryId = journalEntryId;
    }

    public void ValidatePayment(decimal amount)
    {
        if (Status is not (InvoiceStatus.Issued or InvoiceStatus.PartiallyPaid))
            throw new DomainException($"Payments cannot be applied to an invoice in status {Status}.");
        if (amount <= 0) throw new DomainException("Payment amount must be greater than zero.");
        if (Money.HasMoreThanTwoDecimals(amount)) throw new DomainException("Payment amount cannot have more than two decimal places.");
        if (amount > BalanceDue) throw new DomainException($"Payment of {amount:0.00} exceeds the balance due of {BalanceDue:0.00}.");
    }

    public void ApplyPayment(decimal amount)
    {
        ValidatePayment(amount);
        AmountPaid += amount;
        Status = BalanceDue == 0 ? InvoiceStatus.Paid : InvoiceStatus.PartiallyPaid;
    }

    /// <summary>Voids the invoice. Returns true if a posted journal entry must be reversed.</summary>
    public bool Void()
    {
        if (Status == InvoiceStatus.Void) throw new DomainException("Invoice is already void.");
        if (AmountPaid > 0) throw new DomainException("An invoice with payments applied cannot be voided.");
        var wasPosted = Status != InvoiceStatus.Draft;
        Status = InvoiceStatus.Void;
        return wasPosted;
    }

    private void EnsureDraft()
    {
        if (Status != InvoiceStatus.Draft) throw new DomainException("Only draft invoices can be edited.");
    }
}
