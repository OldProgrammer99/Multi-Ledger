using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Tenancy;

/// <summary>Background color of the safety paper shown when writing checks.</summary>
public enum CheckPaperColor
{
    Blue = 1,
    Green = 2
}

/// <summary>A customer organization that subscribes to the accounting service.</summary>
public class Tenant : Entity
{
    public const int MaxUsers = 100;

    public string Name { get; set; } = string.Empty;

    /// <summary>Unique, URL-safe identifier users type at sign-in.</summary>
    public string Slug { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    /// <summary>Safety-paper color used for the on-screen check when paying by check. Set by an administrator.</summary>
    public CheckPaperColor CheckPaperColor { get; set; } = CheckPaperColor.Blue;
}
