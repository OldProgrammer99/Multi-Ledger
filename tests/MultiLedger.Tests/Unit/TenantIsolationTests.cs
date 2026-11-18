using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Domain.Sales;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Security;
using MultiLedger.Infrastructure.Services;
using MultiLedger.Infrastructure.Tenancy;
using MultiLedger.Tests.TestSupport;

namespace MultiLedger.Tests.Unit;

/// <summary>
/// Proves that one customer (tenant) can never read, change, delete or reference another
/// customer's data, through either the service layer or the DbContext directly.
/// </summary>
public sealed class TenantIsolationTests : IAsyncLifetime, IDisposable
{
    private readonly TestDatabase _db = new();
    private TenantSession _a = null!;
    private TenantSession _b = null!;

    public async Task InitializeAsync()
    {
        _a = await _db.CreateTenantAsync("alpha");
        _b = await _db.CreateTenantAsync("bravo");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _a.Dispose();
        _b.Dispose();
        _db.Dispose();
    }

    [Fact]
    public async Task Queries_only_return_the_current_tenants_rows()
    {
        await _a.AddClientAsync("Alpha Client");
        await _b.AddClientAsync("Bravo Client");

        var aClients = await _a.Clients.ListAsync();
        var bClients = await _b.Clients.ListAsync();

        Assert.Equal("Alpha Client", Assert.Single(aClients).Name);
        Assert.Equal("Bravo Client", Assert.Single(bClients).Name);
        Assert.All(await _a.Db.Users.ToListAsync(), u => Assert.Equal(_a.TenantId, u.TenantId));
        Assert.All(await _a.Db.Accounts.ToListAsync(), acc => Assert.Equal(_a.TenantId, acc.TenantId));
    }

