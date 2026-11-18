using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Tenancy;

public enum UserRole
{
    /// <summary>Full access including user management.</summary>
    Admin = 1,
    /// <summary>Can create and post accounting transactions.</summary>
    Accountant = 2,
    /// <summary>Read-only access.</summary>
    Viewer = 3
}

public class User : TenantEntity
{
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; } = UserRole.Viewer;
    public bool IsActive { get; set; } = true;
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEndUtc { get; set; }
    public DateTime? LastLoginUtc { get; set; }

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public bool IsLockedOut(DateTime nowUtc) => LockoutEndUtc.HasValue && LockoutEndUtc.Value > nowUtc;
}
