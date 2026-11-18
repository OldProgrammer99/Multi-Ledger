using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;

namespace MultiLedger.Infrastructure.Services;

public sealed class EstimateService(AppDbContext db, TimeProvider clock)
{
    public const int DefaultPaymentTermsDays = 30;

    public async Task<IReadOnlyList<EstimateDto>> ListAsync(EstimateStatus? status = null, Guid? clientId = null, CancellationToken ct = default)
    {
        var q = db.Estimates.AsNoTracking().Include(e => e.Client).AsQueryable();
        if (status.HasValue) q = q.Where(e => e.Status == status.Value);
        if (clientId.HasValue) q = q.Where(e => e.ClientId == clientId.Value);
        return (await q.OrderByDescending(e => e.Number).ToListAsync(ct)).Select(e => e.ToDto()).ToList();
    }

    public async Task<EstimateDto> GetAsync(Guid id, CancellationToken ct = default) => (await LoadAsync(id, ct)).ToDto();

    public async Task<EstimateDto> CreateAsync(UpsertEstimateRequest req, CancellationToken ct = default)
    {
        await EnsureClientAsync(req.ClientId, ct);
        var estimate = new Estimate
        {
            Number = (await db.Estimates.MaxAsync(e => (int?)e.Number, ct) ?? 0) + 1,
            ClientId = req.ClientId
        };
        Apply(estimate, req);
        db.Estimates.Add(estimate);
        await db.SaveChangesAsync(ct);
        return (await LoadAsync(estimate.Id, ct)).ToDto();
    }

    public async Task<EstimateDto> UpdateAsync(Guid id, UpsertEstimateRequest req, CancellationToken ct = default)
    {
        var estimate = await LoadAsync(id, ct);
        await EnsureClientAsync(req.ClientId, ct);
        estimate.ClientId = req.ClientId;
        Apply(estimate, req);
        await db.SaveChangesAsync(ct);
        return (await LoadAsync(id, ct)).ToDto();
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var estimate = await LoadAsync(id, ct);
        if (estimate.Status != EstimateStatus.Draft) throw new DomainException("Only draft estimates can be deleted.");
        if (await db.Invoices.AnyAsync(i => i.EstimateId == id, ct) || await db.PurchaseOrders.AnyAsync(p => p.EstimateId == id, ct))
            throw new DomainException("This estimate is linked to invoices or purchase orders and cannot be deleted.");
        db.Estimates.Remove(estimate);
        await db.SaveChangesAsync(ct);
    }

    public Task<EstimateDto> SendAsync(Guid id, CancellationToken ct = default) => ChangeAsync(id, e => e.MarkSent(), ct);
    public Task<EstimateDto> AcceptAsync(Guid id, CancellationToken ct = default) => ChangeAsync(id, e => e.Accept(), ct);
    public Task<EstimateDto> RejectAsync(Guid id, CancellationToken ct = default) => ChangeAsync(id, e => e.Reject(), ct);

    /// <summary>Creates a draft invoice from the estimate and marks the estimate converted.</summary>
    public async Task<InvoiceDto> ConvertToInvoiceAsync(Guid id, CancellationToken ct = default)
    {
        var estimate = await LoadAsync(id, ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var invoice = new Invoice
        {
            Number = (await db.Invoices.MaxAsync(i => (int?)i.Number, ct) ?? 0) + 1,
            ClientId = estimate.ClientId,
            EstimateId = estimate.Id,
            Notes = estimate.Notes
        };
        invoice.SetDates(today, today.AddDays(DefaultPaymentTermsDays));
        invoice.SetLines(estimate.Lines, estimate.TaxRate);
        estimate.MarkConverted(invoice.Id);
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync(ct);

        var saved = await db.Invoices.AsNoTracking().Include(i => i.Client).Include(i => i.Estimate).SingleAsync(i => i.Id == invoice.Id, ct);
        return saved.ToDto();
    }

    private async Task<EstimateDto> ChangeAsync(Guid id, Action<Estimate> change, CancellationToken ct)
    {
        var estimate = await LoadAsync(id, ct);
        change(estimate);
        await db.SaveChangesAsync(ct);
        return estimate.ToDto();
    }

    private static void Apply(Estimate e, UpsertEstimateRequest req)
    {
        if (req.ExpiryDate.HasValue && req.ExpiryDate.Value < req.IssueDate)
            throw new DomainException("Expiry date cannot be before the issue date.");
        e.SetLines(req.Lines.ToLineItems(), req.TaxRate);
        e.IssueDate = req.IssueDate;
        e.ExpiryDate = req.ExpiryDate;
        e.Notes = req.Notes;
    }

    private async Task EnsureClientAsync(Guid clientId, CancellationToken ct)
    {
        // The tenant query filter guarantees a client from another tenant is never found.
        if (!await db.Clients.AnyAsync(c => c.Id == clientId, ct)) throw new NotFoundException("Client", clientId);
    }

    private async Task<Estimate> LoadAsync(Guid id, CancellationToken ct) =>
        await db.Estimates.Include(e => e.Client).SingleOrDefaultAsync(e => e.Id == id, ct)
        ?? throw new NotFoundException("Estimate", id);
}
