using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Payments;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Services;

/// <summary>
/// Incoming and outgoing payments. Links to invoices / purchase orders are optional and can be made later.
///
/// Postings:
///   Incoming, linked to invoice ........ Dr Cash / Cr Accounts Receivable
///   Incoming, unlinked ................. Dr Cash / Cr chosen account (default Customer Deposits)
///   Outgoing, linked to purchase order . Dr PO account (or chosen account) / Cr Cash
///   Outgoing, unlinked ................. Dr chosen account / Cr Cash
///   Linking later ...................... reclassifies from the original offset account to A/R or the PO account
/// </summary>
public sealed class PaymentService(AppDbContext db, JournalService journal, IPaymentGateway gateway, TenantContext tenantContext)
{
    public async Task<IReadOnlyList<PaymentDto>> ListAsync(
        Guid? invoiceId = null, PaymentDirection? direction = null, Guid? purchaseOrderId = null, CancellationToken ct = default)
    {
        var q = Query().AsNoTracking();
        if (invoiceId.HasValue) q = q.Where(p => p.InvoiceId == invoiceId.Value);
        if (purchaseOrderId.HasValue) q = q.Where(p => p.PurchaseOrderId == purchaseOrderId.Value);
        if (direction.HasValue) q = q.Where(p => p.Direction == direction.Value);
        return (await q.OrderByDescending(p => p.Number).ToListAsync(ct)).Select(p => p.ToDto()).ToList();
    }

    public async Task<PaymentDto> GetAsync(Guid id, CancellationToken ct = default) =>
        (await Query().AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Payment", id)).ToDto();

    public async Task<PaymentDto> RecordAsync(RecordPaymentRequest req, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(req.Method)) throw new DomainException("Invalid payment method.");
        if (!Enum.IsDefined(req.Direction)) throw new DomainException("Invalid payment direction.");
        ValidateAmount(req.Amount);

        var payment = new Payment
        {
            Number = (await db.Payments.MaxAsync(p => (int?)p.Number, ct) ?? 0) + 1,
            Direction = req.Direction,
            Date = req.Date,
            Amount = req.Amount,
            Method = req.Method,
            Reference = Clean(req.Reference),
            Memo = Clean(req.Memo)
        };

        return req.Direction == PaymentDirection.Incoming
            ? await RecordIncomingAsync(payment, req, ct)
            : await RecordOutgoingAsync(payment, req, ct);
    }

