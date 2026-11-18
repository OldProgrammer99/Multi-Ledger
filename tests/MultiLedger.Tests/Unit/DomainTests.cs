using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Security;
using MultiLedger.Infrastructure.Services;

namespace MultiLedger.Tests.Unit;

public class JournalEntryTests
{
    private static readonly Guid Cash = Guid.NewGuid();
    private static readonly Guid Revenue = Guid.NewGuid();

    private static JournalEntry Entry() => new() { Memo = "Test", Date = new DateOnly(2026, 1, 1), Number = 1 };

    [Fact]
    public void Balanced_entry_validates_and_posts()
    {
        var je = Entry();
        je.AddLine(Cash, 100m, 0);
        je.AddLine(Revenue, 0, 100m);
        je.Post(DateTime.UtcNow);
        Assert.Equal(JournalStatus.Posted, je.Status);
        Assert.Equal(je.TotalDebits, je.TotalCredits);
    }

    [Fact]
    public void Unbalanced_entry_is_rejected()
    {
        var je = Entry();
        je.AddLine(Cash, 100m, 0);
        je.AddLine(Revenue, 0, 99.99m);
        var ex = Assert.Throws<DomainException>(je.Validate);
        Assert.Contains("out of balance", ex.Message);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(0, 0)]
    [InlineData(-5, 0)]
    [InlineData(0, -5)]
    [InlineData(10.001, 0)]
    public void Invalid_lines_are_rejected(decimal debit, decimal credit) =>
        Assert.Throws<DomainException>(() => Entry().AddLine(Cash, debit, credit));

    [Fact]
    public void Entry_requires_two_lines()
    {
        var je = Entry();
        je.AddLine(Cash, 100m, 0);
        Assert.Throws<DomainException>(je.Validate);
    }

    [Fact]
    public void Entry_requires_memo()
    {
        var je = Entry();
        je.Memo = " ";
        je.AddLine(Cash, 1, 0);
        je.AddLine(Revenue, 0, 1);
        Assert.Throws<DomainException>(je.Validate);
    }

    [Fact]
    public void Posted_entry_is_immutable()
    {
        var je = Entry();
        je.AddLine(Cash, 50, 0);
        je.AddLine(Revenue, 0, 50);
        je.Post(DateTime.UtcNow);
        Assert.Throws<DomainException>(() => je.AddLine(Cash, 1, 0));
        Assert.Throws<DomainException>(() => je.Post(DateTime.UtcNow));
    }

    [Fact]
    public void Reversal_swaps_debits_and_credits_and_can_only_happen_once()
    {
        var je = Entry();
        je.AddLine(Cash, 75, 0);
        je.AddLine(Revenue, 0, 75);
        je.Post(DateTime.UtcNow);

        var rev = je.CreateReversal(2, new DateOnly(2026, 1, 2));

        Assert.Equal(JournalSource.Reversal, rev.Source);
        Assert.Equal(je.Id, rev.ReversalOfId);
        Assert.Equal(rev.Id, je.ReversedById);
        Assert.Equal(75, rev.Lines.Single(l => l.AccountId == Cash).Credit);
        Assert.Equal(75, rev.Lines.Single(l => l.AccountId == Revenue).Debit);
        Assert.Throws<DomainException>(() => je.CreateReversal(3, new DateOnly(2026, 1, 3)));
    }

    [Fact]
    public void Draft_entry_cannot_be_reversed() =>
        Assert.Throws<DomainException>(() => Entry().CreateReversal(2, new DateOnly(2026, 1, 1)));
}

public class DocumentTests
{
    private static List<LineItem> Lines(params (decimal Qty, decimal Price)[] items) =>
        items.Select((x, i) => new LineItem { Description = $"Item {i}", Quantity = x.Qty, UnitPrice = x.Price }).ToList();

