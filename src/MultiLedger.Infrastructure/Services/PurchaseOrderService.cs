using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;

namespace MultiLedger.Infrastructure.Services;

public sealed class PurchaseOrderService(AppDbContext db)
{
    public async Task<IReadOnlyList<PurchaseOrderDto>> ListAsync(
        PurchaseOrderStatus? status = null, Guid? vendorId = null, Guid? estimateId = null, CancellationToken ct = default)
    {
        var q = Query().AsNoTracking();
        if (status.HasValue) q = q.Where(p => p.Status == status.Value);
        if (vendorId.HasValue) q = q.Where(p => p.VendorId == vendorId.Value);
        if (estimateId.HasValue) q = q.Where(p => p.EstimateId == estimateId.Value);
        return (await q.OrderByDescending(p => p.Number).ToListAsync(ct)).Select(p => p.ToDto()).ToList();
    }

    public async Task<PurchaseOrderDto> GetAsync(Guid id, CancellationToken ct = default) => (await LoadAsync(id, ct)).ToDto();

    public async Task<PurchaseOrderDto> CreateAsync(UpsertPurchaseOrderRequest req, CancellationToken ct = default)
    {
        await ValidateReferencesAsync(req, ct);
        var po = new PurchaseOrder { Number = (await db.PurchaseOrders.MaxAsync(p => (int?)p.Number, ct) ?? 0) + 1 };
        Apply(po, req);
        db.PurchaseOrders.Add(po);
        await db.SaveChangesAsync(ct);
        return (await LoadAsync(po.Id, ct)).ToDto();
    }

    public async Task<PurchaseOrderDto> UpdateAsync(Guid id, UpsertPurchaseOrderRequest req, CancellationToken ct = default)
    {
        var po = await LoadAsync(id, ct);
        if (po.Status != PurchaseOrderStatus.Draft) throw new DomainException("Only draft purchase orders can be edited.");
        await ValidateReferencesAsync(req, ct);
        Apply(po, req);
        await db.SaveChangesAsync(ct);
        return (await LoadAsync(id, ct)).ToDto();
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var po = await LoadAsync(id, ct);
        if (po.Status != PurchaseOrderStatus.Draft) throw new DomainException("Only draft purchase orders can be deleted; cancel issued orders instead.");
        db.PurchaseOrders.Remove(po);
        await db.SaveChangesAsync(ct);
    }

    public async Task<PurchaseOrderDto> IssueAsync(Guid id, CancellationToken ct = default)
    {
        var po = await LoadAsync(id, ct);
        po.Issue();
        await db.SaveChangesAsync(ct);
        return po.ToDto();
    }

    public async Task<PurchaseOrderDto> CancelAsync(Guid id, CancellationToken ct = default)
    {
        var po = await LoadAsync(id, ct);
        po.Cancel();
        await db.SaveChangesAsync(ct);
        return po.ToDto();
    }

    private static void Apply(PurchaseOrder po, UpsertPurchaseOrderRequest req)
    {
        po.SetDates(req.OrderDate, req.ExpectedDate);
        po.SetLines(req.Lines.ToLineItems(), req.TaxRate);
        po.VendorId = req.VendorId;
        po.EstimateId = req.EstimateId;
        po.ExpenseAccountId = req.ExpenseAccountId;
        po.Notes = req.Notes;
    }

    /// <summary>Vendor, estimate and account must all belong to the current tenant (enforced by the query filters).</summary>
    private async Task ValidateReferencesAsync(UpsertPurchaseOrderRequest req, CancellationToken ct)
    {
        if (!await db.Vendors.AnyAsync(v => v.Id == req.VendorId, ct)) throw new NotFoundException("Vendor", req.VendorId);
        if (req.EstimateId.HasValue && !await db.Estimates.AnyAsync(e => e.Id == req.EstimateId.Value, ct))
            throw new NotFoundException("Estimate", req.EstimateId.Value);

        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == req.ExpenseAccountId, ct)
            ?? throw new NotFoundException("Account", req.ExpenseAccountId);
        if (!account.IsActive) throw new DomainException("The purchase order account is inactive.");
        if (account.Type is not (AccountType.Expense or AccountType.Asset) || account.SystemTag != SystemAccountTag.None)
            throw new DomainException("A purchase order must be charged to an expense or non-cash asset account.");
    }

    private IQueryable<PurchaseOrder> Query() =>
        db.PurchaseOrders.Include(p => p.Vendor).Include(p => p.Estimate).Include(p => p.ExpenseAccount);

    private async Task<PurchaseOrder> LoadAsync(Guid id, CancellationToken ct) =>
        await Query().SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purchase order", id);
}
