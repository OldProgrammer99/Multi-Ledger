using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Reports;

/// <summary>
/// Builds the balance sheet, income statement, profit and loss and cash flow statement from posted journal
/// lines, for any date range, and renders them as PDF, Excel or CSV. Uses the tenant-filtered DbContext, so a
/// report only ever contains the requesting organization's data.
///
/// Account classification follows the chart-of-accounts numbering: assets below 1500 are current (1500+ are
/// property and equipment), liabilities below 2500 are current (2500+ long-term), and 5000–5999 expenses are
/// cost of goods sold (other expenses are operating expenses).
/// </summary>
public sealed class FinancialReportService(AppDbContext db, TenantContext tenantContext, TimeProvider clock)
{
    public const int MaxRangeDays = 3_653;
    public const int MaxColumns = 60;
    public const int MaxPdfColumns = 14;
    public const int SeriouslyOverdueDays = 90;

    public static ReportColumns DefaultColumns(ReportKind kind) => kind switch
    {
        ReportKind.BalanceSheet => ReportColumns.Year,
        ReportKind.ProfitAndLoss => ReportColumns.Month,
        _ => ReportColumns.Total,
    };

    public async Task<ExportFile> ExportAsync(ReportKind kind, DateOnly from, DateOnly to, ReportColumns? columns, ReportFormat format, CancellationToken ct = default)
    {
        var report = await BuildAsync(kind, from, to, columns, ct);
        return format switch
        {
            ReportFormat.Pdf => report.Columns.Count > MaxPdfColumns
                ? throw new DomainException($"That's {report.Columns.Count} columns, too many to fit on a PDF page (at most {MaxPdfColumns}). Choose quarters or years, a shorter range, or download Excel or CSV.")
                : new ExportFile($"{report.FileStem}.pdf", "application/pdf", ReportPdfRenderer.Render(report)),
            ReportFormat.Xlsx => new ExportFile($"{report.FileStem}.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ReportXlsxRenderer.Render(report)),
            ReportFormat.Csv => new ExportFile($"{report.FileStem}.csv", "text/csv", ReportCsvRenderer.Render(report)),
            _ => throw new DomainException("Unknown format. Use pdf, xlsx or csv."),
        };
    }

    public async Task<FinancialReport> BuildAsync(ReportKind kind, DateOnly from, DateOnly to, ReportColumns? columns, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(kind)) throw new DomainException("Unknown report.");
        if (to < from) throw new DomainException("The end date must be on or after the start date.");
        if (to.DayNumber - from.DayNumber > MaxRangeDays) throw new DomainException("Choose a range of at most ten years.");
        var split = kind == ReportKind.IncomeStatement ? ReportColumns.Total : columns ?? DefaultColumns(kind);
        if (!Enum.IsDefined(split)) throw new DomainException("Columns must be total, month, quarter or year.");
        var periods = ReportPeriod.Split(from, to, split);
        if (periods.Count > MaxColumns) throw new DomainException($"That would be {periods.Count} columns (at most {MaxColumns}). Choose quarters or years, or a shorter range.");

        var data = await LoadAsync(kind == ReportKind.IncomeStatement ? from.AddYears(-1) : from, to, ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return kind switch
        {
            ReportKind.BalanceSheet => await BalanceSheetAsync(data, from, to, periods, split, today, ct),
            ReportKind.IncomeStatement => IncomeStatement(data, from, to),
            ReportKind.ProfitAndLoss => ProfitAndLoss(data, from, to, periods),
            _ => CashFlow(data, from, to, periods),
        };
    }

    // ------------------------------------------------------------------ balance sheet

    private async Task<FinancialReport> BalanceSheetAsync(Data d, DateOnly from, DateOnly to, List<ReportPeriod> periods, ReportColumns split, DateOnly today, CancellationToken ct)
    {
        var asOf = periods.Select(p => p.End).ToList();
        var columns = asOf.Select(x => new ReportColumn(x.ToString("MMM d, yyyy", FinancialReport.Usd), null, ColumnKind.Money)).ToList();
        var rows = new List<ReportRow>();
        decimal?[] Values(Func<DateOnly, decimal> f) => asOf.Select(x => (decimal?)f(x)).ToArray();
        IEnumerable<ReportRow> AccountLines(IEnumerable<Account> accounts, string section) => accounts
            .Select(a => new ReportRow(ReportRowStyle.Line, a.Name, Values(x => d.Balance(a, x)), a.Code, section, Key(a)))
            .Where(r => r.Values.Any(v => v != 0));

        void Group(string section, string title, string subtotal, IEnumerable<Account> accounts)
        {
            var lines = AccountLines(accounts, section).ToList();
            if (lines.Count == 0) return;
            rows.Add(Heading(ReportRowStyle.Group, title, columns.Count, section));
            rows.AddRange(lines);
            rows.Add(new ReportRow(ReportRowStyle.Subtotal, subtotal, Sum(lines, columns.Count), Section: section));
        }

        rows.Add(Heading(ReportRowStyle.Section, "Assets", columns.Count, "Assets"));
        Group("Assets", "Current assets", "Total current assets", d.Accounts.Where(a => a.Type == AccountType.Asset && !IsNoncurrent(a)));
        Group("Assets", "Property and equipment", "Total property and equipment", d.Accounts.Where(a => a.Type == AccountType.Asset && IsNoncurrent(a)));
        var assets = Values(x => d.Accounts.Where(a => a.Type == AccountType.Asset).Sum(a => d.Balance(a, x)));
        rows.Add(new ReportRow(ReportRowStyle.Total, "Total assets", assets, Section: "Assets", Key: Keys.TotalAssets));

        rows.Add(Heading(ReportRowStyle.Section, "Liabilities", columns.Count, "Liabilities"));
        Group("Liabilities", "Current liabilities", "Total current liabilities", d.Accounts.Where(a => a.Type == AccountType.Liability && !IsLongTerm(a)));
        Group("Liabilities", "Long-term liabilities", "Total long-term liabilities", d.Accounts.Where(a => a.Type == AccountType.Liability && IsLongTerm(a)));
        var liabilities = Values(x => d.Accounts.Where(a => a.Type == AccountType.Liability).Sum(a => d.Balance(a, x)));
        rows.Add(new ReportRow(ReportRowStyle.Total, "Total liabilities", liabilities, Section: "Liabilities", Key: Keys.TotalLiabilities));

        rows.Add(Heading(ReportRowStyle.Section, "Equity", columns.Count, "Equity"));
        rows.AddRange(AccountLines(d.Accounts.Where(a => a.Type == AccountType.Equity), "Equity"));
        // Without year-end closing entries, profit stays in revenue and expense accounts; bring it into equity here.
        rows.Add(new ReportRow(ReportRowStyle.Line, "Retained earnings", Values(x => d.Earnings(null, new DateOnly(x.Year, 1, 1).AddDays(-1))), null, "Equity", Keys.RetainedEarnings, IsCalculated: true));
        var netIncome = Values(x => d.Earnings(new DateOnly(x.Year, 1, 1), x));
        rows.Add(new ReportRow(ReportRowStyle.Line, "Net income, year to date", netIncome, null, "Equity", Keys.NetIncome, IsCalculated: true));
        var equity = Values(x => d.Accounts.Where(a => a.Type == AccountType.Equity).Sum(a => d.Balance(a, x)) + d.Earnings(null, x));
        rows.Add(new ReportRow(ReportRowStyle.Total, "Total equity", equity, Section: "Equity", Key: Keys.TotalEquity));

        var liabilitiesAndEquity = liabilities.Zip(equity, (l, e) => l + e).ToArray();
        rows.Add(new ReportRow(ReportRowStyle.GrandTotal, "Total liabilities and equity", liabilitiesAndEquity, Key: Keys.LiabilitiesAndEquity));
        var difference = assets.Zip(liabilitiesAndEquity, (a, le) => a - le).ToArray();
        rows.Add(new ReportRow(ReportRowStyle.Check, "Difference (should be zero)", difference, Key: Keys.Difference));

        // ---- problems ----
        var findings = new List<ReportFinding>();
        var cash = d.Accounts.FirstOrDefault(a => a.SystemTag == SystemAccountTag.Cash);
        var receivables = d.Accounts.FirstOrDefault(a => a.SystemTag == SystemAccountTag.AccountsReceivable);
        for (var i = 0; i < asOf.Count; i++)
        {
            var label = columns[i].Header;
            var (a, l, e, ni) = (assets[i]!.Value, liabilities[i]!.Value, equity[i]!.Value, netIncome[i]!.Value);
            if (difference[i] != 0)
                findings.Add(new(FindingSeverity.Critical, label, "Balance sheet does not balance",
                    $"Assets differ from liabilities plus equity by {FinancialReport.Money(difference[i]!.Value)}. Posted entries always balance, so this points to a data problem. Review the trial balance.", Keys.Difference, i, difference[i]));
            if (e < 0)
                findings.Add(new(FindingSeverity.Critical, label, "Liabilities exceed assets",
                    $"Total equity is {FinancialReport.Money(e)}: the organization owes {FinancialReport.Money(-e)} more than it owns.", Keys.TotalEquity, i, e));
            var cashBalance = cash is null ? 0m : d.Balance(cash, asOf[i]);
            if (cash is not null && cashBalance < 0)
                findings.Add(new(FindingSeverity.Critical, label, "Negative cash balance",
                    $"{cash.Name} is {FinancialReport.Money(cashBalance)}. Cash can't go below zero; look for unrecorded deposits or payments recorded twice.", Key(cash), i, cashBalance));
            foreach (var acct in d.Accounts.Where(x => (x.Type is AccountType.Asset or AccountType.Liability) && x.Id != cash?.Id))
            {
                var balance = d.Balance(acct, asOf[i]);
                if (balance >= 0) continue;
                var (normal, actual) = acct.Type == AccountType.Asset ? ("debit", "credit") : ("credit", "debit");
                findings.Add(new(FindingSeverity.Warning, label, $"Unusual balance: {acct.Name}",
                    $"{acct.Code} {acct.Name} has a {actual} balance of {FinancialReport.Money(-balance)}. {acct.Type} accounts normally carry {normal} balances; check for misposted entries.", Key(acct), i, balance));
            }
            if (ni < 0)
                findings.Add(new(FindingSeverity.Warning, label, "Net loss year to date",
                    $"Expenses exceeded revenue by {FinancialReport.Money(-ni)} from January 1 to {FinancialReport.LongDate(asOf[i])}.", Keys.NetIncome, i, ni));
            var liquid = cashBalance + (receivables is null ? 0m : d.Balance(receivables, asOf[i]));
            if (e >= 0 && l > 0 && liquid < l)
                findings.Add(new(FindingSeverity.Warning, label, "Cash and receivables don't cover liabilities",
                    $"Cash and receivables of {FinancialReport.Money(liquid)} cover {(Math.Max(liquid, 0) / l).ToString("0%", FinancialReport.Usd)} of liabilities ({FinancialReport.Money(l)}). Paying what is owed could be difficult.", Keys.TotalLiabilities, i, liquid - l));
            var periodStart = i == 0 ? from : asOf[i - 1].AddDays(1);
            var drafts = d.DraftDates.Count(x => x >= periodStart && x <= asOf[i]);
            if (drafts > 0)
                findings.Add(new(FindingSeverity.Warning, label, "Unposted journal entries",
                    $"{Plural(drafts, "draft journal entry", "draft journal entries")} dated {FinancialReport.LongDate(periodStart)} to {FinancialReport.LongDate(asOf[i])} {(drafts == 1 ? "is" : "are")} not posted, so {(drafts == 1 ? "it is" : "they are")} not included.", null, i, null));
        }
        if (asOf[^1] == today)
        {
            var cutoff = today.AddDays(-SeriouslyOverdueDays);
            var openStatuses = new[] { InvoiceStatus.Issued, InvoiceStatus.PartiallyPaid };
            var overdue = await db.Invoices.AsNoTracking().Where(inv => openStatuses.Contains(inv.Status) && inv.DueDate < cutoff)
                .Select(inv => new { inv.Total, inv.AmountPaid }).ToListAsync(ct);
            var amount = overdue.Sum(x => x.Total - x.AmountPaid);
            if (amount > 0)
                findings.Add(new(FindingSeverity.Warning, columns[^1].Header, "Receivables seriously overdue",
                    $"{Plural(overdue.Count, "invoice", "invoices")} totaling {FinancialReport.Money(amount)} {(overdue.Count == 1 ? "is" : "are")} more than {SeriouslyOverdueDays} days past due and may not be collectible.",
                    receivables is null ? null : Key(receivables), asOf.Count - 1, amount));
        }

        var description = periods.Count == 1
            ? $"As of {FinancialReport.LongDate(to)}"
            : $"As of the end of each {split.ToString().ToLowerInvariant()}, {FinancialReport.LongDate(asOf[0])} to {FinancialReport.LongDate(to)}";
        return Report(d, ReportKind.BalanceSheet, "Balance Sheet", description, from, to, columns, rows,
            [
                "Includes posted journal entries only. Negative amounts are shown in parentheses.",
                "Retained earnings and net income are calculated from revenue and expense accounts (no closing entries needed).",
            ],
            findings.OrderBy(f => f.Severity).ThenBy(f => f.Column).ToList(),
            [
                "Assets equal liabilities plus equity (critical)",
                "Liabilities don't exceed assets, so equity isn't negative (critical)",
                "Cash isn't negative (critical)",
                "Asset and liability accounts carry their normal balances (warning)",
                "Net income for the year to date isn't a loss (warning)",
                "Cash and receivables cover liabilities (warning)",
                "No unposted draft journal entries in the period (warning)",
                $"No invoices more than {SeriouslyOverdueDays} days overdue, for a column ending today (warning)",
            ]);
    }

    // ------------------------------------------------------------------ income statement and P&L

    /// <summary>Rows for revenue, cost of goods sold, gross profit, operating expenses and net income.</summary>
    private static (List<ReportRow> Rows, decimal[] Revenue, decimal[] NetIncome) ProfitRows(Data d, IReadOnlyList<(DateOnly Start, DateOnly End)> spans)
    {
        var rows = new List<ReportRow>();
        decimal[] Activity(Account a) => spans.Select(s => d.Activity(a, s.Start, s.End)).ToArray();
        decimal[] Section(string title, string subtotal, string key, IEnumerable<Account> accounts)
        {
            rows.Add(Heading(ReportRowStyle.Section, title, spans.Count, title));
            var lines = accounts.Select(a => (Account: a, Values: Activity(a))).Where(x => x.Values.Any(v => v != 0)).ToList();
            foreach (var (a, values) in lines) rows.Add(new ReportRow(ReportRowStyle.Line, a.Name, values.Cast<decimal?>().ToArray(), a.Code, title, Key(a)));
            var total = spans.Select((_, i) => lines.Sum(l => l.Values[i])).ToArray();
            rows.Add(new ReportRow(ReportRowStyle.Subtotal, subtotal, total.Cast<decimal?>().ToArray(), Section: title, Key: key));
            return total;
        }
        decimal?[] Ratio(decimal[] top, decimal[] bottom) => top.Zip(bottom, (t, b) => b == 0 ? (decimal?)null : Math.Round(t / b, 4)).ToArray();

        var revenue = Section("Revenue", "Total revenue", Keys.Revenue, d.Accounts.Where(a => a.Type == AccountType.Revenue));
        var cogs = Section("Cost of goods sold", "Total cost of goods sold", Keys.CostOfGoodsSold, d.Accounts.Where(IsCostOfGoodsSold));
        var gross = revenue.Zip(cogs, (r, c) => r - c).ToArray();
        rows.Add(new ReportRow(ReportRowStyle.Total, "Gross profit", gross.Cast<decimal?>().ToArray(), Key: Keys.GrossProfit));
        rows.Add(new ReportRow(ReportRowStyle.Line, "Gross margin", Ratio(gross, revenue), Key: Keys.GrossMargin, IsPercent: true, IsCalculated: true));
        var opex = Section("Operating expenses", "Total operating expenses", Keys.OperatingExpenses,
            d.Accounts.Where(a => a.Type == AccountType.Expense && !IsCostOfGoodsSold(a)));
        var net = gross.Zip(opex, (g, o) => g - o).ToArray();
        rows.Add(new ReportRow(ReportRowStyle.GrandTotal, "Net income", net.Cast<decimal?>().ToArray(), Key: Keys.NetIncome));
        rows.Add(new ReportRow(ReportRowStyle.Line, "Net margin", Ratio(net, revenue), Key: Keys.NetMargin, IsPercent: true, IsCalculated: true));
        return (rows, revenue, net);
    }

    private FinancialReport IncomeStatement(Data d, DateOnly from, DateOnly to)
    {
        var prior = (from.AddYears(-1), to.AddYears(-1));
        var (rows, revenue, net) = ProfitRows(d, [(from, to), prior]);
        // Columns: this period, % of revenue, same period last year, change, % change.
        var columns = new List<ReportColumn>
        {
            new(Span(from, to), null, ColumnKind.Money),
            new("% of revenue", null, ColumnKind.Percent),
            new(Span(prior.Item1, prior.Item2), null, ColumnKind.Money),
            new("Change", null, ColumnKind.Money),
            new("% change", null, ColumnKind.Percent),
        };
        var expanded = rows.Select(r =>
        {
            if (!r.HasValues) return r with { Values = new decimal?[columns.Count] };
            var (cur, old) = (r.Values[0], r.Values[1]);
            if (r.IsPercent) return r with { Values = [cur, null, old, null, null] };
            decimal? share = revenue[0] == 0 || cur is null ? null : Math.Round(cur.Value / revenue[0], 4);
            decimal? change = cur - old;
            decimal? pct = old is null or 0 || change is null ? null : Math.Round(change.Value / Math.Abs(old.Value), 4);
            return r with { Values = [cur, share, old, change, pct] };
        }).ToList();

        var findings = new List<ReportFinding>();
        if (net[0] < 0)
            findings.Add(new(FindingSeverity.Warning, columns[0].Header, "Net loss", $"Expenses exceeded revenue by {FinancialReport.Money(-net[0])}.", Keys.NetIncome, 0, net[0]));
        if (revenue[1] > 0 && revenue[0] < revenue[1] * 0.8m)
            findings.Add(new(FindingSeverity.Warning, columns[0].Header, "Revenue down sharply",
                $"Revenue is {((revenue[1] - revenue[0]) / revenue[1]).ToString("0%", FinancialReport.Usd)} lower than the same period last year.", Keys.Revenue, 0, revenue[0] - revenue[1]));
        return Report(d, ReportKind.IncomeStatement, "Income Statement", $"For the period {FinancialReport.LongDate(from)} to {FinancialReport.LongDate(to)}, compared with the same period last year",
            from, to, columns, expanded,
            [
                "Includes posted journal entries only. Expenses are shown as positive amounts; negative amounts are in parentheses.",
                "Cost of goods sold is expense accounts 5000–5999 (materials, direct labor); other expenses are operating expenses.",
            ],
            findings, ["Net income isn't a loss (warning)", "Revenue isn't more than 20% below the same period last year (warning)"]);
    }

    private FinancialReport ProfitAndLoss(Data d, DateOnly from, DateOnly to, List<ReportPeriod> periods)
    {
        var spans = periods.Select(p => (p.Start, p.End)).ToList();
        var columns = periods.Select(p => new ReportColumn(p.Header, p.SubHeader, ColumnKind.Money)).ToList();
        if (periods.Count > 1)
        {
            spans.Add((from, to));
            columns.Add(new ReportColumn("Total", null, ColumnKind.Money));
        }
        var (rows, _, net) = ProfitRows(d, spans);
        var findings = new List<ReportFinding>();
        for (var i = 0; i < periods.Count; i++)
            if (net[i] < 0)
                findings.Add(new(FindingSeverity.Warning, columns[i].FullHeader, "Net loss", $"Expenses exceeded revenue by {FinancialReport.Money(-net[i])}.", Keys.NetIncome, i, net[i]));
        return Report(d, ReportKind.ProfitAndLoss, "Profit and Loss", $"{FinancialReport.LongDate(from)} to {FinancialReport.LongDate(to)}{(periods.Count > 1 ? $", by {SplitName(periods)}" : "")}",
            from, to, columns, rows,
            [
                "Includes posted journal entries only. Expenses are shown as positive amounts; negative amounts are in parentheses.",
                "Cost of goods sold is expense accounts 5000–5999 (materials, direct labor); other expenses are operating expenses.",
            ],
            findings, ["Net income for each period isn't a loss (warning)"]);
    }

    // ------------------------------------------------------------------ cash flow

    private FinancialReport CashFlow(Data d, DateOnly from, DateOnly to, List<ReportPeriod> periods)
    {
        var spans = periods.Select(p => (p.Start, p.End)).ToList();
        var columns = periods.Select(p => new ReportColumn(p.Header, p.SubHeader, ColumnKind.Money)).ToList();
        if (periods.Count > 1)
        {
            spans.Add((from, to));
            columns.Add(new ReportColumn("Total", null, ColumnKind.Money));
        }
        var cash = d.Accounts.Where(a => a.SystemTag == SystemAccountTag.Cash).ToList();
        decimal Change(Account a, (DateOnly Start, DateOnly End) s) => d.Balance(a, s.End) - d.Balance(a, s.Start.AddDays(-1));
        decimal CashAt(DateOnly x) => cash.Sum(a => d.Balance(a, x));

        var rows = new List<ReportRow>();
        decimal[] Section(string title, string subtotal, string key, IEnumerable<(Account Account, string Label, int Sign)> items, decimal[]? first = null, string? groupTitle = null)
        {
            rows.Add(Heading(ReportRowStyle.Section, title, spans.Count, title));
            var total = new decimal[spans.Count];
            if (first is not null)
            {
                rows.Add(new ReportRow(ReportRowStyle.Line, "Net income", first.Cast<decimal?>().ToArray(), Section: title, Key: Keys.NetIncome, IsCalculated: true));
                for (var i = 0; i < total.Length; i++) total[i] += first[i];
            }
            var lines = items.Select(x => (x.Account, x.Label, Values: spans.Select(s => x.Sign * Change(x.Account, s)).ToArray()))
                .Where(x => x.Values.Any(v => v != 0)).ToList();
            if (lines.Count > 0 && groupTitle is not null) rows.Add(Heading(ReportRowStyle.Group, groupTitle, spans.Count, title));
            foreach (var (a, label, values) in lines)
            {
                rows.Add(new ReportRow(ReportRowStyle.Line, label, values.Cast<decimal?>().ToArray(), a.Code, title, Key(a)));
                for (var i = 0; i < total.Length; i++) total[i] += values[i];
            }
            rows.Add(new ReportRow(ReportRowStyle.Subtotal, subtotal, total.Cast<decimal?>().ToArray(), Section: title, Key: key));
            return total;
        }

        var netIncome = spans.Select(s => d.Earnings(s.Start, s.End)).ToArray();
        var nonCash = d.Accounts.Where(a => a.SystemTag != SystemAccountTag.Cash).ToList();
        var operating = Section("Operating activities", "Net cash from operating activities", Keys.Operating,
            nonCash.Where(a => a.Type == AccountType.Asset && !IsNoncurrent(a)).Select(a => (a, $"(Increase) decrease in {a.Name}", -1))
                .Concat(nonCash.Where(a => a.Type == AccountType.Liability && !IsLongTerm(a)).Select(a => (a, $"Increase (decrease) in {a.Name}", 1))),
            netIncome, "Changes in working capital");
        var investing = Section("Investing activities", "Net cash from investing activities", Keys.Investing,
            nonCash.Where(a => a.Type == AccountType.Asset && IsNoncurrent(a)).Select(a => (a, $"(Purchase) sale of {a.Name}", -1)));
        var financing = Section("Financing activities", "Net cash from financing activities", Keys.Financing,
            nonCash.Where(a => a.Type == AccountType.Liability && IsLongTerm(a)).Select(a => (a, $"Borrowing (repayment): {a.Name}", 1))
                .Concat(nonCash.Where(a => a.Type == AccountType.Equity).Select(a => (a, $"Owner contributions (distributions): {a.Name}", 1))));

        var netChange = spans.Select((_, i) => operating[i] + investing[i] + financing[i]).ToArray();
        var beginning = spans.Select(s => CashAt(s.Start.AddDays(-1))).ToArray();
        var ending = netChange.Zip(beginning, (n, b) => n + b).ToArray();
        var actual = spans.Select(s => CashAt(s.End)).ToArray();
        rows.Add(new ReportRow(ReportRowStyle.Total, "Net change in cash", netChange.Cast<decimal?>().ToArray(), Key: Keys.NetChange));
        rows.Add(new ReportRow(ReportRowStyle.Line, "Cash at beginning of period", beginning.Cast<decimal?>().ToArray(), Key: Keys.BeginningCash));
        rows.Add(new ReportRow(ReportRowStyle.GrandTotal, "Cash at end of period", ending.Cast<decimal?>().ToArray(), Key: Keys.EndingCash));
        var difference = ending.Zip(actual, (e, a) => (decimal?)(e - a)).ToArray();
        rows.Add(new ReportRow(ReportRowStyle.Check, "Difference from cash balance (should be zero)", difference, Key: Keys.Difference));

        var findings = new List<ReportFinding>();
        for (var i = 0; i < spans.Count; i++)
        {
            var label = columns[i].FullHeader;
            if (difference[i] != 0)
                findings.Add(new(FindingSeverity.Critical, label, "Cash flow doesn't reconcile",
                    $"Calculated ending cash differs from the cash balance by {FinancialReport.Money(difference[i]!.Value)}. Review the trial balance.", Keys.Difference, i, difference[i]));
            if (ending[i] < 0)
                findings.Add(new(FindingSeverity.Critical, label, "Negative cash balance", $"Cash at the end of the period is {FinancialReport.Money(ending[i])}.", Keys.EndingCash, i, ending[i]));
            if (operating[i] < 0 && i < periods.Count)
                findings.Add(new(FindingSeverity.Warning, label, "Operations used cash",
                    $"Day-to-day operations used {FinancialReport.Money(-operating[i])} more cash than they brought in.", Keys.Operating, i, operating[i]));
        }
        return Report(d, ReportKind.CashFlow, "Statement of Cash Flows", $"{FinancialReport.LongDate(from)} to {FinancialReport.LongDate(to)}{(periods.Count > 1 ? $", by {SplitName(periods)}" : "")} (indirect method)",
            from, to, columns, rows,
            [
                "Indirect method: net income adjusted for changes in non-cash balance sheet accounts. Includes posted journal entries only.",
                "Assets 1500+ are investing activities; liabilities 2500+ and equity are financing activities; other balances are working capital.",
            ],
            findings.OrderBy(f => f.Severity).ThenBy(f => f.Column).ToList(),
            ["Ending cash agrees with the cash account balance (critical)", "Cash isn't negative at the end of a period (critical)", "Operations didn't use cash (warning)"]);
    }

    // ------------------------------------------------------------------ shared

    private FinancialReport Report(Data d, ReportKind kind, string title, string description, DateOnly from, DateOnly to,
        List<ReportColumn> columns, List<ReportRow> rows, List<string> notes, List<ReportFinding> findings, List<string> checks) =>
        new(kind, title, d.OrganizationName, d.OrganizationSlug, description, from, to, clock.GetUtcNow().UtcDateTime, columns, rows, notes, findings, checks);

    private async Task<Data> LoadAsync(DateOnly earliest, DateOnly to, CancellationToken ct)
    {
        var tenantId = tenantContext.RequireTenantId();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        var accounts = await db.Accounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct);
        // All history up to the end date is needed for balances; aggregated in memory so results are exact on every provider.
        var lines = await db.JournalLines.AsNoTracking()
            .Where(l => l.JournalEntry!.Status == JournalStatus.Posted && l.JournalEntry.Date <= to)
            .Select(l => new PostedLine(l.AccountId, l.JournalEntry!.Date, l.Debit, l.Credit)).ToListAsync(ct);
        var drafts = await db.JournalEntries.AsNoTracking().Where(j => j.Status == JournalStatus.Draft && j.Date >= earliest && j.Date <= to)
            .Select(j => j.Date).ToListAsync(ct);
        return new Data(tenant.Name, tenant.Slug, accounts, lines, drafts);
    }

