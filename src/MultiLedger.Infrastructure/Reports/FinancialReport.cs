using System.Globalization;

namespace MultiLedger.Infrastructure.Reports;

public enum ReportKind
{
    BalanceSheet = 1,
    IncomeStatement = 2,
    ProfitAndLoss = 3,
    CashFlow = 4
}

/// <summary>How a report's date range is split into columns.</summary>
public enum ReportColumns
{
    Total = 1,
    Month = 2,
    Quarter = 3,
    Year = 4
}

public enum ReportFormat
{
    Pdf = 1,
    Xlsx = 2,
    Csv = 3
}

public enum ReportRowStyle
{
    /// <summary>A heading such as "Assets" or "Operating activities".</summary>
    Section,
    /// <summary>A smaller heading inside a section, such as "Current assets".</summary>
    Group,
    /// <summary>One account or calculated amount.</summary>
    Line,
    Subtotal,
    Total,
    /// <summary>The bottom line: total liabilities and equity, net income, ending cash.</summary>
    GrandTotal,
    /// <summary>A check line that should be zero.</summary>
    Check
}

public enum ColumnKind
{
    Money,
    Percent
}

public enum FindingSeverity
{
    Critical = 1,
    Warning = 2
}

/// <param name="SubHeader">Second header line, e.g. "to Nov 18" for a partial period.</param>
public sealed record ReportColumn(string Header, string? SubHeader, ColumnKind Kind)
{
    public string FullHeader => SubHeader is null ? Header : $"{Header} {SubHeader}";
}

/// <param name="Values">One per column; null leaves the cell empty.</param>
/// <param name="IsPercent">Values are ratios (0.25 = 25%) even in money columns, e.g. "Gross margin".</param>
/// <param name="Key">Stable identifier used to tie findings to a row.</param>
public sealed record ReportRow(
    ReportRowStyle Style, string Label, IReadOnlyList<decimal?> Values,
    string? Code = null, string? Section = null, string? Key = null, bool IsPercent = false, bool IsCalculated = false)
{
    public bool HasValues => Values.Any(v => v.HasValue);
}

/// <param name="Column">Index of the column the problem is in, or null for the whole report.</param>
public sealed record ReportFinding(FindingSeverity Severity, string Period, string Title, string Detail, string? RowKey, int? Column, decimal? Amount);

/// <summary>A finished financial statement, independent of output format.</summary>
public sealed record FinancialReport(
    ReportKind Kind,
    string Title,
    string OrganizationName,
    string OrganizationSlug,
    string PeriodDescription,
    DateOnly From,
    DateOnly To,
    DateTime GeneratedUtc,
    IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<ReportRow> Rows,
    IReadOnlyList<string> Notes,
    IReadOnlyList<ReportFinding> Findings,
    IReadOnlyList<string> ChecksPerformed)
{
    public int CriticalCount => Findings.Count(f => f.Severity == FindingSeverity.Critical);
    public int WarningCount => Findings.Count(f => f.Severity == FindingSeverity.Warning);

    public string FileStem => $"{OrganizationSlug}-{Slug(Kind)}-{From:yyyyMMdd}-{To:yyyyMMdd}";

    public static string Slug(ReportKind kind) => kind switch
    {
        ReportKind.BalanceSheet => "balance-sheet",
        ReportKind.IncomeStatement => "income-statement",
        ReportKind.ProfitAndLoss => "profit-and-loss",
        ReportKind.CashFlow => "cash-flow",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static readonly CultureInfo Usd = CultureInfo.GetCultureInfo("en-US");
    internal static string Money(decimal amount) => amount.ToString("C", Usd);
    internal static string LongDate(DateOnly d) => d.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
    internal static string ShortDate(DateOnly d) => d.ToString("MMM d", CultureInfo.InvariantCulture);
}

/// <summary>One column's span of dates.</summary>
internal sealed record ReportPeriod(DateOnly Start, DateOnly End, string Header, string? SubHeader)
{
    /// <summary>
    /// Splits <paramref name="from"/>..<paramref name="to"/> into calendar months, quarters or years (clipped to
    /// the range), or one period for <see cref="ReportColumns.Total"/>. Clipped periods say so in the sub-header.
    /// </summary>
    public static List<ReportPeriod> Split(DateOnly from, DateOnly to, ReportColumns columns)
    {
        if (columns == ReportColumns.Total) return [new(from, to, "Total", null)];
        var result = new List<ReportPeriod>();
        var start = columns switch
        {
            ReportColumns.Month => new DateOnly(from.Year, from.Month, 1),
            ReportColumns.Quarter => new DateOnly(from.Year, (from.Month - 1) / 3 * 3 + 1, 1),
            _ => new DateOnly(from.Year, 1, 1),
        };
        while (start <= to)
        {
            var next = columns switch
            {
                ReportColumns.Month => start.AddMonths(1),
                ReportColumns.Quarter => start.AddMonths(3),
                _ => start.AddYears(1),
            };
            var fullEnd = next.AddDays(-1);
            var s = start < from ? from : start;
            var e = fullEnd > to ? to : fullEnd;
            var header = columns switch
            {
                ReportColumns.Month => start.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                ReportColumns.Quarter => $"Q{(start.Month - 1) / 3 + 1} {start.Year}",
                _ => start.Year.ToString(CultureInfo.InvariantCulture),
            };
            string? sub = (s != start, e != fullEnd) switch
            {
                (true, true) => $"{FinancialReport.ShortDate(s)}–{FinancialReport.ShortDate(e)}",
                (true, false) => $"from {FinancialReport.ShortDate(s)}",
                (false, true) => $"to {FinancialReport.ShortDate(e)}",
                _ => null,
            };
            result.Add(new ReportPeriod(s, e, header, sub));
            start = next;
        }
        return result;
    }
}
