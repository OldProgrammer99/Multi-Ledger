using System.Globalization;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace MultiLedger.Infrastructure.Reports;

/// <summary>
/// Renders any <see cref="FinancialReport"/> as a print-ready US Letter PDF: title block, status banner, the
/// statement with clean rules and highlighted problem figures, notes, and a review section. Uses PDFsharp/MigraDoc
/// 6.2.4 (the last MIT-licensed release) with the Carlito font embedded, so output is identical on any server.
/// </summary>
public static class ReportPdfRenderer
{
    private static readonly Color Ink = new(0x1F, 0x29, 0x37);
    private static readonly Color Muted = new(0x6B, 0x72, 0x80);
    private static readonly Color Rule = new(0x9C, 0xA3, 0xAF);
    private static readonly Color Hairline = new(0xE5, 0xE7, 0xEB);
    private static readonly Color CriticalFill = new(0xFD, 0xE8, 0xE8);
    private static readonly Color CriticalInk = new(0x9B, 0x1C, 0x1C);
    private static readonly Color WarningFill = new(0xFE, 0xF3, 0xC7);
    private static readonly Color WarningInk = new(0x92, 0x40, 0x0E);
    private static readonly Color OkFill = new(0xE7, 0xF6, 0xEC);
    private static readonly Color OkInk = new(0x1E, 0x6B, 0x3A);
    private static readonly CultureInfo Usd = CultureInfo.GetCultureInfo("en-US");
    private static readonly object FontLock = new();