    [Fact]
    public void Totals_round_each_line_and_tax_to_cents()
    {
        var totals = DocumentTotals.Calculate(Lines((3, 33.333m), (2, 10.005m)), 8.25m);
        Assert.Equal(100.00m + 20.01m, totals.Subtotal);       // 99.999 -> 100.00, 20.01 -> 20.01
        Assert.Equal(9.90m, totals.TaxAmount);                // 120.01 * 8.25% = 9.900825
        Assert.Equal(129.91m, totals.Total);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100.01)]
    public void Invalid_tax_rate_is_rejected(decimal rate) =>
        Assert.Throws<DomainException>(() => DocumentTotals.Calculate(Lines((1, 1)), rate));

    [Fact]
    public void Line_validation_rejects_empty_and_non_positive_quantities()
    {
        Assert.Throws<DomainException>(() => DocumentTotals.ValidateLines([]));
        Assert.Throws<DomainException>(() => DocumentTotals.ValidateLines(Lines((0, 5))));
        Assert.Throws<DomainException>(() => DocumentTotals.ValidateLines(Lines((1, -5))));
        Assert.Throws<DomainException>(() => DocumentTotals.ValidateLines([new LineItem { Description = "", Quantity = 1, UnitPrice = 1 }]));
    }

    private static Invoice IssuedInvoice(decimal amount)
    {
        var inv = new Invoice();
        inv.SetDates(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));
        inv.SetLines(Lines((1, amount)), 0);
        inv.Issue(Guid.NewGuid());
        return inv;
    }

    [Fact]
    public void Invoice_payments_move_status_to_partially_paid_then_paid()
    {
        var inv = IssuedInvoice(100);
        inv.ApplyPayment(40);
        Assert.Equal(InvoiceStatus.PartiallyPaid, inv.Status);
        Assert.Equal(60, inv.BalanceDue);
        inv.ApplyPayment(60);
        Assert.Equal(InvoiceStatus.Paid, inv.Status);
        Assert.Equal(0, inv.BalanceDue);
    }

    [Fact]
    public void Invoice_rejects_overpayment_and_payment_on_draft()
    {
        var inv = IssuedInvoice(100);
        Assert.Throws<DomainException>(() => inv.ApplyPayment(100.01m));
        Assert.Throws<DomainException>(() => inv.ApplyPayment(0));
        Assert.Throws<DomainException>(() => inv.ApplyPayment(10.001m));

        var draft = new Invoice();
        draft.SetLines(Lines((1, 10)), 0);
        Assert.Throws<DomainException>(() => draft.ApplyPayment(5));
    }

    [Fact]
    public void Issued_invoice_cannot_be_edited_and_paid_invoice_cannot_be_voided()
    {
        var inv = IssuedInvoice(100);
        Assert.Throws<DomainException>(() => inv.SetLines(Lines((1, 5)), 0));
        inv.ApplyPayment(10);
        Assert.Throws<DomainException>(() => inv.Void());
    }

    [Fact]
    public void Voiding_reports_whether_a_reversal_is_needed()
    {
        var draft = new Invoice();
        draft.SetLines(Lines((1, 10)), 0);
        Assert.False(draft.Void());
        Assert.True(IssuedInvoice(10).Void());
    }

    [Fact]
    public void Due_date_cannot_precede_issue_date() =>
        Assert.Throws<DomainException>(() => new Invoice().SetDates(new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 1)));

    [Fact]
    public void Estimate_follows_its_lifecycle()
    {
        var est = new Estimate();
        est.SetLines(Lines((2, 50)), 10);
        Assert.Equal(110m, est.Total);
        est.MarkSent();
        est.Accept();
        Assert.Throws<DomainException>(() => est.SetLines(Lines((1, 1)), 0));
        var invoiceId = Guid.NewGuid();
        est.MarkConverted(invoiceId);
        Assert.Equal(EstimateStatus.Converted, est.Status);
        Assert.Equal(invoiceId, est.ConvertedInvoiceId);
        Assert.Throws<DomainException>(() => est.MarkConverted(Guid.NewGuid()));
    }

    [Fact]
    public void Rejected_estimate_cannot_be_converted()
    {
        var est = new Estimate();
        est.SetLines(Lines((1, 1)), 0);
        est.Reject();
        Assert.Throws<DomainException>(() => est.MarkConverted(Guid.NewGuid()));
    }
}

public class SupportingRulesTests
{
    [Theory]
    [InlineData(AccountType.Asset, 100, 30, 70)]
    [InlineData(AccountType.Expense, 100, 30, 70)]
    [InlineData(AccountType.Liability, 30, 100, 70)]
    [InlineData(AccountType.Equity, 30, 100, 70)]
    [InlineData(AccountType.Revenue, 30, 100, 70)]
    public void Normal_balance_follows_account_type(AccountType type, decimal dr, decimal cr, decimal expected) =>
        Assert.Equal(expected, Account.NormalBalance(type, dr, cr));

    [Theory]
    [InlineData(1.005, 1.01)]
    [InlineData(2.675, 2.68)]
    [InlineData(-1.005, -1.01)]
    public void Money_rounds_half_away_from_zero(decimal input, decimal expected) =>
        Assert.Equal(expected, Money.Round(input));

    [Fact]
    public void Default_chart_contains_all_system_accounts()
    {
        var chart = DefaultChartOfAccounts.Create();
        foreach (var tag in Enum.GetValues<SystemAccountTag>().Where(t => t != SystemAccountTag.None))
            Assert.Single(chart, a => a.SystemTag == tag);
        Assert.Equal(chart.Count, chart.Select(a => a.Code).Distinct().Count());
    }

    [Theory]
    [InlineData("short1")]
    [InlineData("nodigitsatall")]
    [InlineData("1234567890")]
    [InlineData("")]
    public void Weak_passwords_are_rejected(string pw) => Assert.Throws<DomainException>(() => PasswordPolicy.Validate(pw));

    [Fact]
    public void Strong_password_is_accepted() => PasswordPolicy.Validate("CorrectHorse42");

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=SUM(A1:A9)", "'=SUM(A1:A9)")]
    [InlineData("+1", "'+1")]
    [InlineData("@cmd", "'@cmd")]
    public void Csv_escapes_and_neutralizes_formulas(string input, string expected) =>
        Assert.Equal(expected, Csv.Escape(input));

    [Fact]
    public void Csv_formats_numbers_and_dates_invariantly()
    {
        Assert.Equal("1234.50", Csv.Format(1234.5m));
        Assert.Equal("-12.00", Csv.Format(-12m));
        Assert.Equal("2026-03-04", Csv.Format(new DateOnly(2026, 3, 4)));
        Assert.Equal("", Csv.Format(null));
    }
}
