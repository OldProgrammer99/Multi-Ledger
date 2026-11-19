using System.Text;
using MultiLedger.Infrastructure.Services;

namespace MultiLedger.Infrastructure.Reports;

/// <summary>
/// A flat CSV that opens cleanly in Excel and imports into Google Sheets: one header row, one row per line,
/// plain numbers (no currency symbols or thousands separators, minus for negatives, "." for decimals),
/// percentages as numbers (25.5 = 25.5%), UTF-8 with a byte-order mark. Headings are dropped; every row
/// carries its section and line type so it can be filtered or pivoted.
/// </summary>
public static class ReportCsvRenderer
{
    public static byte[] Render(FinancialReport report)
    {
        var headers = new List<string> { "Section", "Line type", "Code", "Account" };
        headers.AddRange(report.Columns.Select(c => c.Kind == ColumnKind.Percent ? $"{c.FullHeader} (%)" : c.FullHeader));

        var rows = report.Rows.Where(r => r.Style is not (ReportRowStyle.Section or ReportRowStyle.Group)).Select(r =>
        {
            var type = r.Style switch
            {
                ReportRowStyle.Line when r.IsPercent => "Ratio (%)",
                ReportRowStyle.Line when r.IsCalculated || r.Code is null => "Calculated",
                ReportRowStyle.Line => "Account",
                ReportRowStyle.Subtotal => "Subtotal",
                ReportRowStyle.Total => "Total",
                ReportRowStyle.GrandTotal => "Total",
                _ => "Check",
            };
            var cells = new List<object?> { r.Section ?? "Summary", type, r.Code ?? "", r.Label };
            cells.AddRange(r.Values.Select((v, i) => (object?)Number(v, r.IsPercent || report.Columns[i].Kind == ColumnKind.Percent)));
            return cells.ToArray();
        });

        var csv = Csv.Build(headers, rows);
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
    }

    /// <summary>
    /// Numbers stay decimals so the CSV writer prints them as plain invariant numbers. Text is escaped against
    /// formula injection (a leading "-" gets a quote), which would stop negative amounts loading as numbers.
    /// </summary>
    private static decimal? Number(decimal? value, bool percent) =>
        value is { } v ? Math.Round(percent ? v * 100 : v, 2, MidpointRounding.AwayFromZero) : null;
}
