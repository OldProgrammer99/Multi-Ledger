using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Payroll;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Services;
using MultiLedger.Infrastructure.Tenancy;
using MultiLedger.Tests.TestSupport;

namespace MultiLedger.Tests.Unit;

public sealed class OrganizationSettingsTests : IAsyncLifetime, IDisposable
{
    private readonly TestDatabase _db = new();
    private TenantSession _t = null!;

    public async Task InitializeAsync() => _t = await _db.CreateTenantAsync("acme");
    public Task DisposeAsync() => Task.CompletedTask;
    public void Dispose()
    {
        _t.Dispose();
        _db.Dispose();
    }

    private OrganizationService Service(TenantSession t) => new(t.Db, t.Context);

    [Fact]
    public async Task New_organizations_default_to_blue_check_paper()
    {
        var settings = await Service(_t).GetSettingsAsync();
        Assert.Equal(new OrganizationSettingsDto("acme Inc", "acme", CheckPaperColor.Blue), settings);
    }

    [Fact]
    public async Task Changing_check_paper_affects_only_the_current_organization()
    {
        using var other = await _db.CreateTenantAsync("globex");

        var updated = await Service(_t).UpdateSettingsAsync(new UpdateOrganizationSettingsRequest(CheckPaperColor.Green));

        Assert.Equal(CheckPaperColor.Green, updated.CheckPaperColor);
        using var fresh = _db.Session(_t.TenantId);
        Assert.Equal(CheckPaperColor.Green, (await Service(fresh).GetSettingsAsync()).CheckPaperColor);
        Assert.Equal(CheckPaperColor.Blue, (await Service(other).GetSettingsAsync()).CheckPaperColor);
    }

    [Fact]
    public async Task Rejects_undefined_check_paper_colors() =>
        await Assert.ThrowsAsync<DomainException>(() => Service(_t).UpdateSettingsAsync(new UpdateOrganizationSettingsRequest((CheckPaperColor)99)));

    [Fact]
    public async Task Requires_a_tenant()
    {
        var (ctx, db) = _db.Anonymous();
        await using var _ = db;
        await Assert.ThrowsAnyAsync<Exception>(() => new OrganizationService(db, ctx).GetSettingsAsync());
    }
}

