using System.Text;
using ClosedXML.Excel;
using MultiLedger.Domain.Common;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Reports;
using MultiLedger.Tests.TestSupport;
using PdfSharp.Pdf.IO;
using Keys = MultiLedger.Infrastructure.Reports.FinancialReportService.Keys;

namespace MultiLedger.Tests.Unit;

/// <summary>Financial statements on a small, hand-checked set of books. "Today" is 2026-06-15.</summary>
public sealed class ReportTests : IAsyncLifetime, IDisposable
{
    private readonly TestDatabase _db = new();
    private TenantSession _t = null!;
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    public async Task InitializeAsync()
    {
        _t = await _db.CreateTenantAsync("acme");
        await Post(D(2025, 1, 2), "Owner investment", ("1000", 20_000, 0), ("3000", 0, 20_000));
        await Post(D(2025, 3, 1), "Sales", ("1000", 10_000, 0), ("4000", 0, 10_000));
        await Post(D(2025, 3, 5), "Materials", ("5000", 2_000, 0), ("1000", 0, 2_000));
        await Post(D(2026, 2, 1), "Truck on credit", ("1500", 15_000, 0), ("1000", 0, 5_000), ("2000", 0, 10_000));
        await Post(D(2026, 3, 1), "Sales on account", ("1100", 8_000, 0), ("4000", 0, 8_000));
        await Post(D(2026, 4, 1), "Wages", ("6100", 3_000, 0), ("1000", 0, 3_000));
        await Post(D(2026, 5, 1), "Collection", ("1000", 6_000, 0), ("1100", 0, 6_000));
    }

    public Task DisposeAsync() => Task.CompletedTask;
    public void Dispose()
    {
        _t.Dispose();
        _db.Dispose();
    }

    private async Task Post(DateOnly date, string memo, params (string Code, decimal Debit, decimal Credit)[] lines)
    {
        var input = new List<JournalLineInput>();
        foreach (var (code, debit, credit) in lines) input.Add(new JournalLineInput(await _t.AccountIdAsync(code), debit, credit, null));
        var draft = await _t.Journal.CreateDraftAsync(new UpsertJournalEntryRequest(date, memo, input));
        await _t.Journal.PostAsync(draft.Id);
    }

    private static ReportRow Row(FinancialReport r, string key) => r.Rows.Single(x => x.Key == key);
    private async Task<string> Account(string code) => Keys.Account(await _t.AccountIdAsync(code));

    [Fact]
    public async Task Balance_sheet_classifies_accounts_and_balances_each_period()
    {
        var r = await _t.Reports.BuildAsync(ReportKind.BalanceSheet, D(2025, 1, 1), D(2026, 6, 15), ReportColumns.Year);

        Assert.Equal(["Dec 31, 2025", "Jun 15, 2026"], r.Columns.Select(c => c.Header));
        Assert.Contains(r.Rows, x => x is { Style: ReportRowStyle.Group, Label: "Property and equipment" });
        Assert.Equal([28_000m, 43_000m], Row(r, Keys.TotalAssets).Values); // 2026: 26k cash + 2k receivables + 15k truck
        Assert.Equal([0m, 10_000m], Row(r, Keys.TotalLiabilities).Values);
        Assert.Equal([0m, 8_000m], Row(r, Keys.RetainedEarnings).Values);
        Assert.Equal([8_000m, 5_000m], Row(r, Keys.NetIncome).Values);
        Assert.All(Row(r, Keys.Difference).Values, v => Assert.Equal(0m, v));
        Assert.Equal(0, r.CriticalCount);
    }

    [Fact]
    public async Task Income_statement_compares_with_the_same_period_last_year()
    {
        var r = await _t.Reports.BuildAsync(ReportKind.IncomeStatement, D(2026, 1, 1), D(2026, 6, 15), ReportColumns.Month); // columns ignored

        Assert.Equal(5, r.Columns.Count);
        Assert.Equal([8_000m, 1m, 10_000m, -2_000m, -0.2m], Row(r, Keys.Revenue).Values);
        Assert.Equal([0m, 0m, 2_000m, -2_000m, -1m], Row(r, Keys.CostOfGoodsSold).Values);
        Assert.Equal([5_000m, 0.625m, 8_000m, -3_000m, -0.375m], Row(r, Keys.NetIncome).Values);
        Assert.Equal([0.625m, null, 0.8m, null, null], Row(r, Keys.NetMargin).Values);
        Assert.DoesNotContain(r.Findings, f => f.Title == "Revenue down sharply"); // down exactly 20%: warns only beyond 20%
    }

    [Fact]
    public async Task Profit_and_loss_splits_by_month_with_a_total()
    {
        var r = await _t.Reports.BuildAsync(ReportKind.ProfitAndLoss, D(2026, 1, 1), D(2026, 6, 15), ReportColumns.Month);

        Assert.Equal(["Jan 2026", "Feb 2026", "Mar 2026", "Apr 2026", "May 2026", "Jun 2026", "Total"], r.Columns.Select(c => c.Header));
        Assert.Equal("to Jun 15", r.Columns[5].SubHeader);
        Assert.Equal([0m, 0m, 8_000m, -3_000m, 0m, 0m, 5_000m], Row(r, Keys.NetIncome).Values);
        var loss = Assert.Single(r.Findings);
        Assert.Equal((3, "Net loss"), (loss.Column!.Value, loss.Title));
    }