    [Fact]
    public async Task Without_a_tenant_context_nothing_is_visible_and_nothing_can_be_saved()
    {
        await _a.AddClientAsync();
        var (_, anon) = _db.Anonymous();
        await using (anon)
        {
            Assert.Empty(await anon.Clients.ToListAsync());
            Assert.Empty(await anon.Users.ToListAsync());
            Assert.Empty(await anon.Accounts.ToListAsync());

            anon.Clients.Add(new Client { Name = "Orphan" });
            await Assert.ThrowsAsync<TenantAccessViolationException>(() => anon.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Fetching_another_tenants_record_by_id_returns_not_found()
    {
        var client = await _a.AddClientAsync();
        var invoice = await _a.AddInvoiceAsync(client.Id);

        await Assert.ThrowsAsync<NotFoundException>(() => _b.Clients.GetAsync(client.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Invoices.GetAsync(invoice.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Clients.UpdateAsync(client.Id, new UpsertClientRequest("Hacked", null, null, null)));
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Clients.DeleteAsync(client.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Invoices.IssueAsync(invoice.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Invoices.VoidAsync(invoice.Id));

        Assert.Equal("Acme Corp", (await _a.Clients.GetAsync(client.Id)).Name);
    }

    [Fact]
    public async Task Modifying_another_tenants_entity_through_the_context_is_blocked()
    {
        var client = await _a.AddClientAsync();
        var entity = await _a.Db.Clients.AsNoTracking().SingleAsync(c => c.Id == client.Id);

        entity.Name = "Hacked";
        _b.Db.Clients.Update(entity);
        await Assert.ThrowsAsync<TenantAccessViolationException>(() => _b.Db.SaveChangesAsync());
        _b.Db.ChangeTracker.Clear();

        _b.Db.Clients.Remove(entity);
        await Assert.ThrowsAsync<TenantAccessViolationException>(() => _b.Db.SaveChangesAsync());
        _b.Db.ChangeTracker.Clear();

        Assert.Equal("Acme Corp", (await _a.Clients.GetAsync(client.Id)).Name);
    }

    [Fact]
    public async Task Inserting_a_row_for_another_tenant_is_blocked()
    {
        _b.Db.Clients.Add(new Client { TenantId = _a.TenantId, Name = "Planted" });
        await Assert.ThrowsAsync<TenantAccessViolationException>(() => _b.Db.SaveChangesAsync());
        _b.Db.ChangeTracker.Clear();
        Assert.Empty(await _a.Clients.ListAsync());
    }

    [Fact]
    public async Task Moving_a_row_to_another_tenant_is_blocked()
    {
        var client = await _a.AddClientAsync();
        var entity = await _a.Db.Clients.SingleAsync(c => c.Id == client.Id);
        entity.TenantId = _b.TenantId;
        await Assert.ThrowsAsync<TenantAccessViolationException>(() => _a.Db.SaveChangesAsync());
    }

    [Fact]
    public async Task New_rows_are_stamped_with_the_current_tenant()
    {
        var client = await _a.AddClientAsync();
        var raw = await _a.Db.Clients.IgnoreQueryFilters().SingleAsync(c => c.Id == client.Id);
        Assert.Equal(_a.TenantId, raw.TenantId);
    }

    [Fact]
    public async Task Documents_cannot_reference_another_tenants_client()
    {
        var foreignClient = await _a.AddClientAsync();
        await Assert.ThrowsAsync<NotFoundException>(() => _b.AddInvoiceAsync(foreignClient.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Estimates.CreateAsync(new UpsertEstimateRequest(
            foreignClient.Id, _db.Today, null, null, 0, [new LineItemInput("x", 1, 1)])));

        var ownClient = await _b.AddClientAsync();
        var invoice = await _b.AddInvoiceAsync(ownClient.Id);
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Invoices.UpdateAsync(invoice.Id,
            new UpsertInvoiceRequest(foreignClient.Id, _db.Today, _db.Today, null, 0, [new LineItemInput("x", 1, 1)])));
    }

    [Fact]
    public async Task Journal_entries_cannot_post_to_another_tenants_accounts()
    {
        var foreignCash = await _a.AccountIdAsync("1000");
        var ownRevenue = await _b.AccountIdAsync("4000");
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Journal.CreateDraftAsync(new UpsertJournalEntryRequest(
            _db.Today, "Sneaky", [new JournalLineInput(foreignCash, 10, 0, null), new JournalLineInput(ownRevenue, 0, 10, null)])));
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Ledger.GetAccountLedgerAsync(foreignCash, null, null));
    }

    [Fact]
    public async Task Payments_cannot_be_applied_to_another_tenants_invoice()
    {
        var invoice = await _a.AddIssuedInvoiceAsync();
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Payments.RecordAsync(
            new RecordPaymentRequest(invoice.Id, _db.Today, 10, PaymentMethod.Cash, null, null)));
        Assert.Equal(0, (await _a.Invoices.GetAsync(invoice.Id)).AmountPaid);
    }

    [Fact]
    public async Task Purchasing_records_cannot_cross_tenants()
    {
        var aVendor = await _a.AddVendorAsync("Alpha Vendor");
        var aClient = await _a.AddClientAsync();
        var aEstimate = await _a.AddEstimateAsync(aClient.Id);
        var aPo = await _a.AddPurchaseOrderAsync(aVendor.Id);
        var bAccount = await _b.AccountIdAsync("5000");

        Assert.Empty(await _b.Vendors.ListAsync(includeInactive: true));
        Assert.Empty(await _b.PurchaseOrders.ListAsync());
        await Assert.ThrowsAsync<NotFoundException>(() => _b.PurchaseOrders.GetAsync(aPo.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => _b.PurchaseOrders.CancelAsync(aPo.Id));

        // B cannot reference A's vendor, estimate or account on its own PO.
        await Assert.ThrowsAsync<NotFoundException>(() => _b.PurchaseOrders.CreateAsync(new UpsertPurchaseOrderRequest(
            aVendor.Id, null, bAccount, _db.Today, null, null, 0, [new LineItemInput("x", 1, 1)])));
        var bVendor = await _b.AddVendorAsync();
        await Assert.ThrowsAsync<NotFoundException>(() => _b.PurchaseOrders.CreateAsync(new UpsertPurchaseOrderRequest(
            bVendor.Id, aEstimate.Id, bAccount, _db.Today, null, null, 0, [new LineItemInput("x", 1, 1)])));
        var aAccount = await _a.AccountIdAsync("5000");
        await Assert.ThrowsAsync<NotFoundException>(() => _b.PurchaseOrders.CreateAsync(new UpsertPurchaseOrderRequest(
            bVendor.Id, null, aAccount, _db.Today, null, null, 0, [new LineItemInput("x", 1, 1)])));

        // B cannot pay A's PO, pay A's vendor, or link B's payment to A's documents.
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Payments.RecordAsync(new RecordPaymentRequest(
            null, _db.Today, 10m, PaymentMethod.Cash, null, null, PaymentDirection.Outgoing, aPo.Id)));
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Payments.RecordAsync(new RecordPaymentRequest(
            null, _db.Today, 10m, PaymentMethod.Cash, null, null, PaymentDirection.Outgoing, null, null, aVendor.Id, bAccount)));
        var bPayment = await _b.Payments.RecordAsync(new RecordPaymentRequest(
            null, _db.Today, 10m, PaymentMethod.Cash, null, null, PaymentDirection.Outgoing, null, null, null, bAccount));
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Payments.LinkAsync(bPayment.Id, new LinkPaymentRequest(null, aPo.Id)));
        await Assert.ThrowsAsync<NotFoundException>(() => _a.Payments.LinkAsync(bPayment.Id, new LinkPaymentRequest(null, aPo.Id)));

        // B cannot link an invoice to A's estimate.
        var bClient = await _b.AddClientAsync();
        await Assert.ThrowsAsync<NotFoundException>(() => _b.Invoices.CreateAsync(new UpsertInvoiceRequest(
            bClient.Id, _db.Today, _db.Today, null, 0, [new LineItemInput("x", 1, 1)], aEstimate.Id)));

        Assert.Equal(PurchaseOrderStatus.Issued, (await _a.PurchaseOrders.GetAsync(aPo.Id)).Status);
    }

    [Fact]
    public async Task Ledger_and_reports_contain_only_the_current_tenants_postings()
    {
        await _a.AddIssuedInvoiceAsync(unitPrice: 1000m, taxRate: 0);
        var bTrial = await _b.Ledger.GetTrialBalanceAsync(null);
        var bDash = await _b.Ledger.GetDashboardAsync();
        Assert.Empty(bTrial.Rows);
        Assert.Equal(0, bDash.AccountsReceivable);
        Assert.Empty(await _b.Journal.ListAsync());

        var aTrial = await _a.Ledger.GetTrialBalanceAsync(null);
        Assert.Equal(1000m, aTrial.TotalDebit);
    }

    [Fact]
    public async Task Exports_contain_only_the_current_tenants_data()
    {
        await _a.AddClientAsync("Alpha Secret Client");
        await _a.AddIssuedInvoiceAsync();
        await _b.AddClientAsync("Bravo Client");

        var csv = Encoding.UTF8.GetString((await _b.Exports.ExportAsync("clients", null, null)).Content);
        Assert.Contains("Bravo Client", csv);
        Assert.DoesNotContain("Alpha", csv);

        var zip = await _b.Exports.ExportAsync("all", null, null);
        using var archive = new ZipArchive(new MemoryStream(zip.Content));
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var text = await reader.ReadToEndAsync();
            Assert.DoesNotContain("Alpha", text);
            Assert.DoesNotContain("alpha", text);
        }
        Assert.Contains(archive.Entries, e => e.Name == "manifest.json");
    }

