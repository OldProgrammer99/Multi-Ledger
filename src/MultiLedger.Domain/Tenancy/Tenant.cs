using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Tenancy;

/// <summary>A customer organization that subscribes to the accounting service.</summary>
public class Tenant : Entity
{
    public const int MaxUsers = 100;

    public string Name { get; set; } = string.Empty;

    /// <summary>Unique, URL-safe identifier users type at sign-in.</summary>
    public string Slug { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;
}