    [Fact]
    public async Task Cash_flow_separates_operating_investing_and_financing_and_reconciles()
    {
        var r = await _t.Reports.BuildAsync(ReportKind.CashFlow, D(2026, 1, 1), D(2026, 6, 15), ReportColumns.Total);

        Assert.Equal([5_000m], Row(r, Keys.NetIncome).Values);
        Assert.Equal([-2_000m], Row(r, await Account("1100")).Values);   // receivables grew
        Assert.Equal([10_000m], Row(r, await Account("2000")).Values);   // payable for the truck (current liability)
        Assert.Equal([13_000m], Row(r, Keys.Operating).Values);
        Assert.Equal([-15_000m], Row(r, Keys.Investing).Values);         // truck
        Assert.Equal([0m], Row(r, Keys.Financing).Values);
        Assert.Equal([28_000m], Row(r, Keys.BeginningCash).Values);
        Assert.Equal([26_000m], Row(r, Keys.EndingCash).Values);
        Assert.Equal([0m], Row(r, Keys.Difference).Values);
    }

    [Theory]
    [InlineData(ReportColumns.Quarter, "Q4 2025|Q1 2026|Q2 2026")]
    [InlineData(ReportColumns.Year, "2025|2026")]
    [InlineData(ReportColumns.Total, "Total")]
    public void Splits_ranges_into_calendar_periods(ReportColumns columns, string expected)
    {
        var periods = ReportPeriod.Split(D(2025, 11, 10), D(2026, 5, 20), columns);
        Assert.Equal(expected.Split('|'), periods.Select(p => p.Header));
        Assert.Equal(D(2025, 11, 10), periods[0].Start);
        Assert.Equal(D(2026, 5, 20), periods[^1].End);
    }

    [Fact]
    public async Task Rejects_bad_ranges_and_too_many_pdf_columns()
    {
        await Assert.ThrowsAsync<DomainException>(() => _t.Reports.BuildAsync(ReportKind.ProfitAndLoss, D(2026, 2, 1), D(2026, 1, 1), null));
        await Assert.ThrowsAsync<DomainException>(() => _t.Reports.BuildAsync(ReportKind.ProfitAndLoss, D(2010, 1, 1), D(2026, 1, 1), null));
        await Assert.ThrowsAsync<DomainException>(() => _t.Reports.ExportAsync(ReportKind.ProfitAndLoss, D(2025, 1, 1), D(2026, 6, 1), ReportColumns.Month, ReportFormat.Pdf));
        Assert.NotEmpty((await _t.Reports.ExportAsync(ReportKind.ProfitAndLoss, D(2025, 1, 1), D(2026, 6, 1), ReportColumns.Month, ReportFormat.Xlsx)).Content);
    }

    [Fact]
    public async Task Csv_has_one_header_row_and_plain_numbers()
    {
        var file = await _t.Reports.ExportAsync(ReportKind.IncomeStatement, D(2026, 1, 1), D(2026, 6, 15), null, ReportFormat.Csv);
        var text = Encoding.UTF8.GetString(file.Content);
        Assert.StartsWith("﻿Section,Line type,Code,Account,", text);
        var lines = text.TrimStart('﻿').Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
        Assert.EndsWith("% of revenue (%),Jan 1 – Jun 15 2025,Change,% change (%)", lines[0].Replace("Jun 15, 2025", "Jun 15 2025").Replace("\"", ""));
        Assert.Contains("Summary,Total,,Net income,5000.00,62.50,8000.00,-3000.00,-37.50", lines);
        Assert.DoesNotContain(lines, l => l.Contains('$') || l.Contains("'-"));
    }

    [Fact]
    public async Task Pdf_and_excel_render_with_findings_highlighted()
    {
        var pdf = await _t.Reports.ExportAsync(ReportKind.ProfitAndLoss, D(2026, 1, 1), D(2026, 6, 15), ReportColumns.Month, ReportFormat.Pdf);
        Assert.Equal("acme-profit-and-loss-20260101-20260615.pdf", pdf.FileName);
        using (var doc = PdfReader.Open(new MemoryStream(pdf.Content), PdfDocumentOpenMode.Import))
            Assert.True(doc.PageCount >= 1);

        var xlsx = await _t.Reports.ExportAsync(ReportKind.ProfitAndLoss, D(2026, 1, 1), D(2026, 6, 15), ReportColumns.Month, ReportFormat.Xlsx);
        using var wb = new XLWorkbook(new MemoryStream(xlsx.Content));
        Assert.Equal(["Profit and Loss", ReportXlsxRenderer.ReviewSheet], wb.Worksheets.Select(w => w.Name));
        var ws = wb.Worksheet(1);
        Assert.False(ws.ShowGridLines);
        Assert.DoesNotContain(ws.CellsUsed(), c => c.HasFormula);
        var netRow = ws.CellsUsed(c => c.GetString() == "Net income").Single().Address.RowNumber;
        var april = ws.Cell(netRow, ReportXlsxRenderer.FirstValueColumn + 3);
        Assert.Equal(-3_000d, april.GetDouble());
        Assert.True(april.HasComment);
        Assert.StartsWith("Review suggested: 1 warning", ws.Cell(5, 1).GetString());
        Assert.Equal("Net loss", wb.Worksheet(ReportXlsxRenderer.ReviewSheet).Cell(5, 3).GetString());
    }

    [Fact]
    public async Task Reports_contain_only_the_requesting_organizations_data()
    {
        using var other = await _db.CreateTenantAsync("globex");
        var r = await other.Reports.BuildAsync(ReportKind.BalanceSheet, D(2026, 1, 1), D(2026, 6, 15), ReportColumns.Total);
        Assert.Equal([0m], Row(r, Keys.TotalAssets).Values);
        Assert.Equal("globex Inc", r.OrganizationName);
    }
}
