using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Purchasing;

namespace MultiLedger.Domain.Sales;

public enum PaymentMethod
{
    Cash = 1,
    Check = 2,
    BankTransfer = 3,
    Card = 4
}

public enum PaymentStatus
{
    Succeeded = 1,
    Failed = 2
}

public enum PaymentDirection
{
    /// <summary>Money received (from a client). May be linked to an invoice.</summary>
    Incoming = 1,
    /// <summary>Money paid out (to a vendor). May be linked to a purchase order.</summary>
    Outgoing = 2
}

/// <summary>
/// A cash receipt or disbursement. Links to an invoice (incoming) or purchase order (outgoing) are
/// optional and can be added after the payment is recorded.
/// </summary>
public class Payment : TenantEntity
{
    public int Number { get; set; }
    public PaymentDirection Direction { get; set; } = PaymentDirection.Incoming;
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public PaymentMethod Method { get; set; }
    public PaymentStatus Status { get; set; }
    public string? Reference { get; set; }
    public string? Memo { get; set; }

    public Guid? InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }

    /// <summary>Payer for incoming payments (optional when unlinked).</summary>
    public Guid? ClientId { get; set; }
    public Client? Client { get; set; }
    /// <summary>Payee for outgoing payments (optional when unlinked).</summary>
    public Guid? VendorId { get; set; }
    public Vendor? Vendor { get; set; }

    /// <summary>The non-cash side of the posting (A/R, Customer Deposits, an expense account, ...).</summary>
    public Guid? OffsetAccountId { get; set; }
    public Account? OffsetAccount { get; set; }

    public string? GatewayTransactionId { get; set; }
    public string? FailureReason { get; set; }
    public Guid? JournalEntryId { get; set; }

    public bool IsLinked => InvoiceId.HasValue || PurchaseOrderId.HasValue;
}
