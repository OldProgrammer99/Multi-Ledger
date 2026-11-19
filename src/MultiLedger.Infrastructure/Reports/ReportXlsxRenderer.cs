using System.Globalization;
using ClosedXML.Excel;

namespace MultiLedger.Infrastructure.Reports;

/// <summary>
/// Renders any <see cref="FinancialReport"/> as a clean, print-ready Excel workbook: the statement on the first
/// sheet (problem figures highlighted, with notes) and a Review sheet listing findings and the checks performed.
/// Values are numbers, not formulas, so they match the app exactly and show correctly in previewers.
/// </summary>
public static class ReportXlsxRenderer
{
    public const string ReviewSheet = "Review";
    public const string AmountFormat = "#,##0.00_);(#,##0.00);\"–\"_)";
    public const string PercentFormat = "0.0%_);(0.0%);\"–\"_)";
    public const int HeaderRow = 7;
    public const int FirstValueColumn = 3;

    private static readonly XLColor Ink = XLColor.FromHtml("#1F2937");
    private static readonly XLColor Muted = XLColor.FromHtml("#6B7280");
    private static readonly XLColor Rule = XLColor.FromHtml("#9CA3AF");
    private static readonly XLColor Hairline = XLColor.FromHtml("#E5E7EB");
    internal static readonly XLColor CriticalFill = XLColor.FromHtml("#FDE8E8");
    private static readonly XLColor CriticalInk = XLColor.FromHtml("#9B1C1C");
    private static readonly XLColor WarningFill = XLColor.FromHtml("#FEF3C7");
    private static readonly XLColor WarningInk = XLColor.FromHtml("#92400E");
    private static readonly XLColor OkFill = XLColor.FromHtml("#E7F6EC");
    private static readonly XLColor OkInk = XLColor.FromHtml("#1E6B3A");

    public static string SheetName(FinancialReport r) => r.Kind switch
    {
        ReportKind.BalanceSheet => "Balance Sheet",
        ReportKind.IncomeStatement => "Income Statement",
        ReportKind.ProfitAndLoss => "Profit and Loss",
        _ => "Cash Flows",
    };