    [Fact]
    public async Task Each_tenant_has_independent_numbering_codes_and_emails()
    {
        var a = await _a.AddIssuedInvoiceAsync();
        var b = await _b.AddIssuedInvoiceAsync();
        Assert.Equal(1, a.Number);
        Assert.Equal(1, b.Number);

        // The same user email can exist in two different organizations.
        await _a.Users.CreateAsync(new CreateUserRequest("shared@example.test", "Shared", TestDatabase.Password, UserRole.Viewer));
        await _b.Users.CreateAsync(new CreateUserRequest("shared@example.test", "Shared", TestDatabase.Password, UserRole.Viewer));
    }

    [Fact]
    public async Task Credentials_from_one_tenant_do_not_work_in_another()
    {
        var ctx = new TenantContext();
        await using var db = _db.NewContext(ctx);
        var auth = new AuthService(db, ctx, _db.Hasher, _db.Tokens, _db.Clock);
        await Assert.ThrowsAsync<AuthenticationFailedException>(() =>
            auth.LoginAsync(new LoginRequest("bravo", "admin@alpha.test", TestDatabase.Password)));
    }

    [Fact]
    public void Tenant_context_cannot_be_switched_once_established()
    {
        var ctx = new TenantContext();
        ctx.SetTenant(_a.TenantId);
        Assert.Throws<TenantAccessViolationException>(() => ctx.SetTenant(_b.TenantId));
        Assert.Throws<TenantAccessViolationException>(() => new TenantContext().SetTenant(Guid.Empty));
    }
}
