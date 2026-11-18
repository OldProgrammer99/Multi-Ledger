using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Reports;

public enum BalanceSheetSection
{
    Assets = 1,
    Liabilities = 2,
    Equity = 3
}

public enum FindingSeverity
{
    Critical = 1,
    Warning = 2
}

/// <summary>One column of the report: the balance sheet as of <paramref name="AsOf"/>.</summary>
/// <param name="IsPartialYear">True for the current year, which is reported to date rather than to December 31.</param>
public sealed record BalanceSheetPeriod(int Year, DateOnly AsOf, bool IsPartialYear)
{
    public string Label => IsPartialYear ? $"{Year} to {AsOf.ToString("MMM d", CultureInfo.InvariantCulture)}" : Year.ToString(CultureInfo.InvariantCulture);
}

/// <summary>One line of the statement. <see cref="Amounts"/>[i] is the amount for period i.</summary>
/// <param name="IsComputed">Calculated from revenue and expense accounts rather than read from one account.</param>
public sealed record BalanceSheetRow(string Key, BalanceSheetSection Section, string? Code, string Name, IReadOnlyList<decimal> Amounts, bool IsComputed = false);

public sealed record BalanceSheetTotals(decimal Assets, decimal Liabilities, decimal Equity)
{
    public decimal LiabilitiesAndEquity => Liabilities + Equity;
    /// <summary>Assets − (liabilities + equity). Zero whenever the books are consistent.</summary>
    public decimal Difference => Assets - LiabilitiesAndEquity;
}

/// <summary>A problem found in the figures.</summary>
/// <param name="RowKey">The row to highlight (see <see cref="BalanceSheetKeys"/>), or null if the problem isn't tied to one line.</param>
public sealed record BalanceSheetFinding(FindingSeverity Severity, int Year, string Title, string Detail, string? RowKey, decimal? Amount);

public sealed record BalanceSheetReport(
    string OrganizationName,
    string OrganizationSlug,
    DateTime GeneratedUtc,
    IReadOnlyList<BalanceSheetPeriod> Periods,
    IReadOnlyList<BalanceSheetRow> Rows,
    IReadOnlyList<BalanceSheetTotals> Totals,
    IReadOnlyList<BalanceSheetFinding> Findings)
{
    public IEnumerable<BalanceSheetRow> RowsIn(BalanceSheetSection section) => Rows.Where(r => r.Section == section);
    public int CriticalCount => Findings.Count(f => f.Severity == FindingSeverity.Critical);
    public int WarningCount => Findings.Count(f => f.Severity == FindingSeverity.Warning);
}

/// <summary>Row keys used to tie findings to lines of the statement.</summary>
public static class BalanceSheetKeys
{
    public const string TotalAssets = "total-assets";
    public const string TotalLiabilities = "total-liabilities";
    public const string TotalEquity = "total-equity";
    public const string PriorYearsEarnings = "prior-years-earnings";
    public const string NetIncome = "net-income";
    public const string Difference = "difference";
    public static string Account(Guid accountId) => $"account:{accountId}";
}

/// <summary>
/// Year-end balance sheets (one column per calendar year) built from posted journal lines, plus
/// checks for major problems. Uses the tenant-filtered DbContext, so a report only ever contains the
/// requesting organization's data.
/// </summary>
public sealed class BalanceSheetService(AppDbContext db, TenantContext tenantContext, TimeProvider clock)
{
    public const int MaxYears = 10;
    public const int SeriouslyOverdueDays = 90;
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static readonly CultureInfo Usd = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Builds the report for <paramref name="fromYear"/>..<paramref name="toYear"/> (default: the last three years, ending this year).</summary>
    public async Task<BalanceSheetReport> BuildAsync(int? fromYear, int? toYear, CancellationToken ct = default)
    {
        var tenantId = tenantContext.RequireTenantId();
        var today = Today();
        var to = toYear ?? today.Year;
        var from = fromYear ?? to - 2;
        if (to > today.Year) throw new DomainException($"The last year can't be later than {today.Year}.");
        if (from < 1900 || from > to) throw new DomainException("The first year must be on or before the last year.");
        if (to - from + 1 > MaxYears) throw new DomainException($"A balance sheet export can cover at most {MaxYears} years.");

        var periods = Enumerable.Range(from, to - from + 1)
            .Select(y => new DateOnly(y, 12, 31) <= today ? new BalanceSheetPeriod(y, new DateOnly(y, 12, 31), false) : new BalanceSheetPeriod(y, today, true))
            .ToList();
        var firstDay = new DateOnly(from, 1, 1);
        var lastAsOf = periods[^1].AsOf;

        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        var accounts = await db.Accounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct);
        // Aggregated in memory, like LedgerService, so results are exact on every database provider.
        var lines = await db.JournalLines.AsNoTracking()
            .Where(l => l.JournalEntry!.Status == JournalStatus.Posted && l.JournalEntry.Date <= lastAsOf)
            .Select(l => new PostedLine(l.AccountId, l.JournalEntry!.Date, l.Debit, l.Credit))
            .ToListAsync(ct);
        var draftDates = await db.JournalEntries.AsNoTracking()
            .Where(j => j.Status == JournalStatus.Draft && j.Date >= firstDay && j.Date <= lastAsOf)
            .Select(j => j.Date)
            .ToListAsync(ct);

