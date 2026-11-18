using System.Globalization;
using ClosedXML.Excel;

namespace MultiLedger.Infrastructure.Reports;

/// <summary>
/// Renders a <see cref="BalanceSheetReport"/> as a clean, print-ready Excel workbook:
/// a "Balance Sheet" sheet with problem cells highlighted, and a "Review" sheet listing every
/// finding and the checks performed. Values are written as numbers (not formulas) so they match
/// the app exactly and display correctly in previewers that don't calculate.
/// </summary>
public static class BalanceSheetWorkbook
{
    public const string StatementSheet = "Balance Sheet";
    public const string ReviewSheet = "Review";

    // Palette: near-black text, grey secondary text and rules, soft fills for problems.
    private static readonly XLColor Ink = XLColor.FromHtml("#1F2937");
    private static readonly XLColor Muted = XLColor.FromHtml("#6B7280");
    private static readonly XLColor Rule = XLColor.FromHtml("#9CA3AF");
    private static readonly XLColor Hairline = XLColor.FromHtml("#E5E7EB");
    private static readonly XLColor CriticalFill = XLColor.FromHtml("#FDE8E8");
    private static readonly XLColor CriticalInk = XLColor.FromHtml("#9B1C1C");
    private static readonly XLColor WarningFill = XLColor.FromHtml("#FEF3C7");
    private static readonly XLColor WarningInk = XLColor.FromHtml("#92400E");
    private static readonly XLColor OkFill = XLColor.FromHtml("#E7F6EC");
    private static readonly XLColor OkInk = XLColor.FromHtml("#1E6B3A");

    /// <summary>Accounting style: thousands separators, negatives in parentheses, zero as a dash.</summary>
    public const string AmountFormat = "#,##0.00_);(#,##0.00);\"–\"_)";

    private const int CodeCol = 1;
    private const int NameCol = 2;
    private const int FirstAmountCol = 3;
    private const int HeaderRow = 7;

