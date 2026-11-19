using System.Globalization;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using MultiLedger.Infrastructure.Contracts;

namespace MultiLedger.Infrastructure.Reports;

/// <summary>Pay stubs (earnings statements), one employee per page, with current and year-to-date columns.</summary>
public static class PayStubPdfRenderer
{
    private static readonly Color Ink = new(0x1F, 0x29, 0x37);
    private static readonly Color Muted = new(0x6B, 0x72, 0x80);
    private static readonly Color Rule = new(0xD1, 0xD5, 0xDB);
    private static readonly Color Band = new(0xF3, 0xF4, 0xF6);
    private static readonly Color Accent = new(0x1E, 0x3A, 0x5F);
    private static readonly CultureInfo Usd = CultureInfo.GetCultureInfo("en-US");

    public static byte[] Render(IReadOnlyList<PayStubDto> stubs)
    {
        ReportPdfRenderer.EnsureFonts();
        var doc = new Document();
        doc.Info.Title = stubs.Count == 1 ? $"Pay stub {Date(stubs[0].PayDate)} — {stubs[0].EmployeeName}" : $"Pay stubs {Date(stubs[0].PayDate)}";
        doc.Info.Author = "MultiLedger";
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = "Carlito";
        normal.Font.Size = 9.5;
        normal.Font.Color = Ink;

        foreach (var s in stubs) Page(doc, s);

        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        using var ms = new MemoryStream();
        renderer.PdfDocument.Save(ms, false);
        return ms.ToArray();
    }

    private static void Page(Document doc, PayStubDto s)
    {
        var section = doc.AddSection();
        var setup = section.PageSetup;
        setup.PageWidth = Unit.FromInch(8.5);
        setup.PageHeight = Unit.FromInch(11);
        setup.LeftMargin = setup.RightMargin = Unit.FromInch(0.6);
        setup.TopMargin = setup.BottomMargin = Unit.FromInch(0.6);

        // Header: employer on the left, statement details on the right.
        var head = Grid(section, 4.1, 3.2);
        var left = head.Rows[0].Cells[0];
        Text(left, s.EmployerName, 14, bold: true, color: Accent);
        if (!string.IsNullOrWhiteSpace(s.EmployerAddress)) Text(left, s.EmployerAddress!, 9, color: Muted);
        if (!string.IsNullOrWhiteSpace(s.EmployerEin)) Text(left, $"EIN {s.EmployerEin}", 9, color: Muted);
        var right = head.Rows[0].Cells[1];
        Text(right, "Earnings Statement", 14, bold: true, align: ParagraphAlignment.Right);
        Text(right, $"Pay date: {Date(s.PayDate)}", 9.5, align: ParagraphAlignment.Right);
        Text(right, $"Pay period: {Date(s.PeriodStart)} – {Date(s.PeriodEnd)}", 9.5, align: ParagraphAlignment.Right);
        Text(right, $"Payroll run #{s.RunNumber}", 9, color: Muted, align: ParagraphAlignment.Right);
        Space(section, 10);

        // Employee and net pay summary.
        var who = Grid(section, 4.1, 3.2);
        who.Rows[0].Shading.Color = Band;
        who.TopPadding = who.BottomPadding = Unit.FromPoint(6);
        who.LeftPadding = who.RightPadding = Unit.FromPoint(8);
        var emp = who.Rows[0].Cells[0];
        Text(emp, s.EmployeeName, 12, bold: true);
        if (!string.IsNullOrWhiteSpace(s.Title)) Text(emp, s.Title, 9, color: Muted);
        if (!string.IsNullOrWhiteSpace(s.EmployeeAddress)) Text(emp, s.EmployeeAddress!, 9);
        Text(emp, $"SSN: {(s.SsnLast4 is null ? "not on file" : $"XXX-XX-{s.SsnLast4}")}", 9, color: Muted);
        var net = who.Rows[0].Cells[1];
        Text(net, "Net pay", 9, color: Muted, align: ParagraphAlignment.Right);
        Text(net, Money(s.NetPay.Current), 20, bold: true, color: Accent, align: ParagraphAlignment.Right);
        Text(net, $"Gross {Money(s.Gross.Current)}  ·  Deductions {Money(s.TotalDeductions.Current)}", 9, color: Muted, align: ParagraphAlignment.Right);
        Space(section, 12);

        // Earnings.
        var earn = Table(section, ("Earnings", 3.1, false), ("Hours", 0.9, true), ("Rate", 0.9, true), ("This period", 1.2, true), ("Year to date", 1.2, true));
        foreach (var l in s.Earnings)
            Cells(earn, false, l.Label, l.Hours is { } h ? h.ToString("#,##0.00", Usd) : "", l.Rate is { } r ? Money(r) : "", Money(l.Current), Money(l.YearToDate));
        Cells(earn, true, "Gross pay", s.Earnings.Sum(l => l.Hours ?? 0).ToString("#,##0.00", Usd), "", Money(s.Gross.Current), Money(s.Gross.YearToDate));
        Space(section, 12);

        // Deductions.
        var ded = Table(section, ("Deductions and withholding", 4.9, false), ("This period", 1.2, true), ("Year to date", 1.2, true));
        if (s.Deductions.Count == 0) Cells(ded, false, "None", Money(0), Money(0));
        foreach (var l in s.Deductions) Cells(ded, false, l.Label, Money(l.Current), Money(l.YearToDate));
        Cells(ded, true, "Total deductions", Money(s.TotalDeductions.Current), Money(s.TotalDeductions.YearToDate));
        Cells(ded, true, "Net pay", Money(s.NetPay.Current), Money(s.NetPay.YearToDate));
        Space(section, 12);

        // Employer-paid amounts (not deducted from pay) and taxable wages.
        var er = Table(section, ("Paid by employer (not deducted from pay)", 4.9, false), ("This period", 1.2, true), ("Year to date", 1.2, true));
        if (s.EmployerContributions.Count == 0) Cells(er, false, "None", Money(0), Money(0));
        foreach (var l in s.EmployerContributions) Cells(er, false, l.Label, Money(l.Current), Money(l.YearToDate));
        Space(section, 12);
        var wages = Table(section, ("Taxable wages", 4.9, false), ("This period", 1.2, true), ("Year to date", 1.2, true));
        Cells(wages, false, "Federal and state taxable wages (gross pay less pre-tax 401(k))", Money(s.FederalTaxableWages.Current), Money(s.FederalTaxableWages.YearToDate));
        Space(section, 12);

        var settings = section.AddParagraph();
        settings.Format.Font.Size = 8.5;
        settings.AddFormattedText("Withholding settings on file: ", TextFormat.Bold);
        settings.AddText(string.Join("  ·  ", s.TaxSettings));

        var note = section.AddParagraph();
        note.Format.SpaceBefore = Unit.FromPoint(6);
        note.Format.Font.Size = 7.5;
        note.Format.Font.Color = Muted;
        note.AddText(s.WithholdingApplied
            ? "Year-to-date amounts include all paychecks dated in " + s.PayDate.Year.ToString(CultureInfo.InvariantCulture) + " through this one. Keep this statement for your records."
            : "This paycheck was processed before payroll withholding was enabled: gross pay was paid with nothing withheld. Keep this statement for your records.");
    }