        var linesByAccount = lines.GroupBy(l => l.AccountId).ToDictionary(g => g.Key, g => g.ToList());
        decimal BalanceOf(Account a, DateOnly asOf)
        {
            if (!linesByAccount.TryGetValue(a.Id, out var ls)) return 0m;
            var upTo = ls.Where(l => l.Date <= asOf).ToList();
            return Account.NormalBalance(a.Type, upTo.Sum(l => l.Debit), upTo.Sum(l => l.Credit));
        }

        // Net income = revenue − expenses = Σ(credit − debit) over all revenue and expense lines.
        var profitAndLossIds = accounts.Where(a => a.Type is AccountType.Revenue or AccountType.Expense).Select(a => a.Id).ToHashSet();
        var profitAndLossLines = lines.Where(l => profitAndLossIds.Contains(l.AccountId)).ToList();
        decimal Earnings(DateOnly? start, DateOnly end) =>
            profitAndLossLines.Where(l => (start is null || l.Date >= start.Value) && l.Date <= end).Sum(l => l.Credit - l.Debit);

        var rows = new List<BalanceSheetRow>();
        foreach (var (section, type) in new[]
                 {
                     (BalanceSheetSection.Assets, AccountType.Asset),
                     (BalanceSheetSection.Liabilities, AccountType.Liability),
                     (BalanceSheetSection.Equity, AccountType.Equity)
                 })
        {
            foreach (var account in accounts.Where(a => a.Type == type))
            {
                var amounts = periods.Select(p => BalanceOf(account, p.AsOf)).ToList();
                if (amounts.All(x => x == 0)) continue;
                rows.Add(new BalanceSheetRow(BalanceSheetKeys.Account(account.Id), section, account.Code, account.Name, amounts));
            }
        }
        // Without year-end closing entries, profit stays in the revenue/expense accounts; bring it into equity here.
        rows.Add(new BalanceSheetRow(BalanceSheetKeys.PriorYearsEarnings, BalanceSheetSection.Equity, null, "Prior years' net income",
            periods.Select(p => Earnings(null, new DateOnly(p.Year, 1, 1).AddDays(-1))).ToList(), IsComputed: true));
        rows.Add(new BalanceSheetRow(BalanceSheetKeys.NetIncome, BalanceSheetSection.Equity, null, "Net income for the year",
            periods.Select(p => Earnings(new DateOnly(p.Year, 1, 1), p.AsOf)).ToList(), IsComputed: true));

        var totals = periods.Select((_, i) => new BalanceSheetTotals(
            rows.Where(r => r.Section == BalanceSheetSection.Assets).Sum(r => r.Amounts[i]),
            rows.Where(r => r.Section == BalanceSheetSection.Liabilities).Sum(r => r.Amounts[i]),
            rows.Where(r => r.Section == BalanceSheetSection.Equity).Sum(r => r.Amounts[i]))).ToList();