    public static byte[] Build(BalanceSheetReport report)
    {
        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Calibri";
        wb.Style.Font.FontSize = 11;
        wb.Style.Font.FontColor = Ink;
        wb.Properties.Title = $"{report.OrganizationName} balance sheet";
        wb.Properties.Author = "MultiLedger";
        wb.Properties.Company = report.OrganizationName;

        WriteStatement(wb.Worksheets.Add(StatementSheet), report);
        WriteReview(wb.Worksheets.Add(ReviewSheet), report);
        wb.Worksheet(StatementSheet).SetTabActive();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void WriteStatement(IXLWorksheet ws, BalanceSheetReport report)
    {
        var periods = report.Periods;
        var lastCol = FirstAmountCol + periods.Count - 1;
        ws.ShowGridLines = false;
        ws.Column(CodeCol).Width = 8;
        ws.Column(NameCol).Width = 42;
        for (var c = FirstAmountCol; c <= lastCol; c++) ws.Column(c).Width = 17;

        // ---- Title block ----
        Text(ws.Cell(1, CodeCol), report.OrganizationName).Style.Font.SetBold().Font.SetFontSize(16);
        Text(ws.Cell(2, CodeCol), "Balance Sheet").Style.Font.SetFontSize(13).Font.SetFontColor(Muted);
        var range = periods.Count == 1 ? $"{periods[0].Year}" : $"{periods[0].Year}–{periods[^1].Year}";
        var subtitle = $"As of December 31, {range}  ·  US dollars";
        var partial = periods.FirstOrDefault(p => p.IsPartialYear);
        if (partial is not null) subtitle += $"  ·  {partial.Year} figures are to {LongDate(partial.AsOf)}";
        Text(ws.Cell(3, CodeCol), subtitle).Style.Font.SetFontSize(10).Font.SetFontColor(Muted);

        // ---- Status banner ----
        var banner = ws.Range(5, CodeCol, 5, lastCol).Merge();
        var (fill, ink, message) = report.CriticalCount > 0
            ? (CriticalFill, CriticalInk, $"Needs attention: {Count(report.CriticalCount, "critical issue")}{(report.WarningCount > 0 ? $" and {Count(report.WarningCount, "warning")}" : "")}. Problem figures are highlighted; details are on the Review sheet.")
            : report.WarningCount > 0
                ? (WarningFill, WarningInk, $"Review suggested: {Count(report.WarningCount, "warning")}. Highlighted figures are explained on the Review sheet.")
                : (OkFill, OkInk, "No major problems found. The checks performed are listed on the Review sheet.");
        banner.Value = message;
        banner.Style.Fill.SetBackgroundColor(fill).Font.SetFontColor(ink).Font.SetBold()
            .Alignment.SetVertical(XLAlignmentVerticalValues.Center).Alignment.SetIndent(1).Alignment.SetWrapText(true);
        ws.Row(5).Height = 30;

        // ---- Column headers ----
        Text(ws.Cell(HeaderRow, CodeCol), "Code");
        Text(ws.Cell(HeaderRow, NameCol), "Account");
        for (var i = 0; i < periods.Count; i++)
        {
            var p = periods[i];
            Text(ws.Cell(HeaderRow, FirstAmountCol + i), p.IsPartialYear ? $"{p.Year}\nto {p.AsOf.ToString("MMM d", CultureInfo.InvariantCulture)}" : $"{p.Year}")
                .Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right).Alignment.SetWrapText(true);
        }
        var header = ws.Range(HeaderRow, CodeCol, HeaderRow, lastCol);
        header.Style.Font.SetBold().Font.SetFontSize(10).Font.SetFontColor(Muted)
            .Alignment.SetVertical(XLAlignmentVerticalValues.Bottom)
            .Border.SetBottomBorder(XLBorderStyleValues.Thin).Border.SetBottomBorderColor(Rule);
        if (partial is not null) ws.Row(HeaderRow).Height = 30;

        // ---- Body ----
        var highlights = report.Findings.Where(f => f.RowKey is not null)
            .GroupBy(f => (f.RowKey!, YearIndex(report, f.Year)))
            .ToDictionary(g => g.Key, g => g.ToList());

        var row = HeaderRow + 2;
        void Section(string title, BalanceSheetSection section, string totalLabel, string totalKey, Func<BalanceSheetTotals, decimal> total)
        {
            Text(ws.Cell(row, NameCol), title).Style.Font.SetBold().Font.SetFontSize(12);
            row++;
            foreach (var r in report.RowsIn(section))
            {
                if (r.Code is not null) Text(ws.Cell(row, CodeCol), r.Code).Style.Font.SetFontColor(Muted);
                var name = Text(ws.Cell(row, NameCol), r.Name);
                name.Style.Alignment.SetIndent(1);
                if (r.IsComputed) name.Style.Font.SetItalic().Font.SetFontColor(Muted);
                Amounts(row, r.Key, r.Amounts);
                row++;
            }
            Text(ws.Cell(row, NameCol), totalLabel);
            Amounts(row, totalKey, report.Totals.Select(total).ToList());
            var totalRow = ws.Range(row, CodeCol, row, lastCol);
            totalRow.Style.Font.SetBold().Border.SetTopBorder(XLBorderStyleValues.Thin).Border.SetTopBorderColor(Rule);
            row += 2;
        }

        void Amounts(int r, string key, IReadOnlyList<decimal> amounts)
        {
            for (var i = 0; i < amounts.Count; i++)
            {
                var cell = ws.Cell(r, FirstAmountCol + i);
                cell.Value = amounts[i];
                cell.Style.NumberFormat.SetFormat(AmountFormat);
                if (highlights.TryGetValue((key, i), out var found)) Highlight(cell, found);
            }
        }

        Section("Assets", BalanceSheetSection.Assets, "Total assets", BalanceSheetKeys.TotalAssets, t => t.Assets);
        Section("Liabilities", BalanceSheetSection.Liabilities, "Total liabilities", BalanceSheetKeys.TotalLiabilities, t => t.Liabilities);
        Section("Equity", BalanceSheetSection.Equity, "Total equity", BalanceSheetKeys.TotalEquity, t => t.Equity);

        // Grand total: liabilities + equity, closed with a double rule.
        row--;
        Text(ws.Cell(row, NameCol), "Total liabilities and equity");
        Amounts(row, "total-liabilities-equity", report.Totals.Select(t => t.LiabilitiesAndEquity).ToList());
        ws.Range(row, CodeCol, row, lastCol).Style.Font.SetBold().Font.SetFontSize(12)
            .Border.SetTopBorder(XLBorderStyleValues.Thin).Border.SetTopBorderColor(Rule)
            .Border.SetBottomBorder(XLBorderStyleValues.Double).Border.SetBottomBorderColor(Ink);
        row++;
        var check = Text(ws.Cell(row, NameCol), "Difference (should be zero)");
        check.Style.Font.SetFontColor(Muted).Font.SetFontSize(9).Alignment.SetIndent(1);
        ws.Range(row, FirstAmountCol, row, lastCol).Style.Font.SetFontSize(9).Font.SetFontColor(Muted);
        Amounts(row, BalanceSheetKeys.Difference, report.Totals.Select(t => t.Difference).ToList()); // highlight overrides the muted style

        // ---- Notes ----
        row += 2;
        foreach (var note in new[]
                 {
                     "Includes posted journal entries only. Negative amounts are shown in parentheses.",
                     "Prior years' net income and net income for the year are calculated from revenue and expense accounts.",
                     $"Generated by MultiLedger on {LongDate(DateOnly.FromDateTime(report.GeneratedUtc))} at {report.GeneratedUtc.ToString("HH:mm", CultureInfo.InvariantCulture)} UTC.",
                 })
        {
            Text(ws.Cell(row++, CodeCol), note).Style.Font.SetFontSize(9).Font.SetFontColor(Muted).Font.SetItalic();
        }

        ws.SheetView.FreezeRows(HeaderRow);
        PageSetup(ws, report, XLPageOrientation.Portrait);
        ws.PageSetup.SetRowsToRepeatAtTop(HeaderRow, HeaderRow);
        if (report.Findings.Count > 0) ws.SetTabColor(report.CriticalCount > 0 ? CriticalInk : WarningInk);
    }

