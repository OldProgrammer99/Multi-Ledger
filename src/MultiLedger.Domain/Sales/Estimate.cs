using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Sales;

public enum EstimateStatus
{
    Draft = 1,
    Sent = 2,
    Accepted = 3,
    Rejected = 4,
    Converted = 5
}

public class Estimate : TenantEntity
{
    public int Number { get; set; }
    public Guid ClientId { get; set; }
    public Client? Client { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public EstimateStatus Status { get; set; } = EstimateStatus.Draft;
    public string? Notes { get; set; }
    public decimal TaxRate { get; set; }
    public List<LineItem> Lines { get; set; } = [];
    public decimal Subtotal { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal Total { get; set; }
    public Guid? ConvertedInvoiceId { get; set; }

    public bool IsEditable => Status is EstimateStatus.Draft or EstimateStatus.Sent;

    public void SetLines(IReadOnlyCollection<LineItem> lines, decimal taxRatePercent)
    {
        if (!IsEditable) throw new DomainException($"An estimate in status {Status} cannot be edited.");
        DocumentTotals.ValidateLines(lines);
        var totals = DocumentTotals.Calculate(lines, taxRatePercent);
        Lines = lines.Select(l => l.Clone()).ToList();
        TaxRate = taxRatePercent;
        (Subtotal, TaxAmount, Total) = (totals.Subtotal, totals.TaxAmount, totals.Total);
    }

    public void MarkSent() => Transition(EstimateStatus.Sent, EstimateStatus.Draft);
    public void Accept() => Transition(EstimateStatus.Accepted, EstimateStatus.Draft, EstimateStatus.Sent);
    public void Reject() => Transition(EstimateStatus.Rejected, EstimateStatus.Draft, EstimateStatus.Sent);

    public void MarkConverted(Guid invoiceId)
    {
        Transition(EstimateStatus.Converted, EstimateStatus.Draft, EstimateStatus.Sent, EstimateStatus.Accepted);
        ConvertedInvoiceId = invoiceId;
    }

    private void Transition(EstimateStatus to, params EstimateStatus[] allowedFrom)
    {
        if (!allowedFrom.Contains(Status))
            throw new DomainException($"Cannot change estimate from {Status} to {to}.");
        Status = to;
    }
}
