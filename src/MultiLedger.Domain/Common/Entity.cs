namespace MultiLedger.Domain.Common;

/// <summary>Base type for every persisted entity.</summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Marker for data that belongs to exactly one tenant (customer organization).
/// The persistence layer automatically filters every query by the current tenant
/// and refuses to save rows that belong to a different tenant.
/// </summary>
public interface ITenantOwned
{
    Guid TenantId { get; set; }
}

public abstract class TenantEntity : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
}