    private static void WriteReview(IXLWorksheet ws, BalanceSheetReport report)
    {
        ws.ShowGridLines = false;
        ws.Column(1).Width = 11;
        ws.Column(2).Width = 9;
        ws.Column(3).Width = 34;
        ws.Column(4).Width = 70;
        ws.Column(5).Width = 16;

        Text(ws.Cell(1, 1), "Review").Style.Font.SetBold().Font.SetFontSize(16);
        Text(ws.Cell(2, 1), $"{report.OrganizationName}  ·  problems found in the balance sheet").Style.Font.SetFontSize(10).Font.SetFontColor(Muted);

        const int headerRow = 4;
        string[] headers = ["Severity", "Year", "Issue", "Details", "Amount"];
        for (var i = 0; i < headers.Length; i++) Text(ws.Cell(headerRow, i + 1), headers[i]);
        ws.Cell(headerRow, 5).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
        ws.Range(headerRow, 1, headerRow, 5).Style.Font.SetBold().Font.SetFontSize(10).Font.SetFontColor(Muted)
            .Border.SetBottomBorder(XLBorderStyleValues.Thin).Border.SetBottomBorderColor(Rule);

        var row = headerRow + 1;
        if (report.Findings.Count == 0)
        {
            var ok = ws.Range(row, 1, row, 5).Merge();
            ok.Value = "No major problems found.";
            ok.Style.Fill.SetBackgroundColor(OkFill).Font.SetFontColor(OkInk).Font.SetBold().Alignment.SetIndent(1);
            ws.Row(row).Height = 22;
            ok.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
            row++;
        }
        foreach (var f in report.Findings)
        {
            var critical = f.Severity == FindingSeverity.Critical;
            var severity = Text(ws.Cell(row, 1), critical ? "Critical" : "Warning");
            severity.Style.Font.SetFontColor(critical ? CriticalInk : WarningInk).Font.SetBold();
            ws.Cell(row, 2).Value = f.Year;
            ws.Cell(row, 2).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
            Text(ws.Cell(row, 3), f.Title).Style.Font.SetBold();
            Text(ws.Cell(row, 4), f.Detail);
            if (f.Amount is { } amount)
            {
                ws.Cell(row, 5).Value = amount;
                ws.Cell(row, 5).Style.NumberFormat.SetFormat(AmountFormat);
            }
            var line = ws.Range(row, 1, row, 5);
            line.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Top).Alignment.SetWrapText(true)
                .Border.SetBottomBorder(XLBorderStyleValues.Thin).Border.SetBottomBorderColor(Hairline);
            row++;
        }

