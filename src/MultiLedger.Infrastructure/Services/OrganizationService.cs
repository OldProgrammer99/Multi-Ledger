using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Services;

/// <summary>Settings of the current organization. Only ever reads or changes the caller's own tenant.</summary>
public sealed class OrganizationService(AppDbContext db, TenantContext tenantContext)
{
    public async Task<OrganizationSettingsDto> GetSettingsAsync(CancellationToken ct = default) =>
        ToDto(await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantContext.RequireTenantId(), ct));

    public async Task<OrganizationSettingsDto> UpdateSettingsAsync(UpdateOrganizationSettingsRequest req, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(req.CheckPaperColor))
            throw new DomainException($"Check paper color must be one of: {string.Join(", ", Enum.GetNames<CheckPaperColor>())}.");
        var tenant = await db.Tenants.SingleAsync(t => t.Id == tenantContext.RequireTenantId(), ct);
        tenant.CheckPaperColor = req.CheckPaperColor;
        await db.SaveChangesAsync(ct);
        return ToDto(tenant);
    }

    private static OrganizationSettingsDto ToDto(Tenant t) => new(t.Name, t.Slug, t.CheckPaperColor);
}
