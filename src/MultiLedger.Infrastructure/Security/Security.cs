using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Tenancy;

namespace MultiLedger.Infrastructure.Security;

/// <summary>Credentials were rejected (maps to HTTP 401). Message is intentionally generic.</summary>
public class AuthenticationFailedException(string message = "Invalid organization, email or password.") : Exception(message);

public static class AppClaims
{
    public const string TenantId = "tenant_id";
    public const string TenantSlug = "tenant_slug";
    public const string UserId = JwtRegisteredClaimNames.Sub;
    public const string Email = JwtRegisteredClaimNames.Email;
    public const string Name = "name";
    public const string Role = "role";
}

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public string Issuer { get; set; } = "MultiLedger";
    public string Audience { get; set; } = "MultiLedger";
    /// <summary>HMAC-SHA256 key; at least 32 bytes. Supply via environment variable Jwt__SigningKey in production.</summary>
    public string SigningKey { get; set; } = string.Empty;
    public int ExpiryMinutes { get; set; } = 480;

    public SymmetricSecurityKey GetKey()
    {
        var bytes = Encoding.UTF8.GetBytes(SigningKey ?? "");
        if (bytes.Length < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be configured and at least 32 bytes long.");
        return new SymmetricSecurityKey(bytes);
    }
}

public interface ITokenService
{
    (string Token, DateTime ExpiresUtc) CreateToken(User user, Tenant tenant);
}

public sealed class JwtTokenService(IOptions<JwtOptions> options, TimeProvider clock) : ITokenService
{
    public (string Token, DateTime ExpiresUtc) CreateToken(User user, Tenant tenant)
    {
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(o.ExpiryMinutes);
        var claims = new[]
        {
            new Claim(AppClaims.UserId, user.Id.ToString()),
            new Claim(AppClaims.TenantId, tenant.Id.ToString()),
            new Claim(AppClaims.TenantSlug, tenant.Slug),
            new Claim(AppClaims.Email, user.Email),
            new Claim(AppClaims.Name, user.DisplayName),
            new Claim(AppClaims.Role, user.Role.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
        };
        var token = new JwtSecurityToken(o.Issuer, o.Audience, claims, now, expires,
            new SigningCredentials(o.GetKey(), SecurityAlgorithms.HmacSha256));
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}

public static class PasswordPolicy
{
    public const int MinLength = 10;

    public static void Validate(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
            throw new DomainException($"Password must be at least {MinLength} characters.");
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
            throw new DomainException("Password must contain at least one letter and one digit.");
        if (password.Length > 128) throw new DomainException("Password cannot exceed 128 characters.");
    }
}