        row += 2;
        Text(ws.Cell(row++, 1), "Checks performed for each year").Style.Font.SetBold();
        foreach (var check in new[]
                 {
                     "Assets equal liabilities plus equity (critical)",
                     "Liabilities don't exceed assets, so equity isn't negative (critical)",
                     "Cash isn't negative (critical)",
                     "Asset and liability accounts carry their normal balances (warning)",
                     "Net income for the year isn't a loss (warning)",
                     "Cash and receivables cover liabilities (warning)",
                     "No unposted draft journal entries are dated in the year (warning)",
                     $"No invoices are more than {BalanceSheetService.SeriouslyOverdueDays} days overdue; checked for a period ending today (warning)",
                 })
        {
            Text(ws.Cell(row++, 1), $"•  {check}").Style.Font.SetFontColor(Muted).Font.SetFontSize(10);
        }

        ws.SheetView.FreezeRows(headerRow);
        PageSetup(ws, report, XLPageOrientation.Landscape);
        if (report.Findings.Count > 0) ws.SetTabColor(report.CriticalCount > 0 ? CriticalInk : WarningInk);
    }

    private static void Highlight(IXLCell cell, List<BalanceSheetFinding> findings)
    {
        var critical = findings.Any(f => f.Severity == FindingSeverity.Critical);
        cell.Style.Fill.SetBackgroundColor(critical ? CriticalFill : WarningFill)
            .Font.SetFontColor(critical ? CriticalInk : WarningInk).Font.SetBold();
        var comment = cell.CreateComment();
        comment.Author = "MultiLedger";
        comment.AddText(string.Join("\n\n", findings.Select(f => $"{f.Title}: {f.Detail}")));
        comment.Style.Size.SetAutomaticSize();
    }

    private static void PageSetup(IXLWorksheet ws, BalanceSheetReport report, XLPageOrientation orientation)
    {
        ws.PageSetup.PageOrientation = orientation;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.CenterHorizontally = true;
        ws.PageSetup.Margins.SetLeft(0.5).SetRight(0.5).SetTop(0.6).SetBottom(0.6);
        ws.PageSetup.Footer.Left.AddText(report.OrganizationName.Replace("&", "&&")); // "&" starts a header/footer code
        ws.PageSetup.Footer.Right.AddText("Page ");
        ws.PageSetup.Footer.Right.AddText(XLHFPredefinedText.PageNumber);
        ws.PageSetup.Footer.Right.AddText(" of ");
        ws.PageSetup.Footer.Right.AddText(XLHFPredefinedText.NumberOfPages);
    }

    /// <summary>Writes user-supplied text as a plain string (never a formula).</summary>
    private static IXLCell Text(IXLCell cell, string value)
    {
        cell.SetValue(value);
        return cell;
    }

    private static int YearIndex(BalanceSheetReport report, int year) => report.Periods.ToList().FindIndex(p => p.Year == year);
    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";
    private static string LongDate(DateOnly d) => d.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
}
