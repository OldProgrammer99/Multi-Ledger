using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;

namespace MultiLedger.Infrastructure.Services;

/// <summary>
/// General ledger and reports, computed from posted journal lines.
/// Monetary aggregation is done in memory so results are identical across database providers
/// (SQLite stores decimals as text and cannot SUM them exactly).
/// </summary>
public sealed class LedgerService(AppDbContext db, TimeProvider clock)
{
    public async Task<AccountLedgerDto> GetAccountLedgerAsync(Guid accountId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct)
            ?? throw new NotFoundException("Account", accountId);

        var q = db.JournalLines.AsNoTracking()
            .Where(l => l.AccountId == accountId && l.JournalEntry!.Status == JournalStatus.Posted);
        if (to.HasValue) q = q.Where(l => l.JournalEntry!.Date <= to.Value);

        var rows = await q.Select(l => new
        {
            l.Debit, l.Credit, l.Description,
            l.JournalEntryId, l.JournalEntry!.Number, l.JournalEntry.Date, l.JournalEntry.Memo
        }).ToListAsync(ct);

        var before = from.HasValue ? rows.Where(r => r.Date < from.Value).ToList() : [];
        var opening = Account.NormalBalance(account.Type, before.Sum(r => r.Debit), before.Sum(r => r.Credit));

        var running = opening;
        var lines = new List<LedgerLineDto>();
        foreach (var r in rows.Where(r => !from.HasValue || r.Date >= from.Value).OrderBy(r => r.Date).ThenBy(r => r.Number))
        {
            running += Account.NormalBalance(account.Type, r.Debit, r.Credit);
            lines.Add(new LedgerLineDto(r.Date, r.JournalEntryId, r.Number, r.Memo, r.Description, r.Debit, r.Credit, running));
        }

        return new AccountLedgerDto(account.Id, account.Code, account.Name, account.Type, from, to,
            opening, lines, lines.Sum(l => l.Debit), lines.Sum(l => l.Credit), running);
    }

    public async Task<TrialBalanceDto> GetTrialBalanceAsync(DateOnly? asOf, CancellationToken ct = default)
    {
        var date = asOf ?? Today();
        var accounts = await db.Accounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct);
        var totals = await PostedTotalsByAccountAsync(date, ct);

        var rows = new List<TrialBalanceRowDto>();
        foreach (var a in accounts)
        {
            if (!totals.TryGetValue(a.Id, out var t)) continue;
            var net = t.Debit - t.Credit;
            if (net == 0) continue;
            rows.Add(new TrialBalanceRowDto(a.Id, a.Code, a.Name, a.Type, net > 0 ? net : 0, net < 0 ? -net : 0));
        }
        var totalDebit = rows.Sum(r => r.Debit);
        var totalCredit = rows.Sum(r => r.Credit);
        return new TrialBalanceDto(date, rows, totalDebit, totalCredit, totalDebit == totalCredit);
    }

    public async Task<DashboardDto> GetDashboardAsync(CancellationToken ct = default)
    {
        var today = Today();
        var accounts = await db.Accounts.AsNoTracking().ToListAsync(ct);
        var totals = await PostedTotalsByAccountAsync(today, ct);

        decimal BalanceOf(SystemAccountTag tag)
        {
            var a = accounts.FirstOrDefault(x => x.SystemTag == tag);
            return a is not null && totals.TryGetValue(a.Id, out var t) ? Account.NormalBalance(a.Type, t.Debit, t.Credit) : 0m;
        }

        var yearStart = new DateOnly(today.Year, 1, 1);
        var revenueIds = accounts.Where(a => a.Type == AccountType.Revenue).Select(a => a.Id).ToList();
        var revenueLines = await db.JournalLines.AsNoTracking()
            .Where(l => revenueIds.Contains(l.AccountId) && l.JournalEntry!.Status == JournalStatus.Posted
                        && l.JournalEntry.Date >= yearStart && l.JournalEntry.Date <= today)
            .Select(l => new { l.Debit, l.Credit }).ToListAsync(ct);

        var openStatuses = new[] { InvoiceStatus.Issued, InvoiceStatus.PartiallyPaid };
        var openInvoices = await db.Invoices.AsNoTracking().Where(i => openStatuses.Contains(i.Status))
            .Select(i => i.DueDate).ToListAsync(ct);

        var openPoStatuses = new[] { PurchaseOrderStatus.Issued, PurchaseOrderStatus.PartiallyPaid };
        var openPos = await db.PurchaseOrders.AsNoTracking().Where(p => openPoStatuses.Contains(p.Status))
            .Select(p => new { p.Total, p.AmountPaid }).ToListAsync(ct);

        return new DashboardDto(
            CashBalance: BalanceOf(SystemAccountTag.Cash),
            AccountsReceivable: BalanceOf(SystemAccountTag.AccountsReceivable),
            RevenueYearToDate: revenueLines.Sum(l => l.Credit - l.Debit),
            OpenInvoices: openInvoices.Count,
            OverdueInvoices: openInvoices.Count(d => d < today),
            OpenEstimates: await db.Estimates.CountAsync(e => e.Status == EstimateStatus.Draft || e.Status == EstimateStatus.Sent || e.Status == EstimateStatus.Accepted, ct),
            ActiveClients: await db.Clients.CountAsync(c => c.IsActive, ct),
            OpenPurchaseOrders: openPos.Count,
            PurchaseOrderCommitments: openPos.Sum(p => p.Total - p.AmountPaid));
    }

    private async Task<Dictionary<Guid, (decimal Debit, decimal Credit)>> PostedTotalsByAccountAsync(DateOnly asOf, CancellationToken ct)
    {
        var lines = await db.JournalLines.AsNoTracking()
            .Where(l => l.JournalEntry!.Status == JournalStatus.Posted && l.JournalEntry.Date <= asOf)
            .Select(l => new { l.AccountId, l.Debit, l.Credit })
            .ToListAsync(ct);
        return lines.GroupBy(l => l.AccountId)
            .ToDictionary(g => g.Key, g => (g.Sum(x => x.Debit), g.Sum(x => x.Credit)));
    }

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
}
