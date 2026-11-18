using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;

namespace MultiLedger.Infrastructure.Services;

public sealed class VendorService(AppDbContext db)
{
    public async Task<IReadOnlyList<VendorDto>> ListAsync(string? search = null, bool includeInactive = false, CancellationToken ct = default)
    {
        var q = db.Vendors.AsNoTracking();
        if (!includeInactive) q = q.Where(v => v.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(v => v.Name.Contains(s) || (v.Email != null && v.Email.Contains(s)));
        }
        return (await q.OrderBy(v => v.Name).ToListAsync(ct)).Select(v => v.ToDto()).ToList();
    }

    public async Task<VendorDto> GetAsync(Guid id, CancellationToken ct = default) => (await FindAsync(id, ct)).ToDto();

    public async Task<VendorDto> CreateAsync(UpsertVendorRequest req, CancellationToken ct = default)
    {
        Validate(req);
        var vendor = new Vendor();
        Apply(vendor, req);
        db.Vendors.Add(vendor);
        await db.SaveChangesAsync(ct);
        return vendor.ToDto();
    }

    public async Task<VendorDto> UpdateAsync(Guid id, UpsertVendorRequest req, CancellationToken ct = default)
    {
        Validate(req);
        var vendor = await FindAsync(id, ct);
        Apply(vendor, req);
        await db.SaveChangesAsync(ct);
        return vendor.ToDto();
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var vendor = await FindAsync(id, ct);
        if (await db.PurchaseOrders.AnyAsync(p => p.VendorId == id, ct) || await db.Payments.AnyAsync(p => p.VendorId == id, ct))
            throw new DomainException("A vendor with purchase orders or payments cannot be deleted; deactivate it instead.");
        db.Vendors.Remove(vendor);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Vendor> FindAsync(Guid id, CancellationToken ct) =>
        await db.Vendors.SingleOrDefaultAsync(v => v.Id == id, ct) ?? throw new NotFoundException("Vendor", id);

    private static void Validate(UpsertVendorRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 200) throw new DomainException("Vendor name is required (max 200 characters).");
        if (!string.IsNullOrWhiteSpace(req.Email)) AuthService.ValidateEmail(req.Email);
    }

    private static void Apply(Vendor v, UpsertVendorRequest req)
    {
        v.Name = req.Name.Trim();
        v.Email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
        v.Phone = string.IsNullOrWhiteSpace(req.Phone) ? null : req.Phone.Trim();
        v.Address = string.IsNullOrWhiteSpace(req.Address) ? null : req.Address.Trim();
        v.IsActive = req.IsActive;
    }
}
