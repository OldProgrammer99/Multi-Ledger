using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Payments;
using MultiLedger.Infrastructure.Security;
using MultiLedger.Infrastructure.Reports;
using MultiLedger.Infrastructure.Services;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers persistence and application services.
    /// Configuration: Database:Provider = "Sqlite" (default) | "SqlServer"; ConnectionStrings:Default.
    /// </summary>
    public static IServiceCollection AddMultiLedgerInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        // Configuration is read lazily (when the DbContext is first resolved) so hosts and tests can override it.
        services.AddDbContext<AppDbContext>((sp, options) =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var provider = cfg["Database:Provider"] ?? "Sqlite";
            var connectionString = cfg.GetConnectionString("Default") ?? "Data Source=App_Data/multiledger.db";
            if (provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase))
                options.UseSqlServer(connectionString);
            else if (provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
                options.UseSqlite(connectionString);
            else
                throw new InvalidOperationException($"Unsupported Database:Provider '{provider}'. Use 'Sqlite' or 'SqlServer'.");
        });

        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        services.Configure<JwtOptions>(config.GetSection(JwtOptions.SectionName));
        services.Configure<RegistrationOptions>(config.GetSection(RegistrationOptions.SectionName));
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddSingleton<IPaymentGateway, SimulatedPaymentGateway>();

        services.AddScoped<AuthService>();
        services.AddScoped<UserService>();
        services.AddScoped<OrganizationService>();
        services.AddScoped<EmployeeService>();
        services.AddScoped<TimecardService>();
        services.AddScoped<PayrollService>();
        services.AddScoped<PayrollSettingsService>();
        services.AddScoped<W2Service>();
        services.AddScoped<PayStubService>();
        services.AddScoped<AccountService>();
        services.AddScoped<ClientService>();
        services.AddScoped<VendorService>();
        services.AddScoped<PurchaseOrderService>();
        services.AddScoped<EstimateService>();
        services.AddScoped<InvoiceService>();
        services.AddScoped<PaymentService>();
        services.AddScoped<JournalService>();
        services.AddScoped<LedgerService>();
        services.AddScoped<ExportService>();
        services.AddScoped<FinancialReportService>();
        return services;
    }

    /// <summary>Creates the database schema if it does not exist.</summary>
    public static async Task InitializeDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Database.IsSqlite())
        {
            var builder = new SqliteConnectionStringBuilder(db.Database.GetConnectionString());
            var dir = Path.GetDirectoryName(Path.GetFullPath(builder.DataSource));
            if (!string.IsNullOrEmpty(builder.DataSource) && builder.DataSource != ":memory:" && dir is not null)
                Directory.CreateDirectory(dir);
        }
        await db.Database.EnsureCreatedAsync(ct);
        await SchemaUpgrades.ApplyAsync(db, ct);
        await VerifySchemaAsync(db, ct);
    }

    /// <summary>
    /// EnsureCreated does not upgrade an existing database. Probe every mapped table/column so an outdated
    /// schema fails fast at startup with a clear message instead of failing on individual requests.
    /// </summary>
    private static async Task VerifySchemaAsync(AppDbContext db, CancellationToken ct)
    {
        var probe = typeof(DependencyInjection).GetMethod(nameof(ProbeAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        foreach (var type in db.Model.GetEntityTypes().Where(t => !t.IsOwned()).Select(t => t.ClrType))
        {
            try
            {
                await (Task)probe.MakeGenericMethod(type).Invoke(null, [db, ct])!;
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or Microsoft.Data.SqlClient.SqlException)
            {
                throw new InvalidOperationException(
                    $"The database schema is out of date (table for {type.Name}: {ex.Message}). EnsureCreated cannot upgrade an " +
                    "existing database: back it up and recreate it, or adopt EF Core migrations (see README).", ex);
            }
        }
    }

    private static Task ProbeAsync<T>(AppDbContext db, CancellationToken ct) where T : class =>
        db.Set<T>().IgnoreQueryFilters().AsNoTracking().Take(0).ToListAsync(ct);
}
