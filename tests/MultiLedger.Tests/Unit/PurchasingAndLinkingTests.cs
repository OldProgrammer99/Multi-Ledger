using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Tests.TestSupport;

namespace MultiLedger.Tests.Unit;

public class PurchaseOrderDomainTests
{
    private static PurchaseOrder Po(decimal amount)
    {
        var po = new PurchaseOrder();
        po.SetDates(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 10));
        po.SetLines([new LineItem { Description = "Parts", Quantity = 1, UnitPrice = amount }], 0);
        return po;
    }

    [Fact]
    public void Purchase_order_follows_its_lifecycle()
    {
        var po = Po(100);
        Assert.Throws<DomainException>(() => po.ApplyPayment(10)); // draft cannot be paid
        po.Issue();
        Assert.Throws<DomainException>(() => po.SetLines([new LineItem { Description = "x", Quantity = 1, UnitPrice = 1 }], 0));
        po.ApplyPayment(40);
        Assert.Equal(PurchaseOrderStatus.PartiallyPaid, po.Status);
        Assert.Throws<DomainException>(() => po.ApplyPayment(60.01m));
        po.ApplyPayment(60);
        Assert.Equal(PurchaseOrderStatus.Paid, po.Status);
        Assert.Throws<DomainException>(() => po.Cancel());
    }

    [Fact]
    public void Unpaid_purchase_order_can_be_cancelled_once()
    {
        var po = Po(100);
        po.Issue();
        po.Cancel();
        Assert.Equal(PurchaseOrderStatus.Cancelled, po.Status);
        Assert.Throws<DomainException>(() => po.Cancel());
        Assert.Throws<DomainException>(() => po.ApplyPayment(1));
    }

    [Fact]
    public void Expected_date_cannot_precede_order_date() =>
        Assert.Throws<DomainException>(() => new PurchaseOrder().SetDates(new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 1)));
}

public sealed class PurchasingAndLinkingTests : IAsyncLifetime, IDisposable
{
    private readonly TestDatabase _db = new();
    private TenantSession _t = null!;