    public static byte[] Render(FinancialReport report)
    {
        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Calibri";
        wb.Style.Font.FontSize = 11;
        wb.Style.Font.FontColor = Ink;
        wb.Properties.Title = $"{report.OrganizationName} {report.Title.ToLowerInvariant()}";
        wb.Properties.Author = "MultiLedger";
        wb.Properties.Company = report.OrganizationName;

        WriteStatement(wb.Worksheets.Add(SheetName(report)), report);
        WriteReview(wb.Worksheets.Add(ReviewSheet), report);
        wb.Worksheet(1).SetTabActive();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void WriteStatement(IXLWorksheet ws, FinancialReport report)
    {
        var lastCol = FirstValueColumn + report.Columns.Count - 1;
        ws.ShowGridLines = false;
        ws.Column(1).Width = 8;
        ws.Column(2).Width = 46;
        for (var c = FirstValueColumn; c <= lastCol; c++)
            ws.Column(c).Width = report.Columns[c - FirstValueColumn].Kind == ColumnKind.Percent ? 11 : 15;

        Text(ws.Cell(1, 1), report.OrganizationName).Style.Font.SetBold().Font.SetFontSize(16);
        Text(ws.Cell(2, 1), report.Title).Style.Font.SetFontSize(13).Font.SetFontColor(Muted);
        Text(ws.Cell(3, 1), $"{report.PeriodDescription}  ·  US dollars").Style.Font.SetFontSize(10).Font.SetFontColor(Muted);

        var banner = ws.Range(5, 1, 5, Math.Max(lastCol, 4)).Merge();
        var (fill, ink, message) = Banner(report);
        banner.Value = message;
        banner.Style.Fill.SetBackgroundColor(fill).Font.SetFontColor(ink).Font.SetBold()
            .Alignment.SetVertical(XLAlignmentVerticalValues.Center).Alignment.SetIndent(1).Alignment.SetWrapText(true);
        ws.Row(5).Height = 30;

        Text(ws.Cell(HeaderRow, 1), "Code");
        Text(ws.Cell(HeaderRow, 2), "Account");
        var twoLine = report.Columns.Any(c => c.SubHeader is not null);
        for (var i = 0; i < report.Columns.Count; i++)
        {
            var col = report.Columns[i];
            Text(ws.Cell(HeaderRow, FirstValueColumn + i), col.SubHeader is null ? col.Header : $"{col.Header}\n{col.SubHeader}")
                .Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right).Alignment.SetWrapText(true);
        }
        ws.Range(HeaderRow, 1, HeaderRow, lastCol).Style.Font.SetBold().Font.SetFontSize(10).Font.SetFontColor(Muted)
            .Alignment.SetVertical(XLAlignmentVerticalValues.Bottom).Border.SetBottomBorder(XLBorderStyleValues.Thin).Border.SetBottomBorderColor(Rule);
        if (twoLine || report.Columns.Any(c => c.Header.Length > 14)) ws.Row(HeaderRow).Height = 30;

        var highlights = report.Findings.Where(f => f.RowKey is not null && f.Column is not null)
            .GroupBy(f => (f.RowKey!, f.Column!.Value)).ToDictionary(g => g.Key, g => g.ToList());

        var row = HeaderRow + 1;
        var first = true;
        foreach (var r in report.Rows)
        {
            if (r.Style == ReportRowStyle.Section && !first) row++;
            first = false;
            var label = Text(ws.Cell(row, 2), r.Label);
            var line = ws.Range(row, 2, row, lastCol); // rules start at the account name, not the code column
            switch (r.Style)
            {
                case ReportRowStyle.Section:
                    label.Style.Font.SetBold().Font.SetFontSize(12);
                    break;
                case ReportRowStyle.Group:
                    label.Style.Font.SetBold();
                    break;
                case ReportRowStyle.Line:
                    if (r.Code is not null) Text(ws.Cell(row, 1), r.Code).Style.Font.SetFontColor(Muted);
                    label.Style.Alignment.SetIndent(1);
                    if (r.IsCalculated) label.Style.Font.SetItalic().Font.SetFontColor(Muted);
                    break;
                case ReportRowStyle.Subtotal:
                    label.Style.Alignment.SetIndent(1);
                    line.Style.Font.SetBold();
                    ws.Range(row, FirstValueColumn, row, lastCol).Style.Border.SetTopBorder(XLBorderStyleValues.Thin).Border.SetTopBorderColor(Rule);
                    break;
                case ReportRowStyle.Total:
                    line.Style.Font.SetBold().Border.SetTopBorder(XLBorderStyleValues.Thin).Border.SetTopBorderColor(Rule);
                    break;
                case ReportRowStyle.GrandTotal:
                    line.Style.Font.SetBold().Font.SetFontSize(12).Border.SetTopBorder(XLBorderStyleValues.Thin).Border.SetTopBorderColor(Rule)
                        .Border.SetBottomBorder(XLBorderStyleValues.Double).Border.SetBottomBorderColor(Ink);
                    break;
                case ReportRowStyle.Check:
                    line.Style.Font.SetFontSize(9).Font.SetFontColor(Muted);
                    label.Style.Alignment.SetIndent(1);
                    break;
            }
            for (var i = 0; i < r.Values.Count; i++)
            {
                if (r.Values[i] is not { } v) continue;
                var cell = ws.Cell(row, FirstValueColumn + i);
                cell.Value = v;
                cell.Style.NumberFormat.SetFormat(r.IsPercent || report.Columns[i].Kind == ColumnKind.Percent ? PercentFormat : AmountFormat);
                if (r.IsCalculated && r.Style == ReportRowStyle.Line) cell.Style.Font.SetItalic();
                if (r.Key is not null && highlights.TryGetValue((r.Key, i), out var found)) Highlight(cell, found);
            }
            row++;
        }

        row++;
        foreach (var note in report.Notes.Append(Generated(report)))
            Text(ws.Cell(row++, 1), note).Style.Font.SetFontSize(9).Font.SetFontColor(Muted).Font.SetItalic();

        ws.SheetView.Freeze(HeaderRow, 2);
        PageSetup(ws, report, report.Columns.Count > 4 ? XLPageOrientation.Landscape : XLPageOrientation.Portrait);
        ws.PageSetup.SetRowsToRepeatAtTop(HeaderRow, HeaderRow);
        ws.PageSetup.SetColumnsToRepeatAtLeft(1, 2);
        if (report.Findings.Count > 0) ws.SetTabColor(report.CriticalCount > 0 ? CriticalInk : WarningInk);
    }

