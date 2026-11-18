using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Sales;

/// <summary>A line on an estimate or invoice. Stored as an owned type of its parent document.</summary>
public class LineItem
{
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }

    public decimal LineTotal => Money.Round(Quantity * UnitPrice);

    public LineItem Clone() => new() { Description = Description, Quantity = Quantity, UnitPrice = UnitPrice };
}

public readonly record struct DocumentTotals(decimal Subtotal, decimal TaxAmount, decimal Total)
{
    public static DocumentTotals Calculate(IReadOnlyCollection<LineItem> lines, decimal taxRatePercent)
    {
        if (taxRatePercent is < 0 or > 100) throw new DomainException("Tax rate must be between 0 and 100 percent.");
        var subtotal = Money.Round(lines.Sum(l => l.LineTotal));
        var tax = Money.Round(subtotal * taxRatePercent / 100m);
        return new DocumentTotals(subtotal, tax, subtotal + tax);
    }

    public static void ValidateLines(IReadOnlyCollection<LineItem> lines)
    {
        if (lines.Count == 0) throw new DomainException("At least one line item is required.");
        foreach (var l in lines)
        {
            if (string.IsNullOrWhiteSpace(l.Description)) throw new DomainException("Each line item requires a description.");
            if (l.Quantity <= 0) throw new DomainException("Line item quantity must be greater than zero.");
            if (l.UnitPrice < 0) throw new DomainException("Line item unit price cannot be negative.");
        }
    }
}
