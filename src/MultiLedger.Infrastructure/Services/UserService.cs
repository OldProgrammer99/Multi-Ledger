using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Security;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Services;

/// <summary>Manages the 1-100 users of the current tenant.</summary>
public sealed class UserService(AppDbContext db, ITenantContext tenantContext, IPasswordHasher<User> hasher)
{
    public async Task<IReadOnlyList<UserDto>> ListAsync(CancellationToken ct = default) =>
        (await db.Users.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync(ct)).Select(u => u.ToDto()).ToList();

    public async Task<UserDto> CreateAsync(CreateUserRequest req, CancellationToken ct = default)
    {
        AuthService.ValidateEmail(req.Email);
        if (string.IsNullOrWhiteSpace(req.DisplayName)) throw new DomainException("Display name is required.");
        if (!Enum.IsDefined(req.Role)) throw new DomainException("Invalid role.");
        PasswordPolicy.Validate(req.Password);

        var count = await db.Users.CountAsync(ct);
        if (count >= Tenant.MaxUsers)
            throw new DomainException($"Your organization has reached the maximum of {Tenant.MaxUsers} users.");

        var email = User.NormalizeEmail(req.Email);
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            throw new DomainException("A user with that email already exists in your organization.");

        var user = new User { Email = email, DisplayName = req.DisplayName.Trim(), Role = req.Role };
        user.PasswordHash = hasher.HashPassword(user, req.Password);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return user.ToDto();
    }

    public async Task<UserDto> UpdateAsync(Guid id, UpdateUserRequest req, CancellationToken ct = default)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User", id);
        if (string.IsNullOrWhiteSpace(req.DisplayName)) throw new DomainException("Display name is required.");
        if (!Enum.IsDefined(req.Role)) throw new DomainException("Invalid role.");

        var losingAdmin = user.Role == UserRole.Admin && user.IsActive && (req.Role != UserRole.Admin || !req.IsActive);
        if (losingAdmin)
        {
            var otherAdmins = await db.Users.CountAsync(u => u.Id != id && u.Role == UserRole.Admin && u.IsActive, ct);
            if (otherAdmins == 0) throw new DomainException("Your organization must keep at least one active administrator.");
        }
        if (id == tenantContext.UserId && !req.IsActive) throw new DomainException("You cannot deactivate your own account.");

        user.DisplayName = req.DisplayName.Trim();
        user.Role = req.Role;
        user.IsActive = req.IsActive;
        await db.SaveChangesAsync(ct);
        return user.ToDto();
    }

    public async Task ResetPasswordAsync(Guid id, ResetPasswordRequest req, CancellationToken ct = default)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User", id);
        PasswordPolicy.Validate(req.NewPassword);
        user.PasswordHash = hasher.HashPassword(user, req.NewPassword);
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        await db.SaveChangesAsync(ct);
    }
}
