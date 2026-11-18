using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using MultiLedger.Api.Infrastructure;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Security;
using MultiLedger.Infrastructure.Services;

namespace MultiLedger.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(AuthService auth, IOptions<RegistrationOptions> registration) : ControllerBase
{
    /// <summary>
    /// Sign up a new customer organization and its first administrator. Requires the configured
    /// registration code unless Registration:Open is true (see <see cref="RegistrationOptions"/>).
    /// </summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterTenantRequest req, CancellationToken ct)
    {
        registration.Value.EnsureAllowed(req.RegistrationCode);
        return Ok(await auth.RegisterTenantAsync(req, ct));
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req, CancellationToken ct) =>
        Ok(await auth.LoginAsync(req, ct));

    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var (user, tenant) = await auth.GetCurrentAsync(ct);
        return Ok(new { user, tenant });
    }
}

[ApiController]
[Route("api/organization")]
public sealed class OrganizationController(OrganizationService organization) : ControllerBase
{
    /// <summary>The current organization's settings. Readable by every user (forms need them).</summary>
    [HttpGet("settings")]
    public async Task<ActionResult<OrganizationSettingsDto>> GetSettings(CancellationToken ct) => Ok(await organization.GetSettingsAsync(ct));

    [HttpPut("settings")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<ActionResult<OrganizationSettingsDto>> UpdateSettings(UpdateOrganizationSettingsRequest req, CancellationToken ct) =>
        Ok(await organization.UpdateSettingsAsync(req, ct));
}

[ApiController]
[Route("api/users")]
[Authorize(Policy = Policies.Admin)]
public sealed class UsersController(UserService users) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<UserDto>>> List(CancellationToken ct) => Ok(await users.ListAsync(ct));

    [HttpPost]
    public async Task<ActionResult<UserDto>> Create(CreateUserRequest req, CancellationToken ct) => Ok(await users.CreateAsync(req, ct));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<UserDto>> Update(Guid id, UpdateUserRequest req, CancellationToken ct) => Ok(await users.UpdateAsync(id, req, ct));

    [HttpPost("{id:guid}/reset-password")]
    public async Task<IActionResult> ResetPassword(Guid id, ResetPasswordRequest req, CancellationToken ct)
    {
        await users.ResetPasswordAsync(id, req, ct);
        return NoContent();
    }
}
