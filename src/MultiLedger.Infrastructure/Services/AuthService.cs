using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Security;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Services;

public sealed partial class AuthService(
    AppDbContext db,
    TenantContext tenantContext,
    IPasswordHasher<User> hasher,
    ITokenService tokens,
    TimeProvider clock)
{
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{1,38}[a-z0-9])$")]
    private static partial Regex SlugRegex();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();

    public static void ValidateEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 256 || !EmailRegex().IsMatch(email.Trim()))
            throw new DomainException("A valid email address is required.");
    }

    /// <summary>Creates a new tenant (customer organization), its first administrator and a default chart of accounts.</summary>
    public async Task<AuthResponse> RegisterTenantAsync(RegisterTenantRequest req, CancellationToken ct = default)
    {
        var slug = (req.Slug ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(req.OrganizationName) || req.OrganizationName.Length > 200)
            throw new DomainException("Organization name is required (max 200 characters).");
        if (!SlugRegex().IsMatch(slug))
            throw new DomainException("Organization ID must be 3-40 characters: lowercase letters, digits and hyphens.");
        ValidateEmail(req.AdminEmail);
        if (string.IsNullOrWhiteSpace(req.AdminName)) throw new DomainException("Administrator name is required.");
        PasswordPolicy.Validate(req.Password);

        if (await db.Tenants.AnyAsync(t => t.Slug == slug, ct))
            throw new DomainException("That organization ID is already taken.");

        var tenant = new Tenant { Name = req.OrganizationName.Trim(), Slug = slug };
        db.Tenants.Add(tenant);
        tenantContext.SetTenant(tenant.Id);

        var admin = new User
        {
            TenantId = tenant.Id,
            Email = User.NormalizeEmail(req.AdminEmail),
            DisplayName = req.AdminName.Trim(),
            Role = UserRole.Admin,
            LastLoginUtc = clock.GetUtcNow().UtcDateTime
        };
        admin.PasswordHash = hasher.HashPassword(admin, req.Password);
        db.Users.Add(admin);

        foreach (var account in DefaultChartOfAccounts.Create())
        {
            account.TenantId = tenant.Id;
            db.Accounts.Add(account);
        }

        await db.SaveChangesAsync(ct);
        return Issue(admin, tenant);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest req, CancellationToken ct = default)
    {
        var slug = (req.TenantSlug ?? "").Trim().ToLowerInvariant();
        var tenant = await db.Tenants.SingleOrDefaultAsync(t => t.Slug == slug && t.IsActive, ct)
            ?? throw new AuthenticationFailedException();

        // Scope all subsequent queries to this tenant only.
        tenantContext.SetTenant(tenant.Id);

        var email = User.NormalizeEmail(req.Email ?? "");
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, ct)
            ?? throw new AuthenticationFailedException();

        var now = clock.GetUtcNow().UtcDateTime;
        if (!user.IsActive) throw new AuthenticationFailedException();
        if (user.IsLockedOut(now))
            throw new AuthenticationFailedException("Account temporarily locked due to repeated failed sign-in attempts.");

        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password ?? "");
        if (result == PasswordVerificationResult.Failed)
        {
            user.FailedLoginCount++;
            if (user.FailedLoginCount >= MaxFailedLogins)
            {
                user.LockoutEndUtc = now.Add(LockoutDuration);
                user.FailedLoginCount = 0;
            }
            await db.SaveChangesAsync(ct);
            throw new AuthenticationFailedException();
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = hasher.HashPassword(user, req.Password!);
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        user.LastLoginUtc = now;
        await db.SaveChangesAsync(ct);

        tenantContext.SetTenant(tenant.Id, user.Id);
        return Issue(user, tenant);
    }

    public async Task<(UserDto User, TenantDto Tenant)> GetCurrentAsync(CancellationToken ct = default)
    {
        var tenantId = tenantContext.RequireTenantId();
        var userId = tenantContext.UserId ?? throw new AuthenticationFailedException();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, ct) ?? throw new AuthenticationFailedException();
        var tenant = await db.Tenants.SingleAsync(t => t.Id == tenantId, ct);
        return (user.ToDto(), tenant.ToDto());
    }

    private AuthResponse Issue(User user, Tenant tenant)
    {
        var (token, expires) = tokens.CreateToken(user, tenant);
        return new AuthResponse(token, expires, user.ToDto(), tenant.ToDto());
    }
}
