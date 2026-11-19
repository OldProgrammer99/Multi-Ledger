using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Payments;
using MultiLedger.Infrastructure.Security;
using MultiLedger.Infrastructure.Reports;
using MultiLedger.Infrastructure.Services;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Tests.TestSupport;

public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// A real SQLite in-memory database shared by several tenant "sessions", so tests exercise the
/// actual query filters, constraints and SaveChanges isolation rules against a relational engine.
/// </summary>
public sealed class TestDatabase : IDisposable
{
    public const string Password = "Passw0rd!Secure";
    private readonly SqliteConnection _connection;
    public FixedTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
    public IPasswordHasher<User> Hasher { get; } = new PasswordHasher<User>();
    public IPaymentGateway Gateway { get; set; } = new SimulatedPaymentGateway();

    public TestDatabase()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        using var db = NewContext(new TenantContext());
        db.Database.EnsureCreated();
    }

    public DateOnly Today => DateOnly.FromDateTime(Clock.Now.UtcDateTime);

    public AppDbContext NewContext(ITenantContext tenant) => new(DbOptions, tenant);

    public DbContextOptions<AppDbContext> DbOptions => new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

    public ITokenService Tokens => new JwtTokenService(
        Options.Create(new JwtOptions { SigningKey = "unit-test-signing-key-0123456789abcdefghij" }), Clock);

    /// <summary>Registers a new tenant and returns a session authenticated as its administrator.</summary>
    public async Task<TenantSession> CreateTenantAsync(string slug)
    {
        var ctx = new TenantContext();
        await using (var db = NewContext(ctx))
        {
            var auth = new AuthService(db, ctx, Hasher, Tokens, Clock);
            var result = await auth.RegisterTenantAsync(new RegisterTenantRequest($"{slug} Inc", slug, $"admin@{slug}.test", "Admin", Password));
            return Session(result.Tenant.Id, result.User.Id);
        }
    }

    public TenantSession Session(Guid tenantId, Guid? userId = null)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, userId);
        return new TenantSession(this, ctx, NewContext(ctx));
    }

    /// <summary>A session with no tenant established (e.g. an unauthenticated request).</summary>
    public (TenantContext Context, AppDbContext Db) Anonymous()
    {
        var ctx = new TenantContext();
        return (ctx, NewContext(ctx));
    }

    public void Dispose() => _connection.Dispose();
}

/// <summary>Services wired up for one tenant, mirroring a single authenticated API request scope.</summary>
public sealed class TenantSession : IDisposable
{
    public TenantSession(TestDatabase database, TenantContext context, AppDbContext db)
    {
        Database = database;
        Context = context;
        Db = db;
        Journal = new JournalService(db, database.Clock);
        Accounts = new AccountService(db);
        Clients = new ClientService(db);
        Estimates = new EstimateService(db, database.Clock);
        Invoices = new InvoiceService(db, Journal);
        Payments = new PaymentService(db, Journal, database.Gateway, context);
        Ledger = new LedgerService(db, database.Clock);
        Exports = new ExportService(db, Ledger, context, database.Clock);
        Reports = new FinancialReportService(db, context, database.Clock);
        Employees = new EmployeeService(db, context, database.Clock);
        Timecards = new TimecardService(db);
        Payroll = new PayrollService(db, Journal, context);
        PayrollSettings = new PayrollSettingsService(db, context, database.Clock);
        W2s = new W2Service(db, context, database.Clock);
        PayStubs = new PayStubService(db, context);
        Users = new UserService(db, context, database.Hasher);
        Vendors = new VendorService(db);
        PurchaseOrders = new PurchaseOrderService(db);
    }

    public VendorService Vendors { get; }
    public PurchaseOrderService PurchaseOrders { get; }

    public Task<VendorDto> AddVendorAsync(string name = "Supply Co") =>
        Vendors.CreateAsync(new UpsertVendorRequest(name, "orders@supply.test", null, null));

    /// <summary>Creates a purchase order of 200.00 (no tax) charged to Cost of Goods Sold (5000).</summary>
    public async Task<PurchaseOrderDto> AddPurchaseOrderAsync(Guid? vendorId = null, Guid? estimateId = null, decimal amount = 200m, bool issue = true)
    {
        vendorId ??= (await AddVendorAsync()).Id;
        var po = await PurchaseOrders.CreateAsync(new UpsertPurchaseOrderRequest(vendorId.Value, estimateId, await AccountIdAsync("5000"),
            Database.Today, Database.Today.AddDays(7), null, 0, [new LineItemInput("Lumber", 1, amount)]));
        return issue ? await PurchaseOrders.IssueAsync(po.Id) : po;
    }

    public Task<EstimateDto> AddEstimateAsync(Guid clientId) =>
        Estimates.CreateAsync(new UpsertEstimateRequest(clientId, Database.Today, null, null, 0, [new LineItemInput("Job", 1, 1000)]));

    public TestDatabase Database { get; }
    public TenantContext Context { get; }
    public AppDbContext Db { get; }
    public Guid TenantId => Context.TenantId!.Value;
    public JournalService Journal { get; }
    public AccountService Accounts { get; }
    public ClientService Clients { get; }
    public EstimateService Estimates { get; }
    public InvoiceService Invoices { get; }
    public PaymentService Payments { get; }
    public LedgerService Ledger { get; }
    public ExportService Exports { get; }
    public FinancialReportService Reports { get; }
    public EmployeeService Employees { get; }
    public TimecardService Timecards { get; }
    public PayrollService Payroll { get; }
    public PayrollSettingsService PayrollSettings { get; }
    public W2Service W2s { get; }
    public PayStubService PayStubs { get; }
    public UserService Users { get; }

    public Task<ClientDto> AddClientAsync(string name = "Acme Corp") =>
        Clients.CreateAsync(new UpsertClientRequest(name, "billing@acme.test", null, null));

    /// <summary>Creates a draft invoice of 100.00 + 8.25% tax = 108.25.</summary>
    public async Task<InvoiceDto> AddInvoiceAsync(Guid clientId, decimal unitPrice = 100m, decimal taxRate = 8.25m) =>
        await Invoices.CreateAsync(new UpsertInvoiceRequest(clientId, Database.Today, Database.Today.AddDays(30), null, taxRate,
            [new LineItemInput("Consulting", 1, unitPrice)]));

    public async Task<InvoiceDto> AddIssuedInvoiceAsync(decimal unitPrice = 100m, decimal taxRate = 8.25m)
    {
        var client = await AddClientAsync();
        var invoice = await AddInvoiceAsync(client.Id, unitPrice, taxRate);
        return await Invoices.IssueAsync(invoice.Id);
    }

    public async Task<Guid> AccountIdAsync(string code) =>
        (await Db.Accounts.AsNoTracking().SingleAsync(a => a.Code == code)).Id;

    public void Dispose() => Db.Dispose();
}
