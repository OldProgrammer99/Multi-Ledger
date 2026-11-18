using System.Security.Claims;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Security;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Api.Infrastructure;

public static class Policies
{
    public const string CanWrite = "CanWrite";
    public const string Admin = "Admin";
}

/// <summary>
/// Establishes the tenant context from the validated JWT and re-validates the user against the
/// database on every request, so deactivated users, deactivated tenants and role changes take
/// effect immediately rather than when the token expires.
/// </summary>
public sealed class TenantResolutionMiddleware(RequestDelegate next, ILogger<TenantResolutionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext ctx, TenantContext tenantContext, AppDbContext db)
    {
        if (ctx.User.Identity?.IsAuthenticated == true)
        {
            if (!Guid.TryParse(ctx.User.FindFirstValue(AppClaims.TenantId), out var tenantId) ||
                !Guid.TryParse(ctx.User.FindFirstValue(AppClaims.UserId), out var userId))
            {
                await Reject(ctx);
                return;
            }

            tenantContext.SetTenant(tenantId, userId);

            var tenantActive = await db.Tenants.AsNoTracking().AnyAsync(t => t.Id == tenantId && t.IsActive, ctx.RequestAborted);
            var user = await db.Users.AsNoTracking()
                .Where(u => u.Id == userId && u.IsActive)
                .Select(u => new { u.Role })
                .SingleOrDefaultAsync(ctx.RequestAborted);

            if (!tenantActive || user is null)
            {
                logger.LogWarning("Rejected token for inactive or unknown user {UserId} in tenant {TenantId}", userId, tenantId);
                await Reject(ctx);
                return;
            }

            // Use the role from the database, not the (possibly stale) token.
            var dbRole = user.Role.ToString();
            if (ctx.User.FindFirstValue(AppClaims.Role) != dbRole)
            {
                var claims = ctx.User.Claims.Where(c => c.Type != AppClaims.Role).Append(new Claim(AppClaims.Role, dbRole));
                ctx.User = new ClaimsPrincipal(new ClaimsIdentity(claims, ctx.User.Identity.AuthenticationType, AppClaims.Name, AppClaims.Role));
            }
        }

        await next(ctx);
    }

    private static async Task Reject(HttpContext ctx)
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await ctx.Response.WriteAsJsonAsync(new ProblemDetails { Status = 401, Title = "Session is no longer valid. Please sign in again." });
    }
}

/// <summary>Maps domain and security exceptions to RFC 7807 problem responses without leaking internals.</summary>
public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger, IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception ex, CancellationToken ct)
    {
        var (status, title) = ex switch
        {
            DomainException => (400, ex.Message),
            NotFoundException => (404, ex.Message),
            AuthenticationFailedException => (401, ex.Message),
            RegistrationClosedException => (403, ex.Message),
            TenantAccessViolationException => (403, "Access denied."),
            DbUpdateConcurrencyException => (409, "The record was changed by another user. Reload and try again."),
            DbUpdateException => (409, "The change conflicts with existing data."),
            _ => (500, "An unexpected error occurred.")
        };

        if (ex is TenantAccessViolationException)
            logger.LogWarning(ex, "SECURITY: tenant access violation on {Method} {Path} by user {User}",
                ctx.Request.Method, ctx.Request.Path, ctx.User.FindFirstValue(AppClaims.UserId));
        else if (ex is RegistrationClosedException)
            logger.LogWarning("SECURITY: rejected organization registration from {RemoteIp}", ctx.Connection.RemoteIpAddress);
        else if (status == 500)
            logger.LogError(ex, "Unhandled exception on {Method} {Path}", ctx.Request.Method, ctx.Request.Path);

        ctx.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = ctx,
            Exception = ex,
            ProblemDetails = new ProblemDetails { Status = status, Title = title }
        });
    }
}

public static class SecurityHeadersExtensions
{
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        var h = ctx.Response.Headers;
        h["X-Content-Type-Options"] = "nosniff";
        h["X-Frame-Options"] = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        h["Content-Security-Policy"] =
            "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; " +
            "connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
        await next();
    });
}
