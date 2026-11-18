using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;

namespace MultiLedger.Infrastructure.Services;

public sealed class InvoiceService(AppDbContext db, JournalService journal)
{
    public async Task<IReadOnlyList<InvoiceDto>> ListAsync(InvoiceStatus? status = null, Guid? clientId = null, Guid? estimateId = null, CancellationToken ct = default)
    {
        var q = db.Invoices.AsNoTracking().Include(i => i.Client).Include(i => i.Estimate).AsQueryable();
        if (status.HasValue) q = q.Where(i => i.Status == status.Value);
        if (clientId.HasValue) q = q.Where(i => i.ClientId == clientId.Value);
        if (estimateId.HasValue) q = q.Where(i => i.EstimateId == estimateId.Value);
        return (await q.OrderByDescending(i => i.Number).ToListAsync(ct)).Select(i => i.ToDto()).ToList();
    }

    public async Task<InvoiceDto> GetAsync(Guid id, CancellationToken ct = default) => (await LoadAsync(id, ct)).ToDto();

    public async Task<InvoiceDto> CreateAsync(UpsertInvoiceRequest req, CancellationToken ct = default)
    {
        await EnsureClientAsync(req.ClientId, ct);
        await EnsureEstimateLinkAsync(req.EstimateId, req.ClientId, ct);
        var invoice = new Invoice
        {
            Number = (await db.Invoices.MaxAsync(i => (int?)i.Number, ct) ?? 0) + 1,
            ClientId = req.ClientId,
            EstimateId = req.EstimateId,
            Notes = req.Notes
        };
        invoice.SetDates(req.IssueDate, req.DueDate);
        invoice.SetLines(req.Lines.ToLineItems(), req.TaxRate);
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync(ct);
        return (await LoadAsync(invoice.Id, ct)).ToDto();
    }

    public async Task<InvoiceDto> UpdateAsync(Guid id, UpsertInvoiceRequest req, CancellationToken ct = default)
    {
        var invoice = await LoadAsync(id, ct);
        await EnsureClientAsync(req.ClientId, ct);
        if (invoice.Status != InvoiceStatus.Draft) throw new DomainException("Only draft invoices can be edited.");
        await EnsureEstimateLinkAsync(req.EstimateId, req.ClientId, ct);
        invoice.ClientId = req.ClientId;
        invoice.EstimateId = req.EstimateId;
        invoice.Notes = req.Notes;
        invoice.SetDates(req.IssueDate, req.DueDate);
        invoice.SetLines(req.Lines.ToLineItems(), req.TaxRate);
        await db.SaveChangesAsync(ct);
        return (await LoadAsync(id, ct)).ToDto();
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var invoice = await LoadAsync(id, ct);
        if (invoice.Status != InvoiceStatus.Draft) throw new DomainException("Only draft invoices can be deleted; void issued invoices instead.");
        db.Invoices.Remove(invoice);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Issues the invoice and posts: Dr Accounts Receivable (total) / Cr Sales Revenue (subtotal) / Cr Sales Tax Payable (tax).
    /// </summary>
    public async Task<InvoiceDto> IssueAsync(Guid id, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var invoice = await LoadAsync(id, ct);
        if (invoice.Status != InvoiceStatus.Draft) throw new DomainException("Only draft invoices can be issued.");

        var ar = await journal.GetSystemAccountAsync(SystemAccountTag.AccountsReceivable, ct);
        var revenue = await journal.GetSystemAccountAsync(SystemAccountTag.SalesRevenue, ct);
        var tax = await journal.GetSystemAccountAsync(SystemAccountTag.SalesTaxPayable, ct);

        var entry = await journal.CreatePostedSystemEntryAsync(
            invoice.IssueDate,
            $"Invoice #{invoice.Number} - {invoice.Client?.Name}",
            JournalSource.Invoice, invoice.Id,
            [
                (ar.Id, invoice.Total, 0m, $"Invoice #{invoice.Number}"),
                (revenue.Id, 0m, invoice.Subtotal, "Sales"),
                (tax.Id, 0m, invoice.TaxAmount, "Sales tax"),
            ], ct);

        invoice.Issue(entry.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return invoice.ToDto();
    }

    /// <summary>Voids the invoice; if it had been issued, posts a reversing journal entry.</summary>
    public async Task<InvoiceDto> VoidAsync(Guid id, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var invoice = await LoadAsync(id, ct);
        var mustReverse = invoice.Void();
        if (mustReverse && invoice.JournalEntryId.HasValue)
        {
            var original = await db.JournalEntries.Include(j => j.Lines).SingleAsync(j => j.Id == invoice.JournalEntryId.Value, ct);
            await journal.ReverseInternalAsync(original, null, $"Void of invoice #{invoice.Number}", ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return invoice.ToDto();
    }

    private async Task EnsureClientAsync(Guid clientId, CancellationToken ct)
    {
        if (!await db.Clients.AnyAsync(c => c.Id == clientId, ct)) throw new NotFoundException("Client", clientId);
    }

    /// <summary>An optional estimate link must point to an estimate of this tenant for the same client.</summary>
    private async Task EnsureEstimateLinkAsync(Guid? estimateId, Guid clientId, CancellationToken ct)
    {
        if (!estimateId.HasValue) return;
        var estimate = await db.Estimates.AsNoTracking().Where(e => e.Id == estimateId.Value)
            .Select(e => new { e.ClientId, e.Status }).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("Estimate", estimateId.Value);
        if (estimate.ClientId != clientId) throw new DomainException("The linked estimate is for a different client.");
        if (estimate.Status == EstimateStatus.Rejected) throw new DomainException("An invoice cannot be linked to a rejected estimate.");
    }

    private async Task<Invoice> LoadAsync(Guid id, CancellationToken ct) =>
        await db.Invoices.Include(i => i.Client).Include(i => i.Estimate).SingleOrDefaultAsync(i => i.Id == id, ct)
        ?? throw new NotFoundException("Invoice", id);
}