/// <summary>
/// The live database was created before Tenants.CheckPaperColor existed. Startup must add the column
/// (keeping existing data) instead of refusing to start because the schema is out of date.
/// </summary>
public sealed class SchemaUpgradeTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"multiledger-upgrade-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" })
            try { File.Delete(f); } catch (IOException) { /* best effort */ }
    }

    private ServiceProvider Services()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Sqlite",
            ["ConnectionStrings:Default"] = $"Data Source={_path};Pooling=False",
            ["Jwt:SigningKey"] = "schema-upgrade-test-signing-key-0123456789",
        }).Build();
        return new ServiceCollection()
            .AddSingleton<IConfiguration>(config) // registered by the web host in the real app
            .AddMultiLedgerInfrastructure(config)
            .BuildServiceProvider();
    }

    /// <summary>
    /// Creates a database like the one on the live server before these upgrades: no CheckPaperColor column,
    /// no payroll tables, and one organization with a user.
    /// </summary>
    private async Task<Guid> CreatePreviousReleaseDatabaseAsync()
    {
        await using var sp = Services();
        await sp.InitializeDatabaseAsync();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenant = new Tenant { Name = "Existing Org", Slug = "existing" };
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetTenant(tenant.Id);
        db.Users.Add(new User { TenantId = tenant.Id, Email = "owner@existing.test", DisplayName = "Owner", PasswordHash = "x" });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Tenants\" DROP COLUMN \"CheckPaperColor\"");
        foreach (var drop in new[] { "DROP TABLE \"W2Forms\"", "DROP TABLE \"PayrollRunLines\"", "DROP TABLE \"OtherPayrollTaxes\"",
                     "DROP TABLE \"Timecards\"", "DROP TABLE \"PayrollRuns\"", "DROP TABLE \"Employees\"" })
            await db.Database.ExecuteSqlRawAsync(drop);
        foreach (var column in SchemaUpgrades.Columns.Where(c => c.Table == "Tenants" && c.Column != "CheckPaperColor"))
            await db.Database.ExecuteSqlRawAsync(DropColumn(column));
        return tenant.Id;
    }

    private static string DropColumn(SchemaUpgrades.AddColumn c) => "ALTER TABLE \"" + c.Table + "\" DROP COLUMN \"" + c.Column + "\"";

    /// <summary>
    /// The live database as of the payroll release: payroll tables exist without the withholding columns, and the
    /// withholding tables don't exist. One employee with a paid timecard.
    /// </summary>
    private async Task<(Guid TenantId, Guid EmployeeId)> CreatePayrollReleaseDatabaseAsync()
    {
        await using var sp = Services();
        await sp.InitializeDatabaseAsync();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenant = new Tenant { Name = "Live Org", Slug = "live" };
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetTenant(tenant.Id);
        var employee = new Employee();
        employee.Set("Pat Foreman", null, "Foreman", 40, 65, new DateOnly(2024, 1, 1), true);
        db.Employees.Add(employee);
        await db.SaveChangesAsync();
        foreach (var drop in new[] { "DROP TABLE \"W2Forms\"", "DROP TABLE \"PayrollRunLines\"", "DROP TABLE \"OtherPayrollTaxes\"" })
            await db.Database.ExecuteSqlRawAsync(drop);
        foreach (var column in SchemaUpgrades.Columns.Where(c => c.Column != "CheckPaperColor"))
            await db.Database.ExecuteSqlRawAsync(DropColumn(column));
        return (tenant.Id, employee.Id);
    }

    [Fact]
    public async Task Startup_adds_missing_columns_and_tables_and_keeps_existing_data()
    {
        var tenantId = await CreatePreviousReleaseDatabaseAsync();

        await using var sp = Services();
        await sp.InitializeDatabaseAsync(); // would throw "schema is out of date" without the upgrade

        using var scope = sp.CreateScope();
        var tenantContext = scope.ServiceProvider.GetRequiredService<TenantContext>();
        tenantContext.SetTenant(tenantId);
        var settings = await scope.ServiceProvider.GetRequiredService<OrganizationService>().GetSettingsAsync();
        Assert.Equal(new OrganizationSettingsDto("Existing Org", "existing", CheckPaperColor.Blue), settings);
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.CountAsync());

        // The new payroll tables work, including their foreign keys and indexes.
        var employee = await scope.ServiceProvider.GetRequiredService<EmployeeService>()
            .CreateAsync(new UpsertEmployeeRequest("Pat", null, "Foreman", 40, 65, new DateOnly(2026, 1, 1)));
        var card = await scope.ServiceProvider.GetRequiredService<TimecardService>()
            .CreateAsync(new UpsertTimecardRequest(employee.Id, new DateOnly(2026, 2, 2), 8, false, null, "Shop"));
        Assert.Equal(320m, card.Cost);
    }

    [Fact]
    public void Finds_create_statements_in_a_sql_server_script()
    {
        const string script = """
            CREATE TABLE [Employees] (
                [Id] uniqueidentifier NOT NULL,
                CONSTRAINT [PK_Employees] PRIMARY KEY ([Id])
            );
            GO

            CREATE TABLE [Invoices] ([Id] uniqueidentifier NOT NULL);
            GO

            CREATE INDEX [IX_Employees_TenantId] ON [Employees] ([TenantId]);
            GO

            CREATE UNIQUE INDEX [IX_Invoices_Number] ON [Invoices] ([Number]) WHERE [Number] IS NOT NULL;
            GO
            """;

        var statements = SchemaUpgrades.CreateStatementsFor(script, ["Employees"]).ToList();

        Assert.Equal(2, statements.Count);
        Assert.StartsWith("CREATE TABLE [Employees]", statements[0]);
        Assert.StartsWith("CREATE INDEX [IX_Employees_TenantId] ON [Employees]", statements[1]);
    }

    [Fact]
    public async Task Startup_upgrades_the_payroll_release_database_and_keeps_employees()
    {
        var (tenantId, employeeId) = await CreatePayrollReleaseDatabaseAsync();

        await using var sp = Services();
        await sp.InitializeDatabaseAsync();

        using var scope = sp.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetTenant(tenantId);
        var employees = await scope.ServiceProvider.GetRequiredService<EmployeeService>().ListAsync();
        var pat = Assert.Single(employees);
        Assert.Equal((employeeId, "Pat Foreman"), (pat.Id, pat.Name));
        Assert.Equal((W4Version.Form2020OrLater, FederalFilingStatus.Single, DeferralType.None), (pat.Tax.W4Version, pat.Tax.FederalFilingStatus, pat.Tax.RetirementDeferralType));
        var settings = await scope.ServiceProvider.GetRequiredService<PayrollSettingsService>().GetAsync();
        Assert.Equal((26, StateTaxMethod.Oregon, 1), (settings.PayPeriodsPerYear, settings.StateTaxMethod, settings.MatchGroups));
    }

    [Fact]
    public async Task Upgrades_are_idempotent_and_skip_new_databases()
    {
        await CreatePreviousReleaseDatabaseAsync();
        await using var sp = Services();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var added = await SchemaUpgrades.ApplyAsync(db);
        Assert.Equal(["Employees", "PayrollRuns", "Timecards", "OtherPayrollTaxes", "PayrollRunLines", "W2Forms"], added.Take(6));
        Assert.Equal(SchemaUpgrades.Columns.Where(c => c.Table == "Tenants").Select(c => $"{c.Table}.{c.Column}"), added.Skip(6));
        Assert.Empty(await SchemaUpgrades.ApplyAsync(db));
    }
}
