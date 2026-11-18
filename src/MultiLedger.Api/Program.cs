using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MultiLedger.Api.Infrastructure;
using MultiLedger.Infrastructure;
using MultiLedger.Infrastructure.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMultiLedgerInfrastructure(builder.Configuration);

// ---- Authentication: JWT bearer. The tenant is taken ONLY from the signed token. ----
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((o, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = jwt.GetKey(),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            NameClaimType = AppClaims.Name,
            RoleClaimType = AppClaims.Role,
            ClockSkew = TimeSpan.FromMinutes(1)
        };
    });

builder.Services.AddAuthorization(o =>
{
    o.AddPolicy(Policies.CanWrite, p => p.RequireRole("Admin", "Accountant"));
    o.AddPolicy(Policies.Admin, p => p.RequireRole("Admin"));
    // Every endpoint requires an authenticated user with a tenant unless explicitly [AllowAnonymous].
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim(AppClaims.TenantId).Build();
});

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = ctx.RequestServices.GetRequiredService<IConfiguration>().GetValue("RateLimiting:AuthPermitPerMinute", 20),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks();

var app = builder.Build();

// Fail fast if the JWT signing key is missing or too short.
app.Services.GetRequiredService<IOptions<JwtOptions>>().Value.GetKey();
await app.Services.InitializeDatabaseAsync();

// Maintenance command instead of the web server: seed-sample-data --org <organization-id> [--months 48] [--seed N]
if (args is ["seed-sample-data", ..])
{
    Environment.ExitCode = await SampleDataCommand.RunAsync(app.Services, args[1..]);
    return;
}

app.UseExceptionHandler();
app.UseSecurityHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    if (app.Configuration.GetValue("Security:UseHttpsRedirection", true)) app.UseHttpsRedirection();
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<TenantResolutionMiddleware>();
app.UseAuthorization();

if (app.Environment.IsDevelopment()) app.MapOpenApi().AllowAnonymous();
app.MapHealthChecks("/health").AllowAnonymous();
app.MapControllers();

// SPA fallback: serve index.html for client-side routes, but never for /api.
app.MapFallback(async ctx =>
{
    var index = app.Environment.WebRootPath is { } root ? Path.Combine(root, "index.html") : null;
    if (ctx.Request.Path.StartsWithSegments("/api") || index is null || !File.Exists(index))
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    ctx.Response.ContentType = "text/html; charset=utf-8";
    await ctx.Response.SendFileAsync(index);
}).AllowAnonymous();

app.Run();

public partial class Program;
