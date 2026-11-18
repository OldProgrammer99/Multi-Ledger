using MultiLedger.Domain.Common;

namespace MultiLedger.Infrastructure.Tenancy;

/// <summary>The tenant (customer organization) and user the current unit of work runs as.</summary>
public interface ITenantContext
{
    Guid? TenantId { get; }
    Guid? UserId { get; }
}

/// <summary>
/// Scoped (per-request) tenant context. In the API it is populated exclusively from the
/// validated JWT, never from request bodies, headers or query strings. Once set for a scope
/// it cannot be switched to a different tenant.
/// </summary>
public sealed class TenantContext : ITenantContext
{
    public Guid? TenantId { get; private set; }
    public Guid? UserId { get; private set; }

    public void SetTenant(Guid tenantId, Guid? userId = null)
    {
        if (tenantId == Guid.Empty) throw new TenantAccessViolationException("Tenant id cannot be empty.");
        if (TenantId.HasValue && TenantId.Value != tenantId)
            throw new TenantAccessViolationException("The tenant context for this request is already set to a different tenant.");
        TenantId = tenantId;
        UserId = userId ?? UserId;
    }

    public Guid RequireTenantId() =>
        TenantId ?? throw new TenantAccessViolationException("No tenant context has been established.");
}