    public async Task InitializeAsync() => _t = await _db.CreateTenantAsync("builder");
    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _t.Dispose();
        _db.Dispose();
    }

    private async Task<decimal> BalanceAsync(string code) =>
        (await _t.Ledger.GetAccountLedgerAsync(await _t.AccountIdAsync(code), null, null)).ClosingBalance;

    private RecordPaymentRequest Outgoing(decimal amount, Guid? poId = null, Guid? vendorId = null, Guid? accountId = null) =>
        new(null, _db.Today, amount, PaymentMethod.Check, "CHK-500", null, PaymentDirection.Outgoing, poId, null, vendorId, accountId);

    // ---------- Invoice <-> estimate links (optional) ----------

    [Fact]
    public async Task Invoice_can_optionally_link_to_an_estimate_for_the_same_client()
    {
        var client = await _t.AddClientAsync();
        var estimate = await _t.AddEstimateAsync(client.Id);

        var linked = await _t.Invoices.CreateAsync(new UpsertInvoiceRequest(client.Id, _db.Today, _db.Today.AddDays(30), null, 0,
            [new LineItemInput("Deposit", 1, 300)], estimate.Id));
        var unlinked = await _t.AddInvoiceAsync(client.Id);

        Assert.Equal(estimate.Id, linked.EstimateId);
        Assert.Equal(estimate.Number, linked.EstimateNumber);
        Assert.Null(unlinked.EstimateId);
        Assert.Single(await _t.Invoices.ListAsync(estimateId: estimate.Id));
        // Linking does not change the estimate (several progress invoices may bill one estimate).
        Assert.Equal(EstimateStatus.Draft, (await _t.Estimates.GetAsync(estimate.Id)).Status);

        // Link can be removed or added while the invoice is a draft.
        var cleared = await _t.Invoices.UpdateAsync(linked.Id, new UpsertInvoiceRequest(client.Id, _db.Today, _db.Today.AddDays(30), null, 0,
            [new LineItemInput("Deposit", 1, 300)], null));
        Assert.Null(cleared.EstimateId);
    }

    [Fact]
    public async Task Invoice_cannot_link_to_another_clients_or_missing_estimate()
    {
        var clientA = await _t.AddClientAsync("A");
        var clientB = await _t.AddClientAsync("B");
        var estimateForB = await _t.AddEstimateAsync(clientB.Id);

        await Assert.ThrowsAsync<DomainException>(() => _t.Invoices.CreateAsync(new UpsertInvoiceRequest(clientA.Id, _db.Today, _db.Today, null, 0,
            [new LineItemInput("x", 1, 1)], estimateForB.Id)));
        await Assert.ThrowsAsync<NotFoundException>(() => _t.Invoices.CreateAsync(new UpsertInvoiceRequest(clientA.Id, _db.Today, _db.Today, null, 0,
            [new LineItemInput("x", 1, 1)], Guid.NewGuid())));
    }

    [Fact]
    public async Task Estimate_linked_to_documents_cannot_be_deleted()
    {
        var client = await _t.AddClientAsync();
        var estimate = await _t.AddEstimateAsync(client.Id);
        await _t.AddPurchaseOrderAsync(estimateId: estimate.Id, issue: false);
        await Assert.ThrowsAsync<DomainException>(() => _t.Estimates.DeleteAsync(estimate.Id));
    }

    // ---------- Purchase orders ----------

    [Fact]
    public async Task Purchase_order_can_optionally_link_to_an_estimate_and_does_not_post_to_the_ledger()
    {
        var client = await _t.AddClientAsync();
        var estimate = await _t.AddEstimateAsync(client.Id);
        var vendor = await _t.AddVendorAsync();

        var linked = await _t.AddPurchaseOrderAsync(vendor.Id, estimate.Id);
        var unlinked = await _t.AddPurchaseOrderAsync(vendor.Id);

        Assert.Equal(PurchaseOrderStatus.Issued, linked.Status);
        Assert.Equal(estimate.Number, linked.EstimateNumber);
        Assert.Null(unlinked.EstimateId);
        Assert.Equal("5000", linked.ExpenseAccountCode);
        Assert.Single(await _t.PurchaseOrders.ListAsync(estimateId: estimate.Id));
        Assert.Equal(2, (await _t.PurchaseOrders.ListAsync(vendorId: vendor.Id)).Count);
        Assert.Empty(await _t.Journal.ListAsync()); // commitments are not accounting entries

        var dash = await _t.Ledger.GetDashboardAsync();
        Assert.Equal(2, dash.OpenPurchaseOrders);
        Assert.Equal(400m, dash.PurchaseOrderCommitments);
    }

    [Fact]
    public async Task Purchase_order_is_editable_only_as_a_draft_and_validates_its_account()
    {
        var vendor = await _t.AddVendorAsync();
        var draft = await _t.AddPurchaseOrderAsync(vendor.Id, issue: false);
        var updated = await _t.PurchaseOrders.UpdateAsync(draft.Id, new UpsertPurchaseOrderRequest(vendor.Id, null, await _t.AccountIdAsync("1500"),
            _db.Today, null, "Tools", 10, [new LineItemInput("Saw", 2, 50)]));
        Assert.Equal(110m, updated.Total);
        Assert.Equal("1500", updated.ExpenseAccountCode);

        // Cash, revenue or system accounts cannot be the PO account.
        foreach (var code in new[] { "1000", "4000", "2000" })
        {
            var accountId = await _t.AccountIdAsync(code);
            await Assert.ThrowsAsync<DomainException>(() => _t.PurchaseOrders.UpdateAsync(draft.Id, new UpsertPurchaseOrderRequest(
                vendor.Id, null, accountId, _db.Today, null, null, 0, [new LineItemInput("x", 1, 1)])));
        }

        await _t.PurchaseOrders.IssueAsync(draft.Id);
        var cogs = await _t.AccountIdAsync("5000");
        await Assert.ThrowsAsync<DomainException>(() => _t.PurchaseOrders.UpdateAsync(draft.Id, new UpsertPurchaseOrderRequest(
            vendor.Id, null, cogs, _db.Today, null, null, 0, [new LineItemInput("x", 1, 1)])));
        await Assert.ThrowsAsync<DomainException>(() => _t.PurchaseOrders.DeleteAsync(draft.Id));
        Assert.Equal(PurchaseOrderStatus.Cancelled, (await _t.PurchaseOrders.CancelAsync(draft.Id)).Status);
    }

    // ---------- Outgoing payments ----------

    [Fact]
    public async Task Outgoing_payment_linked_to_purchase_order_charges_the_po_account_and_updates_the_po()
    {
        var po = await _t.AddPurchaseOrderAsync();

        var p1 = await _t.Payments.RecordAsync(Outgoing(150m, po.Id));
        Assert.Equal(PaymentDirection.Outgoing, p1.Direction);
        Assert.Equal(po.Number, p1.PurchaseOrderNumber);
        Assert.Equal("Supply Co", p1.PartyName);
        Assert.Equal(PurchaseOrderStatus.PartiallyPaid, (await _t.PurchaseOrders.GetAsync(po.Id)).Status);

        await _t.Payments.RecordAsync(Outgoing(50m, po.Id));
        Assert.Equal(PurchaseOrderStatus.Paid, (await _t.PurchaseOrders.GetAsync(po.Id)).Status);
        Assert.Equal(200m, await BalanceAsync("5000"));
        Assert.Equal(-200m, await BalanceAsync("1000"));
        Assert.True((await _t.Ledger.GetTrialBalanceAsync(null)).IsBalanced);
        Assert.Equal(2, (await _t.Payments.ListAsync(purchaseOrderId: po.Id)).Count);
    }

    [Fact]
    public async Task Outgoing_payment_cannot_overpay_or_pay_a_draft_or_cancelled_purchase_order()
    {
        var po = await _t.AddPurchaseOrderAsync();
        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.RecordAsync(Outgoing(200.01m, po.Id)));

        var draft = await _t.AddPurchaseOrderAsync(issue: false);
        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.RecordAsync(Outgoing(10m, draft.Id)));

        await _t.PurchaseOrders.CancelAsync(po.Id);
        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.RecordAsync(Outgoing(10m, po.Id)));
        Assert.Equal(0m, await BalanceAsync("1000"));
    }

    [Fact]
    public async Task Unlinked_outgoing_payment_requires_an_account_and_posts_to_it()
    {
        var vendor = await _t.AddVendorAsync("Landlord LLC");
        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.RecordAsync(Outgoing(1200m, vendorId: vendor.Id)));
        var cash = await _t.AccountIdAsync("1000");
        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.RecordAsync(Outgoing(1200m, accountId: cash)));

        var rent = await _t.Payments.RecordAsync(Outgoing(1200m, vendorId: vendor.Id, accountId: await _t.AccountIdAsync("6000")));
        Assert.Null(rent.PurchaseOrderId);
        Assert.Equal("Landlord LLC", rent.PartyName);
        Assert.Equal("6000", rent.OffsetAccountCode);
        Assert.Equal(1200m, await BalanceAsync("6000"));
        Assert.Equal(-1200m, await BalanceAsync("1000"));
    }

    [Fact]
    public async Task Outgoing_card_payment_is_recorded_without_the_receivables_gateway()
    {
        var po = await _t.AddPurchaseOrderAsync();
        var p = await _t.Payments.RecordAsync(new RecordPaymentRequest(null, _db.Today, 200m, PaymentMethod.Card, "Company Amex", null,
            PaymentDirection.Outgoing, po.Id));
        Assert.Equal(PaymentStatus.Succeeded, p.Status);
        Assert.Null(p.GatewayTransactionId);
    }

    [Fact]
    public async Task Direction_rules_are_enforced()
    {
        var invoice = await _t.AddIssuedInvoiceAsync();
        var po = await _t.AddPurchaseOrderAsync();
        // Outgoing payments cannot reference invoices/clients; incoming cannot reference POs/vendors.
        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.RecordAsync(new RecordPaymentRequest(
            invoice.Id, _db.Today, 10m, PaymentMethod.Cash, null, null, PaymentDirection.Outgoing)));
        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.RecordAsync(new RecordPaymentRequest(
            null, _db.Today, 10m, PaymentMethod.Cash, null, null, PaymentDirection.Incoming, po.Id)));
    }

    // ---------- Incoming payments without an invoice ----------

    [Fact]
    public async Task Unlinked_incoming_payment_defaults_to_customer_deposits()
    {
        var client = await _t.AddClientAsync();
        var deposit = await _t.Payments.RecordAsync(new RecordPaymentRequest(null, _db.Today, 500m, PaymentMethod.Check, "CHK-77", null,
            ClientId: client.Id, Memo: "Retainer"));

        Assert.Null(deposit.InvoiceId);
        Assert.Equal("Acme Corp", deposit.PartyName);
        Assert.Equal("2300", deposit.OffsetAccountCode);
        Assert.Equal(500m, await BalanceAsync("1000"));
        Assert.Equal(500m, await BalanceAsync("2300"));
    }

    [Fact]
    public async Task Unlinked_incoming_payment_can_post_to_a_chosen_account()
    {
        var revenue = await _t.AccountIdAsync("4000");
        var p = await _t.Payments.RecordAsync(new RecordPaymentRequest(null, _db.Today, 75m, PaymentMethod.Cash, null, null, AccountId: revenue));
        Assert.Equal("", p.PartyName);
        Assert.Equal(75m, await BalanceAsync("4000"));
    }

    // ---------- Linking after the fact ----------

    [Fact]
    public async Task Deposit_can_later_be_applied_to_an_invoice()
    {
        var client = await _t.AddClientAsync();
        var deposit = await _t.Payments.RecordAsync(new RecordPaymentRequest(null, _db.Today, 100m, PaymentMethod.Check, null, null, ClientId: client.Id));
        var invoice = await _t.Invoices.IssueAsync((await _t.AddInvoiceAsync(client.Id)).Id); // 108.25

        var linked = await _t.Payments.LinkAsync(deposit.Id, new LinkPaymentRequest(invoice.Id, null));

        Assert.Equal(invoice.Id, linked.InvoiceId);
        Assert.Equal("1100", linked.OffsetAccountCode);
        var inv = await _t.Invoices.GetAsync(invoice.Id);
        Assert.Equal(InvoiceStatus.PartiallyPaid, inv.Status);
        Assert.Equal(8.25m, inv.BalanceDue);
        Assert.Equal(0m, await BalanceAsync("2300"));
        Assert.Equal(8.25m, await BalanceAsync("1100"));
        Assert.True((await _t.Ledger.GetTrialBalanceAsync(null)).IsBalanced);

        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.LinkAsync(deposit.Id, new LinkPaymentRequest(invoice.Id, null)));
    }

    [Fact]
    public async Task Linking_validates_direction_party_and_balance()
    {
        var client = await _t.AddClientAsync("Client One");
        var other = await _t.AddClientAsync("Client Two");
        var invoiceForOther = await _t.Invoices.IssueAsync((await _t.AddInvoiceAsync(other.Id)).Id);
        var deposit = await _t.Payments.RecordAsync(new RecordPaymentRequest(null, _db.Today, 50m, PaymentMethod.Cash, null, null, ClientId: client.Id));
        var big = await _t.Payments.RecordAsync(new RecordPaymentRequest(null, _db.Today, 5000m, PaymentMethod.Cash, null, null));
        var po = await _t.AddPurchaseOrderAsync();

        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.LinkAsync(deposit.Id, new LinkPaymentRequest(invoiceForOther.Id, null)));
        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.LinkAsync(big.Id, new LinkPaymentRequest(invoiceForOther.Id, null)));
        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.LinkAsync(deposit.Id, new LinkPaymentRequest(null, po.Id)));
        await Assert.ThrowsAsync<DomainException>(() => _t.Payments.LinkAsync(deposit.Id, new LinkPaymentRequest(null, null)));
    }

    [Fact]
    public async Task Unlinked_outgoing_payment_can_later_be_linked_to_a_purchase_order_with_reclassification()
    {
        var po = await _t.AddPurchaseOrderAsync(); // charged to 5000
        var payment = await _t.Payments.RecordAsync(Outgoing(200m, accountId: await _t.AccountIdAsync("6000")));
        Assert.Equal(200m, await BalanceAsync("6000"));

        var linked = await _t.Payments.LinkAsync(payment.Id, new LinkPaymentRequest(null, po.Id));

        Assert.Equal(po.Id, linked.PurchaseOrderId);
        Assert.Equal("Supply Co", linked.PartyName);
        Assert.Equal(PurchaseOrderStatus.Paid, (await _t.PurchaseOrders.GetAsync(po.Id)).Status);
        Assert.Equal(0m, await BalanceAsync("6000"));
        Assert.Equal(200m, await BalanceAsync("5000"));
    }

    [Fact]
    public async Task Vendors_with_activity_cannot_be_deleted()
    {
        var po = await _t.AddPurchaseOrderAsync(issue: false);
        await Assert.ThrowsAsync<DomainException>(() => _t.Vendors.DeleteAsync(po.VendorId));
        var idle = await _t.AddVendorAsync("Idle Vendor");
        await _t.Vendors.DeleteAsync(idle.Id);
        await Assert.ThrowsAsync<NotFoundException>(() => _t.Vendors.GetAsync(idle.Id));
    }

    [Fact]
    public async Task Missing_customer_deposits_account_is_created_for_older_tenants()
    {
        var deposits = _t.Db.Accounts.Single(a => a.SystemTag == SystemAccountTag.CustomerDeposits);
        _t.Db.Accounts.Remove(deposits);
        await _t.Db.SaveChangesAsync();

        var p = await _t.Payments.RecordAsync(new RecordPaymentRequest(null, _db.Today, 10m, PaymentMethod.Cash, null, null));
        Assert.Equal("2300", p.OffsetAccountCode);
    }
}
