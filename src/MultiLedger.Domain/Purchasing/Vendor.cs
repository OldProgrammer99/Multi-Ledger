using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Purchasing;

/// <summary>A supplier the tenant buys from and pays.</summary>
public class Vendor : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public bool IsActive { get; set; } = true;
}
