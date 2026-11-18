using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Sales;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Security;
using MultiLedger.Infrastructure.Services;
using MultiLedger.Infrastructure.Tenancy;
using MultiLedger.Tests.TestSupport;

namespace MultiLedger.Tests.Unit;

public sealed class AccountingServiceTests : IAsyncLifetime, IDisposable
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

    private async Task<decimal> BalanceAsync(string code) =>
        (await _t.Ledger.GetAccountLedgerAsync(await _t.AccountIdAsync(code), null, null)).ClosingBalance;

    // ---------- Registration ----------

    [Fact]
    public async Task Registration_creates_admin_and_default_chart_of_accounts()
    {
        var accounts = await _t.Accounts.ListAsync();
        var users = await _t.Users.ListAsync();
        Assert.Equal(DefaultChartOfAccounts.Create().Count, accounts.Count);
        Assert.Equal(UserRole.Admin, Assert.Single(users).Role);
    }

    [Fact]
    public async Task Registration_rejects_duplicate_or_invalid_slugs()
    {
        await Assert.ThrowsAsync<DomainException>(() => _db.CreateTenantAsync("acme"));
        await Assert.ThrowsAsync<DomainException>(() => _db.CreateTenantAsync("Bad Slug!"));
        await Assert.ThrowsAsync<DomainException>(() => _db.CreateTenantAsync("ab"));
    }

    // ---------- Invoicing ----------

    [Fact]
    public async Task Issuing_an_invoice_posts_a_balanced_receivable_entry()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();

        Assert.Equal(InvoiceStatus.Issued, invoice.Status);
        Assert.Equal(108.25m, invoice.Total);
        var je = await _t.Journal.GetAsync(invoice.JournalEntryId!.Value);
        Assert.Equal(JournalStatus.Posted, je.Status);
        Assert.Equal(JournalSource.Invoice, je.Source);
        Assert.Equal(108.25m, je.TotalDebits);
        Assert.Equal(108.25m, je.TotalCredits);
        Assert.Equal(108.25m, await BalanceAsync("1100"));
        Assert.Equal(100m, await BalanceAsync("4000"));
        Assert.Equal(8.25m, await BalanceAsync("2200"));
    }

    [Fact]
    public async Task Invoice_without_tax_posts_no_tax_line()
    {
        var invoice = await _t.AddIssuedInvoiceAsync(taxRate: 0);
        var je = await _t.Journal.GetAsync(invoice.JournalEntryId!.Value);
        Assert.Equal(2, je.Lines.Count);
    }

    [Fact]
    public async Task Draft_invoice_can_be_edited_but_issued_invoice_cannot()
    {
        var client = await _t.AddClientAsync();
        var draft = await _t.AddInvoiceAsync(client.Id);
        var updated = await _t.Invoices.UpdateAsync(draft.Id, new UpsertInvoiceRequest(client.Id, _db.Today, _db.Today.AddDays(15), "Rush", 0,
            [new LineItemInput("A", 2, 25), new LineItemInput("B", 1, 50)]));
        Assert.Equal(100m, updated.Total);
        Assert.Equal(2, updated.Lines.Count);

        await _t.Invoices.IssueAsync(draft.Id);
        await Assert.ThrowsAsync<DomainException>(() => _t.Invoices.UpdateAsync(draft.Id, new UpsertInvoiceRequest(client.Id, _db.Today, _db.Today, null, 0,
            [new LineItemInput("A", 1, 1)])));
        await Assert.ThrowsAsync<DomainException>(() => _t.Invoices.IssueAsync(draft.Id));
        await Assert.ThrowsAsync<DomainException>(() => _t.Invoices.DeleteAsync(draft.Id));
    }

    [Fact]
    public async Task Invoice_numbers_increase_sequentially()
    {
        var client = await _t.AddClientAsync();
        var first = await _t.AddInvoiceAsync(client.Id);
        var second = await _t.AddInvoiceAsync(client.Id);
        Assert.Equal(first.Number + 1, second.Number);
    }

    [Fact]
    public async Task Voiding_an_issued_invoice_reverses_its_journal_entry()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();
        var voided = await _t.Invoices.VoidAsync(invoice.Id);

        Assert.Equal(InvoiceStatus.Void, voided.Status);
        Assert.Equal(0m, await BalanceAsync("1100"));
        Assert.Equal(0m, await BalanceAsync("4000"));
        var original = await _t.Journal.GetAsync(invoice.JournalEntryId!.Value);
        Assert.NotNull(original.ReversedById);
        Assert.True((await _t.Ledger.GetTrialBalanceAsync(null)).IsBalanced);
    }

    // ---------- Payments ----------

    [Fact]
    public async Task Partial_then_full_payment_settles_invoice_and_moves_receivable_to_cash()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();

        var p1 = await _t.Payments.RecordAsync(new RecordPaymentRequest(invoice.Id, _db.Today, 50m, PaymentMethod.Check, "CHK-1001", null));
        Assert.Equal(PaymentStatus.Succeeded, p1.Status);
        Assert.Equal(InvoiceStatus.PartiallyPaid, (await _t.Invoices.GetAsync(invoice.Id)).Status);

        await _t.Payments.RecordAsync(new RecordPaymentRequest(invoice.Id, _db.Today, 58.25m, PaymentMethod.BankTransfer, null, null));
        var paid = await _t.Invoices.GetAsync(invoice.Id);

        Assert.Equal(InvoiceStatus.Paid, paid.Status);
        Assert.Equal(0m, paid.BalanceDue);
        Assert.Equal(0m, await BalanceAsync("1100"));
        Assert.Equal(108.25m, await BalanceAsync("1000"));
        Assert.Equal(2, (await _t.Payments.ListAsync(invoice.Id)).Count);

        var tb = await _t.Ledger.GetTrialBalanceAsync(null);
        Assert.True(tb.IsBalanced);
        Assert.Equal(108.25m, tb.TotalDebit);
    }

    [Fact]
    public async Task Overpayment_is_rejected_and_nothing_is_posted()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();
        await Assert.ThrowsAsync<DomainException>(() =>
            _t.Payments.RecordAsync(new RecordPaymentRequest(invoice.Id, _db.Today, 108.26m, PaymentMethod.Cash, null, null)));
        Assert.Equal(0m, await BalanceAsync("1000"));
        Assert.Empty(await _t.Payments.ListAsync());
    }

    [Fact]
    public async Task Payment_on_draft_invoice_is_rejected()
    {
        var client = await _t.AddClientAsync();
        var draft = await _t.AddInvoiceAsync(client.Id);
        await Assert.ThrowsAsync<DomainException>(() =>
            _t.Payments.RecordAsync(new RecordPaymentRequest(draft.Id, _db.Today, 10m, PaymentMethod.Cash, null, null)));
    }

    [Fact]
    public async Task Card_payment_is_charged_through_the_gateway()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();
        var payment = await _t.Payments.RecordAsync(new RecordPaymentRequest(invoice.Id, _db.Today, 108.25m, PaymentMethod.Card, null, "tok_visa"));
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.StartsWith("sim_", payment.GatewayTransactionId);
        Assert.Equal(InvoiceStatus.Paid, (await _t.Invoices.GetAsync(invoice.Id)).Status);
    }

    [Fact]
    public async Task Declined_card_is_recorded_as_failed_and_does_not_touch_the_ledger()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();
        var payment = await _t.Payments.RecordAsync(new RecordPaymentRequest(invoice.Id, _db.Today, 50m, PaymentMethod.Card, null, "tok_decline"));

        Assert.Equal(PaymentStatus.Failed, payment.Status);
        Assert.Contains("declined", payment.FailureReason);
        Assert.Null(payment.JournalEntryId);
        Assert.Equal(108.25m, (await _t.Invoices.GetAsync(invoice.Id)).BalanceDue);
        Assert.Equal(0m, await BalanceAsync("1000"));
    }

    [Fact]
    public async Task Card_payment_requires_a_token()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();
        await Assert.ThrowsAsync<DomainException>(() =>
            _t.Payments.RecordAsync(new RecordPaymentRequest(invoice.Id, _db.Today, 10m, PaymentMethod.Card, null, null)));
    }

    [Fact]
    public async Task Paid_invoice_cannot_be_voided()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();
        await _t.Payments.RecordAsync(new RecordPaymentRequest(invoice.Id, _db.Today, 10m, PaymentMethod.Cash, null, null));
        await Assert.ThrowsAsync<DomainException>(() => _t.Invoices.VoidAsync(invoice.Id));
    }

    // ---------- Estimates ----------

    [Fact]
    public async Task Estimate_converts_to_a_draft_invoice_with_identical_lines()
    {
        var client = await _t.AddClientAsync();
        var estimate = await _t.Estimates.CreateAsync(new UpsertEstimateRequest(client.Id, _db.Today, _db.Today.AddDays(14), "Kitchen remodel", 5m,
            [new LineItemInput("Labor", 10, 85), new LineItemInput("Materials", 1, 1200)]));
        Assert.Equal(2050m, estimate.Subtotal);
        Assert.Equal(2152.50m, estimate.Total);

        await _t.Estimates.SendAsync(estimate.Id);
        await _t.Estimates.AcceptAsync(estimate.Id);
        var invoice = await _t.Estimates.ConvertToInvoiceAsync(estimate.Id);

        Assert.Equal(InvoiceStatus.Draft, invoice.Status);
        Assert.Equal(estimate.Total, invoice.Total);
        Assert.Equal(estimate.Id, invoice.EstimateId);
        Assert.Equal(_db.Today.AddDays(EstimateService.DefaultPaymentTermsDays), invoice.DueDate);
        var converted = await _t.Estimates.GetAsync(estimate.Id);
        Assert.Equal(EstimateStatus.Converted, converted.Status);
        Assert.Equal(invoice.Id, converted.ConvertedInvoiceId);
        await Assert.ThrowsAsync<DomainException>(() => _t.Estimates.ConvertToInvoiceAsync(estimate.Id));
    }

    [Fact]
    public async Task Estimate_can_be_edited_while_draft()
    {
        var client = await _t.AddClientAsync();
        var estimate = await _t.Estimates.CreateAsync(new UpsertEstimateRequest(client.Id, _db.Today, null, null, 0, [new LineItemInput("A", 1, 10)]));
        var updated = await _t.Estimates.UpdateAsync(estimate.Id, new UpsertEstimateRequest(client.Id, _db.Today, null, null, 0,
            [new LineItemInput("A", 1, 10), new LineItemInput("B", 3, 10)]));
        Assert.Equal(40m, updated.Total);
        Assert.Equal(2, updated.Lines.Count);
    }

    // ---------- General journal & ledger ----------

    [Fact]
    public async Task Manual_journal_entry_flows_from_draft_to_posted_to_ledger()
    {
        var cash = await _t.AccountIdAsync("1000");
        var equity = await _t.AccountIdAsync("3000");

        var draft = await _t.Journal.CreateDraftAsync(new UpsertJournalEntryRequest(_db.Today, "Owner investment",
            [new JournalLineInput(cash, 5000, 0, null), new JournalLineInput(equity, 0, 5000, null)]));
        Assert.Equal(JournalStatus.Draft, draft.Status);
        Assert.Equal(0m, await BalanceAsync("1000")); // drafts do not affect the ledger

        await _t.Journal.PostAsync(draft.Id);
        Assert.Equal(5000m, await BalanceAsync("1000"));
        Assert.Equal(5000m, await BalanceAsync("3000"));

        await Assert.ThrowsAsync<DomainException>(() => _t.Journal.UpdateDraftAsync(draft.Id, new UpsertJournalEntryRequest(_db.Today, "x",
            [new JournalLineInput(cash, 1, 0, null), new JournalLineInput(equity, 0, 1, null)])));
        await Assert.ThrowsAsync<DomainException>(() => _t.Journal.DeleteDraftAsync(draft.Id));

        var reversal = await _t.Journal.ReverseAsync(draft.Id, new ReverseJournalEntryRequest(null, null));
        Assert.Equal(JournalSource.Reversal, reversal.Source);
        Assert.Equal(0m, await BalanceAsync("1000"));
    }

    [Fact]
    public async Task Draft_journal_entry_can_be_updated_and_deleted()
    {
        var cash = await _t.AccountIdAsync("1000");
        var equity = await _t.AccountIdAsync("3000");
        var opex = await _t.AccountIdAsync("6000");
        var draft = await _t.Journal.CreateDraftAsync(new UpsertJournalEntryRequest(_db.Today, "Draft",
            [new JournalLineInput(cash, 10, 0, null), new JournalLineInput(equity, 0, 10, null)]));

        var updated = await _t.Journal.UpdateDraftAsync(draft.Id, new UpsertJournalEntryRequest(_db.Today, "Updated",
            [new JournalLineInput(opex, 30, 0, "Supplies"), new JournalLineInput(cash, 0, 20, null), new JournalLineInput(equity, 0, 10, null)]));
        Assert.Equal("Updated", updated.Memo);
        Assert.Equal(3, updated.Lines.Count);
        Assert.Equal(3, await _t.Db.JournalLines.CountAsync(l => l.JournalEntryId == draft.Id));

        await _t.Journal.DeleteDraftAsync(draft.Id);
        await Assert.ThrowsAsync<NotFoundException>(() => _t.Journal.GetAsync(draft.Id));
    }

    [Fact]
    public async Task Unbalanced_or_inactive_account_entries_are_rejected()
    {
        var cash = await _t.AccountIdAsync("1000");
        var equipment = await _t.AccountIdAsync("1500");
        var equity = await _t.AccountIdAsync("3000");

        await Assert.ThrowsAsync<DomainException>(() => _t.Journal.CreateDraftAsync(new UpsertJournalEntryRequest(_db.Today, "Bad",
            [new JournalLineInput(cash, 10, 0, null), new JournalLineInput(equity, 0, 9, null)])));

        await _t.Accounts.UpdateAsync(equipment, new UpsertAccountRequest("1500", "Equipment", AccountType.Asset, null, IsActive: false));
        await Assert.ThrowsAsync<DomainException>(() => _t.Journal.CreateDraftAsync(new UpsertJournalEntryRequest(_db.Today, "Inactive",
            [new JournalLineInput(equipment, 10, 0, null), new JournalLineInput(equity, 0, 10, null)])));
    }

    [Fact]
    public async Task System_generated_entries_cannot_be_reversed_directly()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();
        await Assert.ThrowsAsync<DomainException>(() => _t.Journal.ReverseAsync(invoice.JournalEntryId!.Value, new ReverseJournalEntryRequest(null, null)));
    }

    [Fact]
    public async Task Account_ledger_reports_opening_balance_and_running_balance()
    {
        var cash = await _t.AccountIdAsync("1000");
        var equity = await _t.AccountIdAsync("3000");
        async Task Post(DateOnly d, decimal amt)
        {
            var je = await _t.Journal.CreateDraftAsync(new UpsertJournalEntryRequest(d, $"Deposit {amt}",
                [new JournalLineInput(cash, amt, 0, null), new JournalLineInput(equity, 0, amt, null)]));
            await _t.Journal.PostAsync(je.Id);
        }
        await Post(new DateOnly(2026, 1, 10), 100);
        await Post(new DateOnly(2026, 2, 10), 200);
        await Post(new DateOnly(2026, 3, 10), 300);

        var ledger = await _t.Ledger.GetAccountLedgerAsync(cash, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28));

        Assert.Equal(100m, ledger.OpeningBalance);
        var line = Assert.Single(ledger.Lines);
        Assert.Equal(300m, line.RunningBalance);
        Assert.Equal(300m, ledger.ClosingBalance);
    }

    [Fact]
    public async Task Trial_balance_respects_as_of_date()
    {
        var cash = await _t.AccountIdAsync("1000");
        var equity = await _t.AccountIdAsync("3000");
        var je = await _t.Journal.CreateDraftAsync(new UpsertJournalEntryRequest(new DateOnly(2026, 5, 1), "Capital",
            [new JournalLineInput(cash, 250, 0, null), new JournalLineInput(equity, 0, 250, null)]));
        await _t.Journal.PostAsync(je.Id);

        Assert.Empty((await _t.Ledger.GetTrialBalanceAsync(new DateOnly(2026, 4, 30))).Rows);
        var tb = await _t.Ledger.GetTrialBalanceAsync(new DateOnly(2026, 5, 1));
        Assert.Equal(2, tb.Rows.Count);
        Assert.True(tb.IsBalanced);
    }

    [Fact]
    public async Task Dashboard_summarizes_receivables_cash_and_revenue()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();
        await _t.Payments.RecordAsync(new RecordPaymentRequest(invoice.Id, _db.Today, 8.25m, PaymentMethod.Cash, null, null));
        var dash = await _t.Ledger.GetDashboardAsync();
        Assert.Equal(8.25m, dash.CashBalance);
        Assert.Equal(100m, dash.AccountsReceivable);
        Assert.Equal(100m, dash.RevenueYearToDate);
        Assert.Equal(1, dash.OpenInvoices);
        Assert.Equal(1, dash.ActiveClients);
    }

    // ---------- Chart of accounts ----------

    [Fact]
    public async Task System_accounts_are_protected()
    {
        var ar = await _t.AccountIdAsync("1100");
        await Assert.ThrowsAsync<DomainException>(() => _t.Accounts.UpdateAsync(ar, new UpsertAccountRequest("1100", "AR", AccountType.Liability, null)));
        await Assert.ThrowsAsync<DomainException>(() => _t.Accounts.UpdateAsync(ar, new UpsertAccountRequest("1100", "AR", AccountType.Asset, null, false)));
        await Assert.ThrowsAsync<DomainException>(() => _t.Accounts.CreateAsync(new UpsertAccountRequest("1100", "Duplicate", AccountType.Asset, null)));
    }

    // ---------- Users ----------

    [Fact]
    public async Task Organization_is_limited_to_100_users()
    {
        // Insert 99 more users directly (hashing 99 passwords would make the test slow).
        for (var i = 0; i < Tenant.MaxUsers - 1; i++)
            _t.Db.Users.Add(new User { Email = $"user{i}@acme.test", DisplayName = $"User {i}", PasswordHash = "x" });
        await _t.Db.SaveChangesAsync();
        Assert.Equal(Tenant.MaxUsers, (await _t.Users.ListAsync()).Count);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            _t.Users.CreateAsync(new CreateUserRequest("one-too-many@acme.test", "Extra", TestDatabase.Password, UserRole.Viewer)));
        Assert.Contains("100", ex.Message);
    }

    [Fact]
    public async Task Last_active_admin_cannot_be_demoted_or_deactivated()
    {
        var admin = Assert.Single(await _t.Users.ListAsync());
        await Assert.ThrowsAsync<DomainException>(() => _t.Users.UpdateAsync(admin.Id, new UpdateUserRequest("Admin", UserRole.Viewer, true)));

        var second = await _t.Users.CreateAsync(new CreateUserRequest("second@acme.test", "Second", TestDatabase.Password, UserRole.Admin));
        var demoted = await _t.Users.UpdateAsync(admin.Id, new UpdateUserRequest("Admin", UserRole.Accountant, true));
        Assert.Equal(UserRole.Accountant, demoted.Role);
        Assert.Equal(UserRole.Admin, second.Role);
    }

    [Fact]
    public async Task Duplicate_user_email_within_a_tenant_is_rejected()
    {
        await Assert.ThrowsAsync<DomainException>(() =>
            _t.Users.CreateAsync(new CreateUserRequest("ADMIN@acme.test", "Dup", TestDatabase.Password, UserRole.Viewer)));
    }

    [Fact]
    public async Task Login_locks_out_after_repeated_failures()
    {
        async Task<AuthResponse> Login(string pw)
        {
            var ctx = new TenantContext();
            await using var db = _db.NewContext(ctx);
            return await new AuthService(db, ctx, _db.Hasher, _db.Tokens, _db.Clock).LoginAsync(new LoginRequest("acme", "admin@acme.test", pw));
        }

        var ok = await Login(TestDatabase.Password);
        Assert.False(string.IsNullOrEmpty(ok.Token));

        for (var i = 0; i < AuthService.MaxFailedLogins; i++)
            await Assert.ThrowsAsync<AuthenticationFailedException>(() => Login("wrong-password-1"));

        var locked = await Assert.ThrowsAsync<AuthenticationFailedException>(() => Login(TestDatabase.Password));
        Assert.Contains("locked", locked.Message);

        _db.Clock.Now = _db.Clock.Now.Add(AuthService.LockoutDuration).AddSeconds(1);
        Assert.NotNull(await Login(TestDatabase.Password));
    }
}