    private static int CodeNumber(Account a) => int.TryParse(new string(a.Code.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0;
    private static bool IsNoncurrent(Account a) => a.Type == AccountType.Asset && a.SystemTag == SystemAccountTag.None && CodeNumber(a) >= 1500;
    private static bool IsLongTerm(Account a) => a.Type == AccountType.Liability && a.SystemTag == SystemAccountTag.None && CodeNumber(a) >= 2500;
    private static bool IsCostOfGoodsSold(Account a) => a.Type == AccountType.Expense && CodeNumber(a) is >= 5000 and < 6000;
    private static string Key(Account a) => $"account:{a.Id}";
    private static ReportRow Heading(ReportRowStyle style, string label, int columns, string section) => new(style, label, new decimal?[columns], Section: section);
    private static decimal?[] Sum(IReadOnlyList<ReportRow> rows, int columns) =>
        Enumerable.Range(0, columns).Select(i => (decimal?)rows.Sum(r => r.Values[i] ?? 0)).ToArray();
    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
    private static string SplitName(List<ReportPeriod> periods) =>
        periods[0].Header.StartsWith('Q') ? "quarter" : periods[0].Header.Length == 4 ? "year" : "month";

    private static string Span(DateOnly from, DateOnly to) => from.Year == to.Year
        ? $"{FinancialReport.ShortDate(from)} – {to.ToString("MMM d, yyyy", FinancialReport.Usd)}"
        : $"{from.ToString("MMM d, yyyy", FinancialReport.Usd)} – {to.ToString("MMM d, yyyy", FinancialReport.Usd)}";

    /// <summary>Row keys used to tie findings and tests to lines.</summary>
    public static class Keys
    {
        public const string TotalAssets = "total-assets", TotalLiabilities = "total-liabilities", TotalEquity = "total-equity";
        public const string LiabilitiesAndEquity = "liabilities-and-equity", Difference = "difference";
        public const string RetainedEarnings = "retained-earnings", NetIncome = "net-income";
        public const string Revenue = "revenue", CostOfGoodsSold = "cost-of-goods-sold", GrossProfit = "gross-profit", GrossMargin = "gross-margin";
        public const string OperatingExpenses = "operating-expenses", NetMargin = "net-margin";
        public const string Operating = "operating", Investing = "investing", Financing = "financing";
        public const string NetChange = "net-change", BeginningCash = "beginning-cash", EndingCash = "ending-cash";
        public static string Account(Guid id) => $"account:{id}";
    }

    private sealed record PostedLine(Guid AccountId, DateOnly Date, decimal Debit, decimal Credit);

    private sealed class Data(string name, string slug, List<Account> accounts, List<PostedLine> lines, List<DateOnly> draftDates)
    {
        private readonly Dictionary<Guid, List<PostedLine>> _byAccount = lines.GroupBy(l => l.AccountId).ToDictionary(g => g.Key, g => g.OrderBy(l => l.Date).ToList());
        private readonly HashSet<Guid> _profitAndLoss = accounts.Where(a => a.Type is AccountType.Revenue or AccountType.Expense).Select(a => a.Id).ToHashSet();

        public string OrganizationName { get; } = name;
        public string OrganizationSlug { get; } = slug;
        public List<Account> Accounts { get; } = accounts;
        public List<DateOnly> DraftDates { get; } = draftDates;

        /// <summary>Balance in the account's normal direction at the end of <paramref name="asOf"/>.</summary>
        public decimal Balance(Account a, DateOnly asOf) => Activity(a, DateOnly.MinValue, asOf);

        /// <summary>Net activity in the account's normal direction from <paramref name="start"/> to <paramref name="end"/>.</summary>
        public decimal Activity(Account a, DateOnly start, DateOnly end)
        {
            if (!_byAccount.TryGetValue(a.Id, out var ls)) return 0m;
            decimal debit = 0, credit = 0;
            foreach (var l in ls)
            {
                if (l.Date > end) break;
                if (l.Date < start) continue;
                debit += l.Debit;
                credit += l.Credit;
            }
            return Account.NormalBalance(a.Type, debit, credit);
        }

        /// <summary>Revenue minus expenses, i.e. Σ(credit − debit) over revenue and expense accounts.</summary>
        public decimal Earnings(DateOnly? start, DateOnly end)
        {
            decimal total = 0;
            foreach (var id in _profitAndLoss)
            {
                if (!_byAccount.TryGetValue(id, out var ls)) continue;
                foreach (var l in ls)
                {
                    if (l.Date > end) break;
                    if (start is { } s && l.Date < s) continue;
                    total += l.Credit - l.Debit;
                }
            }
            return total;
        }
    }
}
