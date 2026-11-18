using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Sales;

/// <summary>A party the tenant bills (the tenant's own customer).</summary>
public class Client : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? BillingAddress { get; set; }
    public bool IsActive { get; set; } = true;
}