    private static void WriteReview(IXLWorksheet ws, FinancialReport report)
    {
        ws.ShowGridLines = false;
        ws.Column(1).Width = 11;
        ws.Column(2).Width = 18;
        ws.Column(3).Width = 34;
        ws.Column(4).Width = 70;
        ws.Column(5).Width = 16;
        Text(ws.Cell(1, 1), "Review").Style.Font.SetBold().Font.SetFontSize(16);
        Text(ws.Cell(2, 1), $"{report.OrganizationName}  ·  {report.Title}  ·  {report.PeriodDescription}").Style.Font.SetFontSize(10).Font.SetFontColor(Muted);

        const int header = 4;
        string[] headers = ["Severity", "Period", "Issue", "Details", "Amount"];
        for (var i = 0; i < headers.Length; i++) Text(ws.Cell(header, i + 1), headers[i]);
        ws.Cell(header, 5).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
        ws.Range(header, 1, header, 5).Style.Font.SetBold().Font.SetFontSize(10).Font.SetFontColor(Muted)
            .Border.SetBottomBorder(XLBorderStyleValues.Thin).Border.SetBottomBorderColor(Rule);

        var row = header + 1;
        if (report.Findings.Count == 0)
        {
            var ok = ws.Range(row, 1, row, 5).Merge();
            ok.Value = "No problems found.";
            ok.Style.Fill.SetBackgroundColor(OkFill).Font.SetFontColor(OkInk).Font.SetBold().Alignment.SetIndent(1).Alignment.SetVertical(XLAlignmentVerticalValues.Center);
            ws.Row(row++).Height = 22;
        }
        foreach (var f in report.Findings)
        {
            var critical = f.Severity == FindingSeverity.Critical;
            Text(ws.Cell(row, 1), critical ? "Critical" : "Warning").Style.Font.SetBold().Font.SetFontColor(critical ? CriticalInk : WarningInk);
            Text(ws.Cell(row, 2), f.Period);
            Text(ws.Cell(row, 3), f.Title).Style.Font.SetBold();
            Text(ws.Cell(row, 4), f.Detail);
            if (f.Amount is { } amount)
            {
                ws.Cell(row, 5).Value = amount;
                ws.Cell(row, 5).Style.NumberFormat.SetFormat(AmountFormat);
            }
            ws.Range(row, 1, row, 5).Style.Alignment.SetVertical(XLAlignmentVerticalValues.Top).Alignment.SetWrapText(true)
                .Border.SetBottomBorder(XLBorderStyleValues.Thin).Border.SetBottomBorderColor(Hairline);
            row++;
        }

        row += 2;
        Text(ws.Cell(row++, 1), "Checks performed").Style.Font.SetBold();
        foreach (var check in report.ChecksPerformed)
            Text(ws.Cell(row++, 1), $"•  {check}").Style.Font.SetFontColor(Muted).Font.SetFontSize(10);

        ws.SheetView.FreezeRows(header);
        PageSetup(ws, report, XLPageOrientation.Landscape);
        if (report.Findings.Count > 0) ws.SetTabColor(report.CriticalCount > 0 ? CriticalInk : WarningInk);
    }

    internal static (XLColor Fill, XLColor Ink, string Message) Banner(FinancialReport r) =>
        r.CriticalCount > 0
            ? (CriticalFill, CriticalInk, $"Needs attention: {Count(r.CriticalCount, "critical issue")}{(r.WarningCount > 0 ? $" and {Count(r.WarningCount, "warning")}" : "")}. Problem figures are highlighted; details are on the Review sheet.")
            : r.WarningCount > 0
                ? (WarningFill, WarningInk, $"Review suggested: {Count(r.WarningCount, "warning")}. Highlighted figures are explained on the Review sheet.")
                : (OkFill, OkInk, "No problems found. The checks performed are listed on the Review sheet.");

    private static void Highlight(IXLCell cell, List<ReportFinding> findings)
    {
        var critical = findings.Any(f => f.Severity == FindingSeverity.Critical);
        cell.Style.Fill.SetBackgroundColor(critical ? CriticalFill : WarningFill).Font.SetFontColor(critical ? CriticalInk : WarningInk).Font.SetBold();
        var comment = cell.CreateComment();
        comment.Author = "MultiLedger";
        comment.AddText(string.Join("\n\n", findings.Select(f => $"{f.Title}: {f.Detail}")));
        comment.Style.Size.SetAutomaticSize();
    }

    private static void PageSetup(IXLWorksheet ws, FinancialReport report, XLPageOrientation orientation)
    {
        ws.PageSetup.PageOrientation = orientation;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.CenterHorizontally = true;
        ws.PageSetup.Margins.SetLeft(0.5).SetRight(0.5).SetTop(0.6).SetBottom(0.6);
        ws.PageSetup.Footer.Left.AddText($"{report.OrganizationName} · {report.Title}".Replace("&", "&&")); // "&" starts a footer code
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

    internal static string Generated(FinancialReport r) =>
        $"Generated by MultiLedger on {FinancialReport.LongDate(DateOnly.FromDateTime(r.GeneratedUtc))} at {r.GeneratedUtc.ToString("HH:mm", CultureInfo.InvariantCulture)} UTC.";

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";
}