        var findings = new List<BalanceSheetFinding>();
        var cash = accounts.FirstOrDefault(a => a.SystemTag == SystemAccountTag.Cash);
        var receivables = accounts.FirstOrDefault(a => a.SystemTag == SystemAccountTag.AccountsReceivable);
        for (var i = 0; i < periods.Count; i++)
        {
            var p = periods[i];
            var t = totals[i];

            if (t.Difference != 0)
                findings.Add(new(FindingSeverity.Critical, p.Year, "Balance sheet does not balance",
                    $"Assets differ from liabilities plus equity by {Money(t.Difference)}. Posted entries always balance, so this points to a data problem. Review the trial balance.",
                    BalanceSheetKeys.Difference, t.Difference));

            if (t.Equity < 0)
                findings.Add(new(FindingSeverity.Critical, p.Year, "Liabilities exceed assets",
                    $"Total equity is {Money(t.Equity)}: the organization owes {Money(-t.Equity)} more than it owns.",
                    BalanceSheetKeys.TotalEquity, t.Equity));

            var cashBalance = cash is null ? 0m : BalanceOf(cash, p.AsOf);
            if (cash is not null && cashBalance < 0)
                findings.Add(new(FindingSeverity.Critical, p.Year, "Negative cash balance",
                    $"{cash.Name} is {Money(cashBalance)}. Cash can't go below zero; look for unrecorded deposits or payments recorded twice.",
                    BalanceSheetKeys.Account(cash.Id), cashBalance));

            foreach (var account in accounts.Where(a => (a.Type is AccountType.Asset or AccountType.Liability) && a.Id != cash?.Id))
            {
                var balance = BalanceOf(account, p.AsOf);
                if (balance >= 0) continue;
                var (normal, actual) = account.Type == AccountType.Asset ? ("debit", "credit") : ("credit", "debit");
                findings.Add(new(FindingSeverity.Warning, p.Year, $"Unusual balance: {account.Name}",
                    $"{account.Code} {account.Name} has a {actual} balance of {Money(-balance)}. {account.Type} accounts normally carry {normal} balances; check for misposted entries.",
                    BalanceSheetKeys.Account(account.Id), balance));
            }

            var netIncome = rows.Single(r => r.Key == BalanceSheetKeys.NetIncome).Amounts[i];
            if (netIncome < 0)
                findings.Add(new(FindingSeverity.Warning, p.Year, "Net loss",
                    $"Expenses exceeded revenue by {Money(-netIncome)} in {p.Label}.",
                    BalanceSheetKeys.NetIncome, netIncome));

            var liquid = cashBalance + (receivables is null ? 0m : BalanceOf(receivables, p.AsOf));
            if (t.Equity >= 0 && t.Liabilities > 0 && liquid < t.Liabilities)
            {
                var coverage = Math.Max(liquid, 0m) / t.Liabilities;
                findings.Add(new(FindingSeverity.Warning, p.Year, "Cash and receivables don't cover liabilities",
                    $"Cash and receivables of {Money(liquid)} cover {coverage.ToString("0%", Usd)} of liabilities ({Money(t.Liabilities)}). Paying what is owed could be difficult.",
                    BalanceSheetKeys.TotalLiabilities, liquid - t.Liabilities));
            }

            var drafts = draftDates.Count(d => d.Year == p.Year);
            if (drafts > 0)
                findings.Add(new(FindingSeverity.Warning, p.Year, "Unposted journal entries",
                    drafts == 1
                        ? $"1 draft journal entry dated in {p.Year} is not posted, so it is not included in these figures."
                        : $"{drafts} draft journal entries dated in {p.Year} are not posted, so they are not included in these figures.",
                    null, null));
        }

        // Invoice balances are only known as of today, so this check applies to a period that ends today.
        var latest = periods[^1];
        if (latest.AsOf == today)
        {
            var cutoff = today.AddDays(-SeriouslyOverdueDays);
            var openStatuses = new[] { InvoiceStatus.Issued, InvoiceStatus.PartiallyPaid };
            var overdue = await db.Invoices.AsNoTracking()
                .Where(inv => openStatuses.Contains(inv.Status) && inv.DueDate < cutoff)
                .Select(inv => new { inv.Total, inv.AmountPaid })
                .ToListAsync(ct);
            var overdueAmount = overdue.Sum(inv => inv.Total - inv.AmountPaid);
            if (overdueAmount > 0)
                findings.Add(new(FindingSeverity.Warning, latest.Year, "Receivables seriously overdue",
                    $"{overdue.Count} invoice{(overdue.Count == 1 ? "" : "s")} totaling {Money(overdueAmount)} {(overdue.Count == 1 ? "is" : "are")} more than {SeriouslyOverdueDays} days past due and may not be collectible.",
                    receivables is null ? null : BalanceSheetKeys.Account(receivables.Id), overdueAmount));
        }

        return new BalanceSheetReport(tenant.Name, tenant.Slug, clock.GetUtcNow().UtcDateTime, periods, rows, totals,
            findings.OrderBy(f => f.Severity).ThenBy(f => f.Year).ToList());
    }

    /// <summary>Builds the report and renders it as an Excel workbook.</summary>
    public async Task<ExportFile> ExportXlsxAsync(int? fromYear, int? toYear, CancellationToken ct = default)
    {
        var report = await BuildAsync(fromYear, toYear, ct);
        var first = report.Periods[0].Year;
        var last = report.Periods[^1].Year;
        var years = first == last ? $"{first}" : $"{first}-{last}";
        return new ExportFile($"{report.OrganizationSlug}-balance-sheet-{years}.xlsx", XlsxContentType, BalanceSheetWorkbook.Build(report));
    }

    internal static string Money(decimal amount) => amount.ToString("C", Usd);

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private sealed record PostedLine(Guid AccountId, DateOnly Date, decimal Debit, decimal Credit);
}
