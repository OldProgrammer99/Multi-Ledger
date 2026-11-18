using ClosedXML.Excel;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Reports;
using MultiLedger.Tests.TestSupport;

namespace MultiLedger.Tests.Unit;

/// <summary>Balance sheet figures, problem detection and the Excel workbook. "Today" is 2026-06-15.</summary>
public sealed class BalanceSheetTests : IAsyncLifetime, IDisposable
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

    private async Task<Guid> Entry(TenantSession t, DateOnly date, string memo, bool post, params (string Code, decimal Debit, decimal Credit)[] lines)
    {
        var input = new List<JournalLineInput>();
        foreach (var (code, debit, credit) in lines) input.Add(new JournalLineInput(await t.AccountIdAsync(code), debit, credit, null));
        var draft = await t.Journal.CreateDraftAsync(new UpsertJournalEntryRequest(date, memo, input));
        if (post) await t.Journal.PostAsync(draft.Id);
        return draft.Id;
    }

    private Task<Guid> Post(DateOnly date, string memo, params (string Code, decimal Debit, decimal Credit)[] lines) => Entry(_t, date, memo, true, lines);
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static decimal Amount(BalanceSheetReport r, string key, int year) =>
        r.Rows.Single(x => x.Key == key).Amounts[r.Periods.ToList().FindIndex(p => p.Year == year)];
    private async Task<decimal> AccountAmount(BalanceSheetReport r, string code, int year) =>
        Amount(r, BalanceSheetKeys.Account(await _t.AccountIdAsync(code)), year);

    /// <summary>Three years of healthy activity, with a small loss so far in 2026.</summary>
    private async Task SeedHealthyBooksAsync()
    {
        await Post(D(2024, 3, 1), "Owner investment", ("1000", 10_000, 0), ("3000", 0, 10_000));
        await Post(D(2024, 6, 1), "Sales", ("1000", 4_000, 0), ("4000", 0, 4_000));
        await Post(D(2024, 9, 1), "Rent", ("6000", 1_500, 0), ("1000", 0, 1_500));
        await Post(D(2025, 2, 1), "Truck", ("1500", 6_000, 0), ("2000", 0, 2_000), ("1000", 0, 4_000));
        await Post(D(2025, 5, 1), "Sales", ("1000", 3_000, 0), ("4000", 0, 3_000));
        await Post(D(2026, 1, 10), "Insurance", ("6000", 500, 0), ("1000", 0, 500));
    }

    [Fact]
    public async Task Reports_each_year_end_and_rolls_profit_into_equity_so_every_year_balances()
    {
        await SeedHealthyBooksAsync();

        var r = await _t.BalanceSheets.BuildAsync(null, null); // default: the last three years

        Assert.Equal([2024, 2025, 2026], r.Periods.Select(p => p.Year));
        Assert.Equal(D(2024, 12, 31), r.Periods[0].AsOf);
        Assert.False(r.Periods[1].IsPartialYear);
        Assert.True(r.Periods[2].IsPartialYear);
        Assert.Equal(_db.Today, r.Periods[2].AsOf);

        Assert.Equal(12_500m, await AccountAmount(r, "1000", 2024));
        Assert.Equal(11_500m, await AccountAmount(r, "1000", 2025));
        Assert.Equal(11_000m, await AccountAmount(r, "1000", 2026));
        Assert.Equal(0m, await AccountAmount(r, "1500", 2024));
        Assert.Equal(6_000m, await AccountAmount(r, "1500", 2025));
        Assert.Equal(2_000m, await AccountAmount(r, "2000", 2026));

        Assert.Equal([0m, 2_500m, 5_500m], r.Rows.Single(x => x.Key == BalanceSheetKeys.PriorYearsEarnings).Amounts);
        Assert.Equal([2_500m, 3_000m, -500m], r.Rows.Single(x => x.Key == BalanceSheetKeys.NetIncome).Amounts);

        Assert.Equal([12_500m, 17_500m, 17_000m], r.Totals.Select(t => t.Assets));
        Assert.Equal([0m, 2_000m, 2_000m], r.Totals.Select(t => t.Liabilities));
        Assert.Equal([12_500m, 15_500m, 15_000m], r.Totals.Select(t => t.Equity));
        Assert.All(r.Totals, t => Assert.Equal(0m, t.Difference));

        // Accounts with no balance in any year (e.g. Accounts Receivable) are left out.
        Assert.DoesNotContain(r.Rows, x => x.Name == "Accounts Receivable");

        var finding = Assert.Single(r.Findings);
        Assert.Equal((FindingSeverity.Warning, 2026, "Net loss", BalanceSheetKeys.NetIncome), (finding.Severity, finding.Year, finding.Title, finding.RowKey));
    }

    [Fact]
    public async Task Flags_negative_cash_and_liabilities_exceeding_assets_as_critical()
    {
        await Post(D(2026, 2, 1), "Payroll", ("6000", 1_000, 0), ("1000", 0, 1_000));

        var r = await _t.BalanceSheets.BuildAsync(2026, 2026);

        var cashKey = BalanceSheetKeys.Account(await _t.AccountIdAsync("1000"));
        var critical = r.Findings.Where(f => f.Severity == FindingSeverity.Critical).ToList();
        Assert.Contains(critical, f => f.Title == "Negative cash balance" && f.RowKey == cashKey && f.Amount == -1_000m);
        Assert.Contains(critical, f => f.Title == "Liabilities exceed assets" && f.RowKey == BalanceSheetKeys.TotalEquity);
        Assert.Equal(FindingSeverity.Critical, r.Findings[0].Severity); // critical issues are listed first
        Assert.DoesNotContain(r.Findings, f => f.Title.StartsWith("Cash and receivables")); // already covered by the critical finding
    }

    [Fact]
    public async Task Warns_about_unusual_balances_and_weak_liquidity()
    {
        await Post(D(2026, 1, 5), "Owner investment", ("1000", 3_000, 0), ("3000", 0, 3_000));
        await Post(D(2026, 1, 6), "Equipment on credit", ("1500", 10_000, 0), ("2000", 0, 8_000), ("1000", 0, 2_000));
        await Post(D(2026, 1, 7), "Sales tax overpaid", ("2200", 50, 0), ("3000", 0, 50));

        var r = await _t.BalanceSheets.BuildAsync(2026, 2026);

        var taxKey = BalanceSheetKeys.Account(await _t.AccountIdAsync("2200"));
        var unusual = Assert.Single(r.Findings, f => f.RowKey == taxKey);
        Assert.Equal(FindingSeverity.Warning, unusual.Severity);
        Assert.Contains("debit balance of $50.00", unusual.Detail);

        var liquidity = Assert.Single(r.Findings, f => f.RowKey == BalanceSheetKeys.TotalLiabilities);
        Assert.Contains("cover 13% of liabilities", liquidity.Detail); // 1,000 of 7,950
        Assert.Equal(0, r.CriticalCount);
    }

    [Fact]
    public async Task Draft_entries_are_excluded_from_figures_and_reported()
    {
        await Post(D(2025, 3, 1), "Owner investment", ("1000", 1_000, 0), ("3000", 0, 1_000));
        await Entry(_t, D(2025, 4, 1), "Not posted", false, ("1000", 500, 0), ("3000", 0, 500));
        await Entry(_t, D(2025, 5, 1), "Not posted either", false, ("1000", 500, 0), ("3000", 0, 500));

        var r = await _t.BalanceSheets.BuildAsync(2025, 2026);

        Assert.Equal(1_000m, await AccountAmount(r, "1000", 2025));
        var draft = Assert.Single(r.Findings, f => f.Title == "Unposted journal entries");
        Assert.Equal(2025, draft.Year);
        Assert.Null(draft.RowKey);
        Assert.StartsWith("2 draft journal entries dated in 2025", draft.Detail);
    }

    [Fact]
    public async Task Reports_seriously_overdue_receivables_for_a_period_ending_today_only()
    {
        var client = await _t.AddClientAsync();
        var invoice = await _t.Invoices.CreateAsync(new UpsertInvoiceRequest(client.Id, D(2026, 1, 2), D(2026, 2, 1), null, 0,
            [new LineItemInput("Old job", 1, 750)]));
        await _t.Invoices.IssueAsync(invoice.Id);

        var current = await _t.BalanceSheets.BuildAsync(2025, 2026);
        var overdue = Assert.Single(current.Findings, f => f.Title == "Receivables seriously overdue");
        Assert.Equal(BalanceSheetKeys.Account(await _t.AccountIdAsync("1100")), overdue.RowKey);
        Assert.Equal(750m, overdue.Amount);
        Assert.Equal(750m, await AccountAmount(current, "1100", 2026));

        var past = await _t.BalanceSheets.BuildAsync(2024, 2025);
        Assert.DoesNotContain(past.Findings, f => f.Title == "Receivables seriously overdue");
    }

    [Theory]
    [InlineData(2026, 2027)] // future year
    [InlineData(2026, 2025)] // reversed
    [InlineData(2010, 2026)] // more than 10 years
    [InlineData(1800, 1801)]
    public async Task Rejects_invalid_year_ranges(int from, int to) =>
        await Assert.ThrowsAsync<DomainException>(() => _t.BalanceSheets.BuildAsync(from, to));

    [Fact]
    public async Task Contains_only_the_requesting_organizations_figures()
    {
        await Post(D(2026, 1, 5), "Acme investment", ("1000", 100, 0), ("3000", 0, 100));
        using var other = await _db.CreateTenantAsync("globex");
        await Entry(other, D(2026, 1, 5), "Globex investment", true, ("1000", 999_999, 0), ("3000", 0, 999_999));

        var r = await _t.BalanceSheets.BuildAsync(2026, 2026);

        Assert.Equal("acme Inc", r.OrganizationName);
        Assert.Equal(100m, r.Totals[0].Assets);
    }

    [Fact]
    public async Task Workbook_has_statement_and_review_sheets_with_problem_cells_highlighted()
    {
        await SeedHealthyBooksAsync();
        await Post(D(2026, 3, 1), "Big expense", ("6000", 20_000, 0), ("1000", 0, 20_000)); // cash and equity go negative in 2026

        var file = await _t.BalanceSheets.ExportXlsxAsync(2024, 2026);

        Assert.Equal("acme-balance-sheet-2024-2026.xlsx", file.FileName);
        Assert.Equal(BalanceSheetService.XlsxContentType, file.ContentType);
        using var wb = new XLWorkbook(new MemoryStream(file.Content));
        Assert.Equal([BalanceSheetWorkbook.StatementSheet, BalanceSheetWorkbook.ReviewSheet], wb.Worksheets.Select(w => w.Name));

        var ws = wb.Worksheet(BalanceSheetWorkbook.StatementSheet);
        Assert.False(ws.ShowGridLines);
        Assert.Equal("acme Inc", ws.Cell(1, 1).GetString());
        Assert.StartsWith("Needs attention: 2 critical issues", ws.Cell(5, 1).GetString());
        Assert.Equal("2026\nto Jun 15", ws.Cell(7, 5).GetString());
        Assert.DoesNotContain(ws.CellsUsed(), c => c.HasFormula);

        var cashRow = ws.CellsUsed(c => c.GetString() == "Cash").Single().Address.RowNumber;
        Assert.Equal(12_500d, ws.Cell(cashRow, 3).GetDouble());
        var badCash = ws.Cell(cashRow, 5);
        Assert.Equal(-9_000d, badCash.GetDouble());
        Assert.Equal(XLColor.FromHtml("#FDE8E8"), badCash.Style.Fill.BackgroundColor);
        Assert.True(badCash.HasComment);
        Assert.Contains("Negative cash balance", badCash.GetComment().Text);
        Assert.False(ws.Cell(cashRow, 3).HasComment); // 2024 cash is fine
        Assert.Equal(BalanceSheetWorkbook.AmountFormat, badCash.Style.NumberFormat.Format);

        var grandTotal = ws.CellsUsed(c => c.GetString() == "Total liabilities and equity").Single().Address.RowNumber;
        Assert.Equal(12_500d, ws.Cell(grandTotal, 3).GetDouble());

        var review = wb.Worksheet(BalanceSheetWorkbook.ReviewSheet);
        Assert.Equal("Critical", review.Cell(5, 1).GetString());
        var titles = review.Column(3).CellsUsed().Select(c => c.GetString()).ToList();
        Assert.Contains("Negative cash balance", titles);
        Assert.Contains("Liabilities exceed assets", titles);
        Assert.Contains("Net loss", titles);
    }

    [Fact]
    public async Task Workbook_reports_no_problems_for_healthy_books()
    {
        await Post(D(2025, 3, 1), "Owner investment", ("1000", 5_000, 0), ("3000", 0, 5_000));
        await Post(D(2025, 4, 1), "Sales", ("1000", 2_000, 0), ("4000", 0, 2_000));

        var file = await _t.BalanceSheets.ExportXlsxAsync(2025, 2025);

        Assert.Equal("acme-balance-sheet-2025.xlsx", file.FileName);
        using var wb = new XLWorkbook(new MemoryStream(file.Content));
        Assert.StartsWith("No major problems found", wb.Worksheet(BalanceSheetWorkbook.StatementSheet).Cell(5, 1).GetString());
        Assert.Equal("No major problems found.", wb.Worksheet(BalanceSheetWorkbook.ReviewSheet).Cell(5, 1).GetString());
    }

    [Fact]
    public async Task Account_names_that_look_like_formulas_are_written_as_plain_text()
    {
        await _t.Accounts.CreateAsync(new UpsertAccountRequest("1600", "=HYPERLINK(\"http://evil.test\",\"x\")", AccountType.Asset, null));
        await Post(D(2026, 1, 5), "Purchase", ("1600", 100, 0), ("3000", 0, 100));

        var file = await _t.BalanceSheets.ExportXlsxAsync(2026, 2026);

        using var wb = new XLWorkbook(new MemoryStream(file.Content));
        var cell = wb.Worksheet(BalanceSheetWorkbook.StatementSheet).CellsUsed(c => c.GetString().StartsWith("=HYPERLINK")).Single();
        Assert.False(cell.HasFormula);
        Assert.Equal(XLDataType.Text, cell.DataType);
    }
}
