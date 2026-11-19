using System.Globalization;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using MultiLedger.Domain.Payroll;

namespace MultiLedger.Infrastructure.Reports;

/// <summary>
/// Substitute Form W-2 employee copies (Copy B, C and 2 information on one page per employee), laid out in the
/// familiar box grid. The SSN is truncated to the last four digits, which the IRS permits on employee copies.
/// Copy A for the SSA must be filed electronically or on official forms and is not produced here.
/// </summary>
public static class W2PdfRenderer
{
    private static readonly Color Ink = new(0x1F, 0x29, 0x37);
    private static readonly Color Muted = new(0x6B, 0x72, 0x80);
    private static readonly Color Line = new(0x37, 0x41, 0x51);
    private static readonly CultureInfo Usd = CultureInfo.GetCultureInfo("en-US");

    public static byte[] Render(IReadOnlyList<W2Form> forms)
    {
        ReportPdfRenderer.EnsureFonts();
        var doc = new Document();
        doc.Info.Title = forms.Count == 1 ? $"Form W-2 {forms[0].TaxYear} — {forms[0].EmployeeName}" : $"Forms W-2 {forms[0].TaxYear}";
        doc.Info.Author = "MultiLedger";
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = "Carlito";
        normal.Font.Size = 9;
        normal.Font.Color = Ink;

        foreach (var w in forms)
        {
            var section = doc.AddSection();
            var s = section.PageSetup;
            s.PageWidth = Unit.FromInch(8.5);
            s.PageHeight = Unit.FromInch(11);
            s.LeftMargin = s.RightMargin = Unit.FromInch(0.6);
            s.TopMargin = s.BottomMargin = Unit.FromInch(0.6);

            var title = section.AddParagraph();
            title.AddFormattedText("Form W-2 ", new Font { Bold = true, Size = 16 });
            title.AddFormattedText("Wage and Tax Statement", new Font { Size = 13 });
            title.AddTab();
            title.AddFormattedText(w.TaxYear.ToString(CultureInfo.InvariantCulture), new Font { Bold = true, Size = 20 });
            title.Format.TabStops.AddTabStop(Unit.FromInch(7.3), TabAlignment.Right);
            var sub = section.AddParagraph("Copy B — To be filed with employee's federal tax return.  Copy C — For employee's records.  Copy 2 — To be filed with employee's state, city, or local income tax return.");
            sub.Format.Font.Size = 7.5;
            sub.Format.Font.Color = Muted;
            sub.Format.SpaceAfter = Unit.FromPoint(8);

            var t = section.AddTable();
            t.Borders.Color = Line;
            t.Borders.Width = 0.6;
            t.LeftPadding = t.RightPadding = Unit.FromPoint(3);
            t.TopPadding = Unit.FromPoint(2);
            t.BottomPadding = Unit.FromPoint(3);
            foreach (var width in new[] { 2.45, 2.425, 2.425 }) t.AddColumn(Unit.FromInch(width));

            Row(t, ("a  Employee's social security number", w.SsnLast4 is null ? "Not on file" : $"XXX-XX-{w.SsnLast4}"), ("1  Wages, tips, other compensation", Money(w.Wages)), ("2  Federal income tax withheld", Money(w.FederalWithholding)));
            Row(t, ("b  Employer identification number (EIN)", w.EmployerEin ?? "Not on file"), ("3  Social security wages", Money(w.SocialSecurityWages)), ("4  Social security tax withheld", Money(w.SocialSecurityTax)));
            Row(t, ("c  Employer's name, address, and ZIP code", $"{w.EmployerName}\n{w.EmployerAddress ?? ""}".TrimEnd()), ("5  Medicare wages and tips", Money(w.MedicareWages)), ("6  Medicare tax withheld", Money(w.MedicareTax)), tall: true);
            Row(t, ("d  Control number", $"{w.TaxYear}-{w.EmployeeId.ToString()[..8].ToUpperInvariant()}"), ("12a  Code D (401(k) elective deferrals)", w.Retirement401k > 0 ? Money(w.Retirement401k) : ""),
                ("13  Retirement plan", w.RetirementPlan ? "[X] Retirement plan" : "[  ] Retirement plan"));
            Row(t, ("e/f  Employee's name, address, and ZIP code", $"{w.EmployeeName}\n{w.EmployeeAddress ?? ""}".TrimEnd()), ("14  Other", (w.OtherTaxes ?? "").Replace("; ", "\n")), ("", ""), tall: true);
            Row(t, ("15  State / Employer's state ID number", $"{w.StateCode ?? ""}  {w.StateEmployerId ?? ""}".Trim()), ("16  State wages, tips, etc.", w.StateCode is null && w.StateWages == 0 ? "" : Money(w.StateWages)),
                ("17  State income tax", w.StateCode is null && w.StateWithholding == 0 ? "" : Money(w.StateWithholding)));

            var note = section.AddParagraph();
            note.Format.SpaceBefore = Unit.FromPoint(10);
            note.Format.Font.Size = 7.5;
            note.Format.Font.Color = Muted;
            note.AddText("This information is being furnished to the Internal Revenue Service. Substitute employee copy prepared by MultiLedger; " +
                         "the SSN is truncated as permitted on employee copies. Box 1 excludes pre-tax 401(k) deferrals (box 12, code D), which remain " +
                         "Social Security and Medicare wages (boxes 3 and 5). Box 14 lists other employee taxes withheld. ");
            note.AddText($"Generated {w.GeneratedUtc.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)}.");
        }

        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        using var ms = new MemoryStream();
        renderer.PdfDocument.Save(ms, false);
        return ms.ToArray();
    }

    private static void Row(Table t, (string Label, string Value) a, (string Label, string Value) b, (string Label, string Value) c, bool tall = false)
    {
        var row = t.AddRow();
        row.Height = Unit.FromInch(tall ? 0.85 : 0.55);
        foreach (var (cell, (label, value)) in new[] { (row.Cells[0], a), (row.Cells[1], b), (row.Cells[2], c) })
        {
            var l = cell.AddParagraph(label);
            l.Format.Font.Size = 7;
            l.Format.Font.Color = Muted;
            var lines = value.Split('\n');
            var v = cell.AddParagraph(lines[0]);
            v.Format.SpaceBefore = Unit.FromPoint(2);
            v.Format.Font.Size = 10.5;
            v.Format.Font.Bold = label.Length > 0 && char.IsDigit(label[0]);
            foreach (var extra in lines.Skip(1))
            {
                var more = cell.AddParagraph(extra);
                more.Format.Font.Size = v.Format.Font.Bold == true ? 10.5 : 9.5;
                more.Format.Font.Bold = v.Format.Font.Bold;
            }
        }
    }

    private static string Money(decimal v) => v.ToString("#,##0.00", Usd);
}