    private async Task<PaymentDto> RecordIncomingAsync(Payment payment, RecordPaymentRequest req, CancellationToken ct)
    {
        if (req.PurchaseOrderId.HasValue || req.VendorId.HasValue)
            throw new DomainException("Incoming payments are received from clients and can only be linked to invoices.");

        var cash = await journal.GetSystemAccountAsync(SystemAccountTag.Cash, ct);
        Account offset;
        if (req.InvoiceId.HasValue)
        {
            var invoice = await db.Invoices.Include(i => i.Client).SingleOrDefaultAsync(i => i.Id == req.InvoiceId.Value, ct)
                ?? throw new NotFoundException("Invoice", req.InvoiceId.Value);
            invoice.ValidatePayment(req.Amount);
            if (req.ClientId.HasValue && req.ClientId != invoice.ClientId)
                throw new DomainException("The payment's client does not match the invoice's client.");
            payment.InvoiceId = invoice.Id;
            payment.Invoice = invoice;
            payment.ClientId = invoice.ClientId;
            offset = await journal.GetSystemAccountAsync(SystemAccountTag.AccountsReceivable, ct);
        }
        else
        {
            if (req.ClientId.HasValue)
            {
                if (!await db.Clients.AnyAsync(c => c.Id == req.ClientId.Value, ct)) throw new NotFoundException("Client", req.ClientId.Value);
                payment.ClientId = req.ClientId;
            }
            offset = req.AccountId.HasValue
                ? await GetOffsetAccountAsync(req.AccountId.Value, cash, ct)
                : await journal.GetSystemAccountAsync(SystemAccountTag.CustomerDeposits, ct);
        }
        payment.OffsetAccountId = offset.Id;

        // Card receipts are charged through the processor before anything is posted.
        if (req.Method == PaymentMethod.Card)
        {
            if (string.IsNullOrWhiteSpace(req.CardToken)) throw new DomainException("A card token is required for card payments.");
            var description = payment.Invoice is { } inv ? $"Invoice #{inv.Number}" : $"Payment #{payment.Number}";
            var result = await gateway.ChargeAsync(new PaymentChargeRequest(
                payment.Id, tenantContext.RequireTenantId(), req.Amount, "USD", req.CardToken, description), ct);
            if (!result.Succeeded)
            {
                payment.Status = PaymentStatus.Failed;
                payment.FailureReason = result.FailureReason ?? "Payment failed.";
                db.Payments.Add(payment);
                await db.SaveChangesAsync(ct);
                return await GetAsync(payment.Id, ct);
            }
            payment.GatewayTransactionId = result.TransactionId;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var memo = payment.Invoice is { } linked
            ? $"Payment #{payment.Number} received for invoice #{linked.Number} - {linked.Client?.Name}"
            : $"Payment #{payment.Number} received{await PartySuffixAsync(payment, ct)}";
        var entry = await journal.CreatePostedSystemEntryAsync(req.Date, memo, JournalSource.Payment, payment.Id,
            [
                (cash.Id, req.Amount, 0m, $"{req.Method} receipt"),
                (offset.Id, 0m, req.Amount, payment.Memo ?? payment.Reference),
            ], ct);
        payment.Invoice?.ApplyPayment(req.Amount);
        return await CompleteAsync(payment, entry, tx, ct);
    }

    private async Task<PaymentDto> RecordOutgoingAsync(Payment payment, RecordPaymentRequest req, CancellationToken ct)
    {
        if (req.InvoiceId.HasValue || req.ClientId.HasValue)
            throw new DomainException("Outgoing payments are made to vendors and can only be linked to purchase orders.");

        var cash = await journal.GetSystemAccountAsync(SystemAccountTag.Cash, ct);
        Account offset;
        if (req.PurchaseOrderId.HasValue)
        {
            var po = await db.PurchaseOrders.Include(p => p.Vendor).SingleOrDefaultAsync(p => p.Id == req.PurchaseOrderId.Value, ct)
                ?? throw new NotFoundException("Purchase order", req.PurchaseOrderId.Value);
            po.ValidatePayment(req.Amount);
            if (req.VendorId.HasValue && req.VendorId != po.VendorId)
                throw new DomainException("The payment's vendor does not match the purchase order's vendor.");
            payment.PurchaseOrderId = po.Id;
            payment.PurchaseOrder = po;
            payment.VendorId = po.VendorId;
            offset = await GetOffsetAccountAsync(req.AccountId ?? po.ExpenseAccountId, cash, ct);
        }
        else
        {
            if (req.VendorId.HasValue)
            {
                if (!await db.Vendors.AnyAsync(v => v.Id == req.VendorId.Value, ct)) throw new NotFoundException("Vendor", req.VendorId.Value);
                payment.VendorId = req.VendorId;
            }
            if (!req.AccountId.HasValue)
                throw new DomainException("Choose the account to charge for an outgoing payment that is not linked to a purchase order.");
            offset = await GetOffsetAccountAsync(req.AccountId.Value, cash, ct);
        }
        payment.OffsetAccountId = offset.Id;
        // Outgoing card payments (company card) are recorded, not charged through the receivables gateway.

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var memo = payment.PurchaseOrder is { } linked
            ? $"Payment #{payment.Number} for PO #{linked.Number} - {linked.Vendor?.Name}"
            : $"Payment #{payment.Number} paid{await PartySuffixAsync(payment, ct)}";
        var entry = await journal.CreatePostedSystemEntryAsync(req.Date, memo, JournalSource.Payment, payment.Id,
            [
                (offset.Id, req.Amount, 0m, payment.Memo ?? payment.Reference),
                (cash.Id, 0m, req.Amount, $"{req.Method} disbursement"),
            ], ct);
        payment.PurchaseOrder?.ApplyPayment(req.Amount);
        return await CompleteAsync(payment, entry, tx, ct);
    }

    /// <summary>
    /// Links a previously unlinked payment to an invoice (incoming) or purchase order (outgoing), applying it
    /// to the document's balance and reclassifying the original posting if a different account was used.
    /// </summary>
    public async Task<PaymentDto> LinkAsync(Guid id, LinkPaymentRequest req, CancellationToken ct = default)
    {
        if (req.InvoiceId.HasValue == req.PurchaseOrderId.HasValue)
            throw new DomainException("Specify exactly one of an invoice or a purchase order to link.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var payment = await db.Payments.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Payment", id);
        if (payment.Status != PaymentStatus.Succeeded) throw new DomainException("Only successful payments can be linked.");
        if (payment.IsLinked) throw new DomainException("This payment is already linked to a document.");
        var originalOffset = payment.OffsetAccountId
            ?? throw new DomainException("This payment has no posting to reclassify.");

        if (req.InvoiceId.HasValue)
        {
            if (payment.Direction != PaymentDirection.Incoming)
                throw new DomainException("Only incoming payments can be linked to invoices.");
            var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.Id == req.InvoiceId.Value, ct)
                ?? throw new NotFoundException("Invoice", req.InvoiceId.Value);
            if (payment.ClientId.HasValue && payment.ClientId != invoice.ClientId)
                throw new DomainException("The payment's client does not match the invoice's client.");
            invoice.ValidatePayment(payment.Amount);

            var ar = await journal.GetSystemAccountAsync(SystemAccountTag.AccountsReceivable, ct);
            if (originalOffset != ar.Id)
                await journal.CreatePostedSystemEntryAsync(payment.Date, $"Apply payment #{payment.Number} to invoice #{invoice.Number}",
                    JournalSource.Payment, payment.Id,
                    [(originalOffset, payment.Amount, 0m, "Reclassify"), (ar.Id, 0m, payment.Amount, $"Invoice #{invoice.Number}")], ct);

            invoice.ApplyPayment(payment.Amount);
            payment.InvoiceId = invoice.Id;
            payment.ClientId = invoice.ClientId;
            payment.OffsetAccountId = ar.Id;
        }
        else
        {
            if (payment.Direction != PaymentDirection.Outgoing)
                throw new DomainException("Only outgoing payments can be linked to purchase orders.");
            var po = await db.PurchaseOrders.SingleOrDefaultAsync(p => p.Id == req.PurchaseOrderId!.Value, ct)
                ?? throw new NotFoundException("Purchase order", req.PurchaseOrderId!.Value);
            if (payment.VendorId.HasValue && payment.VendorId != po.VendorId)
                throw new DomainException("The payment's vendor does not match the purchase order's vendor.");
            po.ValidatePayment(payment.Amount);

            if (originalOffset != po.ExpenseAccountId)
                await journal.CreatePostedSystemEntryAsync(payment.Date, $"Apply payment #{payment.Number} to PO #{po.Number}",
                    JournalSource.Payment, payment.Id,
                    [(po.ExpenseAccountId, payment.Amount, 0m, $"PO #{po.Number}"), (originalOffset, 0m, payment.Amount, "Reclassify")], ct);

            po.ApplyPayment(payment.Amount);
            payment.PurchaseOrderId = po.Id;
            payment.VendorId = po.VendorId;
            payment.OffsetAccountId = po.ExpenseAccountId;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    private async Task<PaymentDto> CompleteAsync(Payment payment, JournalEntry entry,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, CancellationToken ct)
    {
        payment.Status = PaymentStatus.Succeeded;
        payment.JournalEntryId = entry.Id;
        db.Payments.Add(payment);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(payment.Id, ct);
    }

    /// <summary>The offset account must belong to this tenant (query filter), be active, and not be the cash account itself.</summary>
    private async Task<Account> GetOffsetAccountAsync(Guid accountId, Account cash, CancellationToken ct)
    {
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId, ct) ?? throw new NotFoundException("Account", accountId);
        if (!account.IsActive) throw new DomainException("Payments cannot be posted to an inactive account.");
        if (account.Id == cash.Id) throw new DomainException("The offset account cannot be the cash account.");
        return account;
    }

    private async Task<string> PartySuffixAsync(Payment p, CancellationToken ct)
    {
        if (p.ClientId.HasValue) return " from " + await db.Clients.Where(c => c.Id == p.ClientId).Select(c => c.Name).SingleAsync(ct);
        if (p.VendorId.HasValue) return " to " + await db.Vendors.Where(v => v.Id == p.VendorId).Select(v => v.Name).SingleAsync(ct);
        return "";
    }

    private static void ValidateAmount(decimal amount)
    {
        if (amount <= 0) throw new DomainException("Payment amount must be greater than zero.");
        if (Money.HasMoreThanTwoDecimals(amount)) throw new DomainException("Payment amount cannot have more than two decimal places.");
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private IQueryable<Payment> Query() => db.Payments
        .Include(p => p.Invoice).Include(p => p.PurchaseOrder)
        .Include(p => p.Client).Include(p => p.Vendor).Include(p => p.OffsetAccount);
}