    public static byte[] Render(FinancialReport report)
    {
        EnsureFonts();
        var n = report.Columns.Count;
        var landscape = n > 4;
        var compact = n > 8;          // many columns: smaller type and whole dollars
        var fontSize = n <= 4 ? 9.5 : compact ? 7.5 : 8.5;
        var pageWidth = landscape ? 11.0 : 8.5;
        var margin = landscape ? 0.55 : 0.75;
        var hasCodes = report.Rows.Any(r => r.Code is not null);
        var codeWidth = hasCodes ? (compact ? 0.42 : 0.5) : 0;
        var available = pageWidth - 2 * margin;
        var valueWidth = Math.Min(n <= 4 ? 1.15 : 0.95, (available - codeWidth - (compact ? 1.7 : 2.2)) / n);
        var labelWidth = available - codeWidth - valueWidth * n;

        var doc = new Document();
        doc.Info.Title = $"{report.OrganizationName} — {report.Title}";
        doc.Info.Author = "MultiLedger";
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = "Carlito";
        normal.Font.Size = fontSize;
        normal.Font.Color = Ink;

        var section = doc.AddSection();
        var setup = section.PageSetup;
        setup.PageWidth = Unit.FromInch(pageWidth);
        setup.PageHeight = Unit.FromInch(landscape ? 8.5 : 11);
        setup.LeftMargin = setup.RightMargin = Unit.FromInch(margin);
        setup.TopMargin = Unit.FromInch(0.6);
        setup.BottomMargin = Unit.FromInch(0.7);
        setup.FooterDistance = Unit.FromInch(0.35);

        // ---- footer ----
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 7.5;
        footer.Format.Font.Color = Muted;
        footer.Format.TabStops.AddTabStop(Unit.FromInch(available), TabAlignment.Right);
        footer.AddText($"{report.OrganizationName} · {report.Title} · {Generated(report)}");
        footer.AddTab();
        footer.AddText("Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();

        // ---- title block ----
        Para(section, report.OrganizationName, 16, bold: true);
        Para(section, report.Title, 13, color: Muted).Format.SpaceBefore = Unit.FromPoint(1);
        Para(section, $"{report.PeriodDescription}  ·  US dollars", 9, color: Muted).Format.SpaceBefore = Unit.FromPoint(2);

        var (fill, ink, message) = BannerText(report);
        var banner = section.AddTable();
        banner.Format.SpaceBefore = Unit.FromPoint(10);
        banner.AddColumn(Unit.FromInch(available));
        var bannerRow = banner.AddRow();
        bannerRow.Shading.Color = fill;
        bannerRow.TopPadding = bannerRow.BottomPadding = Unit.FromPoint(5);
        var bannerText = bannerRow.Cells[0].AddParagraph(message);
        bannerText.Format.Font.Bold = true;
        bannerText.Format.Font.Color = ink;
        bannerText.Format.Font.Size = 9;
        bannerText.Format.LeftIndent = Unit.FromPoint(4);
        section.AddParagraph().Format.SpaceAfter = Unit.FromPoint(8);

        // ---- statement ----
        var table = section.AddTable();
        table.Borders.Width = 0;
        table.LeftPadding = table.RightPadding = Unit.FromPoint(2);
        if (hasCodes) table.AddColumn(Unit.FromInch(codeWidth));
        table.AddColumn(Unit.FromInch(labelWidth));
        for (var i = 0; i < n; i++) table.AddColumn(Unit.FromInch(valueWidth)).Format.Alignment = ParagraphAlignment.Right;
        var first = hasCodes ? 1 : 0;   // index of the label column
        var values = first + 1;         // index of the first value column

        var head = table.AddRow();
        head.HeadingFormat = true;
        head.Format.Font.Bold = true;
        head.Format.Font.Size = fontSize - 1;
        head.Format.Font.Color = Muted;
        head.VerticalAlignment = VerticalAlignment.Bottom;
        head.BottomPadding = Unit.FromPoint(3);
        head.Borders.Bottom.Width = 0.75;
        head.Borders.Bottom.Color = Rule;
        if (hasCodes) head.Cells[0].AddParagraph("Code");
        head.Cells[first].AddParagraph("Account");
        for (var i = 0; i < n; i++)
        {
            var c = report.Columns[i];
            var p = head.Cells[values + i].AddParagraph(c.Header);
            if (c.SubHeader is not null) { p.AddLineBreak(); p.AddText(c.SubHeader); }
        }

        var highlights = report.Findings.Where(f => f.RowKey is not null && f.Column is not null)
            .GroupBy(f => (f.RowKey!, f.Column!.Value)).ToDictionary(g => g.Key, g => g.Max(f => f.Severity == FindingSeverity.Critical));

        var firstSection = true;
        foreach (var r in report.Rows)
        {
            var row = table.AddRow();
            row.TopPadding = Unit.FromPoint(1.5);
            row.BottomPadding = Unit.FromPoint(1.5);
            var label = row.Cells[first].AddParagraph(r.Label);
            switch (r.Style)
            {
                case ReportRowStyle.Section:
                    row.TopPadding = Unit.FromPoint(firstSection ? 6 : 12);
                    row.Format.Font.Bold = true;
                    row.Format.Font.Size = fontSize + 1.5;
                    row.KeepWith = 1;
                    firstSection = false;
                    break;
                case ReportRowStyle.Group:
                    row.TopPadding = Unit.FromPoint(4);
                    row.Format.Font.Bold = true;
                    row.KeepWith = 1;
                    break;
                case ReportRowStyle.Line:
                    label.Format.LeftIndent = Unit.FromPoint(9);
                    if (r.IsCalculated) { row.Format.Font.Italic = true; label.Format.Font.Color = Muted; }
                    if (hasCodes && r.Code is not null)
                    {
                        var code = row.Cells[0].AddParagraph(r.Code);
                        code.Format.Font.Color = Muted;
                        code.Format.Font.Size = fontSize - 1;
                    }
                    break;
                case ReportRowStyle.Subtotal:
                    label.Format.LeftIndent = Unit.FromPoint(9);
                    row.Format.Font.Bold = true;
                    for (var i = 0; i < n; i++) TopRule(row.Cells[values + i], 0.5);
                    break;
                case ReportRowStyle.Total:
                    row.Format.Font.Bold = true;
                    for (var c = first; c < values + n; c++) TopRule(row.Cells[c], 0.75);
                    break;
                case ReportRowStyle.GrandTotal:
                    row.TopPadding = Unit.FromPoint(4);
                    row.Format.Font.Bold = true;
                    row.Format.Font.Size = fontSize + 1;
                    for (var c = first; c < values + n; c++)
                    {
                        TopRule(row.Cells[c], 0.75);
                        row.Cells[c].Borders.Bottom.Width = 1.75;
                        row.Cells[c].Borders.Bottom.Color = Ink;
                    }
                    break;
                case ReportRowStyle.Check:
                    row.Format.Font.Size = fontSize - 1.5;
                    row.Format.Font.Color = Muted;
                    label.Format.LeftIndent = Unit.FromPoint(9);
                    break;
            }

            for (var i = 0; i < n; i++)
            {
                if (r.Values[i] is not { } v) continue;
                var cell = row.Cells[values + i];
                var percent = r.IsPercent || report.Columns[i].Kind == ColumnKind.Percent;
                var text = cell.AddParagraph(percent ? Percent(v) : Amount(v, compact));
                if (r.Key is not null && highlights.TryGetValue((r.Key, i), out var critical))
                {
                    cell.Shading.Color = critical ? CriticalFill : WarningFill;
                    text.Format.Font.Color = critical ? CriticalInk : WarningInk;
                    text.Format.Font.Bold = true;
                }
            }
        }

        // ---- notes ----
        var notes = section.AddParagraph();
        notes.Format.SpaceBefore = Unit.FromPoint(12);
        notes.Format.Font.Size = 7.5;
        notes.Format.Font.Italic = true;
        notes.Format.Font.Color = Muted;
        var allNotes = report.Notes.ToList();
        if (compact) allNotes.Insert(0, "Amounts are rounded to whole dollars.");
        for (var i = 0; i < allNotes.Count; i++)
        {
            if (i > 0) notes.AddLineBreak();
            notes.AddText(allNotes[i]);
        }

        // ---- review ----
        var review = Para(section, "Review", 12, bold: true);
        review.Format.SpaceBefore = Unit.FromPoint(16);
        review.Format.KeepWithNext = true;
        if (report.Findings.Count == 0)
        {
            var ok = Para(section, "No problems found.", 9, bold: true, color: OkInk);
            ok.Format.SpaceBefore = Unit.FromPoint(4);
        }
        else
        {
            var t = section.AddTable();
            t.Format.SpaceBefore = Unit.FromPoint(4);
            t.LeftPadding = t.RightPadding = Unit.FromPoint(2);
            double[] widths = [0.7, 1.15, 1.9, available - 0.7 - 1.15 - 1.9 - 1.0, 1.0];
            foreach (var w in widths) t.AddColumn(Unit.FromInch(w));
            t.Columns[4].Format.Alignment = ParagraphAlignment.Right;
            var h = t.AddRow();
            h.HeadingFormat = true;
            h.Format.Font.Bold = true;
            h.Format.Font.Size = 8;
            h.Format.Font.Color = Muted;
            h.Borders.Bottom.Width = 0.75;
            h.Borders.Bottom.Color = Rule;
            string[] headers = ["Severity", "Period", "Issue", "Details", "Amount"];
            for (var i = 0; i < headers.Length; i++) h.Cells[i].AddParagraph(headers[i]);
            foreach (var f in report.Findings)
            {
                var row = t.AddRow();
                row.Format.Font.Size = 8.5;
                row.TopPadding = row.BottomPadding = Unit.FromPoint(2.5);
                row.Borders.Bottom.Width = 0.5;
                row.Borders.Bottom.Color = Hairline;
                var critical = f.Severity == FindingSeverity.Critical;
                var sev = row.Cells[0].AddParagraph(critical ? "Critical" : "Warning");
                sev.Format.Font.Bold = true;
                sev.Format.Font.Color = critical ? CriticalInk : WarningInk;
                row.Cells[1].AddParagraph(f.Period);
                row.Cells[2].AddParagraph(f.Title).Format.Font.Bold = true;
                row.Cells[3].AddParagraph(f.Detail);
                if (f.Amount is { } a) row.Cells[4].AddParagraph(Amount(a, false));
            }
        }
        var checks = section.AddParagraph();
        checks.Format.SpaceBefore = Unit.FromPoint(8);
        checks.Format.Font.Size = 7.5;
        checks.Format.Font.Color = Muted;
        checks.AddFormattedText("Checks performed: ", TextFormat.Bold);
        checks.AddText(string.Join(" · ", report.ChecksPerformed));

        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        using var ms = new MemoryStream();
        renderer.PdfDocument.Save(ms, false);
        return ms.ToArray();
    }

    private static Paragraph Para(Section s, string text, double size, bool bold = false, Color? color = null)
    {
        var p = s.AddParagraph(text);
        p.Format.Font.Size = size;
        p.Format.Font.Bold = bold;
        if (color is { } c) p.Format.Font.Color = c;
        return p;
    }

    private static void TopRule(Cell cell, double width)
    {
        cell.Borders.Top.Width = width;
        cell.Borders.Top.Color = Rule;
    }

    /// <summary>Accounting style: thousands separators, negatives in parentheses, zero as a dash.</summary>
    internal static string Amount(decimal v, bool wholeDollars)
    {
        var rounded = wholeDollars ? Math.Round(v, 0, MidpointRounding.AwayFromZero) : v;
        if (rounded == 0) return "–";
        var text = Math.Abs(rounded).ToString(wholeDollars ? "#,##0" : "#,##0.00", Usd);
        return rounded < 0 ? $"({text})" : text;
    }

    internal static string Percent(decimal v) =>
        v == 0 ? "–" : v < 0 ? $"({Math.Abs(v).ToString("0.0%", Usd)})" : v.ToString("0.0%", Usd);

    private static (Color Fill, Color Ink, string Message) BannerText(FinancialReport r) =>
        r.CriticalCount > 0
            ? (CriticalFill, CriticalInk, $"Needs attention: {Count(r.CriticalCount, "critical issue")}{(r.WarningCount > 0 ? $" and {Count(r.WarningCount, "warning")}" : "")}. Problem figures are highlighted and explained under Review.")
            : r.WarningCount > 0
                ? (WarningFill, WarningInk, $"Review suggested: {Count(r.WarningCount, "warning")}. Highlighted figures are explained under Review.")
                : (OkFill, OkInk, "No problems found. The checks performed are listed under Review.");

    private static string Generated(FinancialReport r) =>
        $"Generated {FinancialReport.LongDate(DateOnly.FromDateTime(r.GeneratedUtc))} {r.GeneratedUtc.ToString("HH:mm", CultureInfo.InvariantCulture)} UTC";

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    internal static void EnsureFonts()
    {
        if (GlobalFontSettings.FontResolver is EmbeddedFontResolver) return;
        lock (FontLock)
            if (GlobalFontSettings.FontResolver is not EmbeddedFontResolver)
                GlobalFontSettings.FontResolver = new EmbeddedFontResolver();
    }

    /// <summary>Serves the embedded Carlito font (SIL Open Font License; metric-compatible with Calibri) for every family.</summary>
    private sealed class EmbeddedFontResolver : IFontResolver
    {
        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) =>
            new((bold, italic) switch
            {
                (true, true) => "Carlito-BoldItalic",
                (true, false) => "Carlito-Bold",
                (false, true) => "Carlito-Italic",
                _ => "Carlito-Regular",
            });

        public byte[] GetFont(string faceName)
        {
            using var stream = typeof(ReportPdfRenderer).Assembly.GetManifestResourceStream($"Fonts.{faceName}.ttf")
                ?? throw new InvalidOperationException($"Embedded font {faceName} is missing.");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
    }
}