    private static Table Grid(Section section, params double[] widths)
    {
        var t = section.AddTable();
        t.Borders.Visible = false;
        t.LeftPadding = t.RightPadding = Unit.Zero;
        foreach (var w in widths) t.AddColumn(Unit.FromInch(w));
        t.AddRow();
        return t;
    }

    private static Table Table(Section section, params (string Header, double Width, bool Right)[] cols)
    {
        var t = section.AddTable();
        t.Borders.Visible = false;
        t.LeftPadding = t.RightPadding = Unit.FromPoint(4);
        t.TopPadding = t.BottomPadding = Unit.FromPoint(2.5);
        foreach (var c in cols) t.AddColumn(Unit.FromInch(c.Width)).Format.Alignment = c.Right ? ParagraphAlignment.Right : ParagraphAlignment.Left;
        var head = t.AddRow();
        head.HeadingFormat = true;
        head.Format.Font.Bold = true;
        head.Format.Font.Size = 8.5;
        head.Format.Font.Color = Color.FromRgb(0xFF, 0xFF, 0xFF);
        head.Shading.Color = Accent;
        for (var i = 0; i < cols.Length; i++) head.Cells[i].AddParagraph(cols[i].Header);
        return t;
    }

    private static void Cells(Table t, bool total, params string[] values)
    {
        var row = t.AddRow();
        row.Borders.Bottom.Color = Rule;
        row.Borders.Bottom.Width = 0.5;
        if (total)
        {
            row.Format.Font.Bold = true;
            row.Shading.Color = Band;
        }
        for (var i = 0; i < values.Length; i++) row.Cells[i].AddParagraph(values[i]);
    }

    private static void Text(Cell cell, string text, double size, bool bold = false, Color? color = null, ParagraphAlignment align = ParagraphAlignment.Left)
    {
        foreach (var line in text.Split('\n'))
        {
            var p = cell.AddParagraph(line);
            p.Format.Font.Size = size;
            p.Format.Font.Bold = bold;
            p.Format.Alignment = align;
            if (color is { } c) p.Format.Font.Color = c;
        }
    }

    private static void Space(Section section, double points)
    {
        var p = section.AddParagraph();
        p.Format.Font.Size = 1;
        p.Format.SpaceAfter = Unit.FromPoint(points);
    }

    private static string Date(DateOnly d) => d.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    private static string Money(decimal v) => v.ToString("$#,##0.00;-$#,##0.00", Usd);
}
