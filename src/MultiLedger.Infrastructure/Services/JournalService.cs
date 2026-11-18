using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;

namespace MultiLedger.Infrastructure.Services;

/// <summary>General journal: manual entries plus system postings from invoices and payments.</summary>
public sealed class JournalService(AppDbContext db, TimeProvider clock)
{
    public async Task<IReadOnlyList<JournalEntryDto>> ListAsync(DateOnly? from = null, DateOnly? to = null, JournalStatus? status = null, CancellationToken ct = default)
    {
        var q = db.JournalEntries.AsNoTracking().Include(j => j.Lines).ThenInclude(l => l.Account).AsQueryable();
        if (from.HasValue) q = q.Where(j => j.Date >= from.Value);
        if (to.HasValue) q = q.Where(j => j.Date <= to.Value);
        if (status.HasValue) q = q.Where(j => j.Status == status.Value);
        var list = await q.OrderByDescending(j => j.Date).ThenByDescending(j => j.Number).AsSplitQuery().ToListAsync(ct);
        return list.Select(j => j.ToDto()).ToList();
    }

    public async Task<JournalEntryDto> GetAsync(Guid id, CancellationToken ct = default) =>
        (await LoadAsync(id, tracking: false, ct)).ToDto();

    public async Task<JournalEntryDto> CreateDraftAsync(UpsertJournalEntryRequest req, CancellationToken ct = default)
    {
        await ValidateAccountsAsync(req.Lines, ct);
        var entry = new JournalEntry { Number = await NextNumberAsync(ct), Date = req.Date, Memo = (req.Memo ?? "").Trim(), Source = JournalSource.Manual };
        entry.ReplaceLines(req.Lines.Select(l => (l.AccountId, l.Debit, l.Credit, l.Description)));
        entry.Validate();
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        return (await LoadAsync(entry.Id, false, ct)).ToDto();
    }

    public async Task<JournalEntryDto> UpdateDraftAsync(Guid id, UpsertJournalEntryRequest req, CancellationToken ct = default)
    {
        var entry = await LoadAsync(id, tracking: true, ct);
        if (entry.Status != JournalStatus.Draft) throw new DomainException("Posted journal entries cannot be modified; reverse them instead.");
        if (entry.Source != JournalSource.Manual) throw new DomainException("System-generated entries cannot be edited.");
        await ValidateAccountsAsync(req.Lines, ct);
        db.JournalLines.RemoveRange(entry.Lines);
        entry.Date = req.Date;
        entry.Memo = (req.Memo ?? "").Trim();
        entry.ReplaceLines(req.Lines.Select(l => (l.AccountId, l.Debit, l.Credit, l.Description)));
        entry.Validate();
        foreach (var line in entry.Lines) db.JournalLines.Add(line);
        await db.SaveChangesAsync(ct);
        return (await LoadAsync(id, false, ct)).ToDto();
    }

    public async Task DeleteDraftAsync(Guid id, CancellationToken ct = default)
    {
        var entry = await LoadAsync(id, tracking: true, ct);
        if (entry.Status != JournalStatus.Draft) throw new DomainException("Posted journal entries cannot be deleted; reverse them instead.");
        db.JournalEntries.Remove(entry);
        await db.SaveChangesAsync(ct);
    }

    public async Task<JournalEntryDto> PostAsync(Guid id, CancellationToken ct = default)
    {
        var entry = await LoadAsync(id, tracking: true, ct);
        await ValidateAccountsAsync(entry.Lines.Select(l => new JournalLineInput(l.AccountId, l.Debit, l.Credit, l.Description)).ToList(), ct);
        entry.Post(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        return entry.ToDto();
    }

    public async Task<JournalEntryDto> ReverseAsync(Guid id, ReverseJournalEntryRequest req, CancellationToken ct = default)
    {
        var entry = await LoadAsync(id, tracking: true, ct);
        if (entry.Source is JournalSource.Invoice or JournalSource.Payment)
            throw new DomainException("Entries created by invoices or payments are reversed by voiding the source document.");
        var reversal = await ReverseInternalAsync(entry, req.Date, req.Memo, ct);
        await db.SaveChangesAsync(ct);
        return (await LoadAsync(reversal.Id, false, ct)).ToDto();
    }

    /// <summary>Creates and posts a system entry. The caller is responsible for SaveChanges.</summary>
    internal async Task<JournalEntry> CreatePostedSystemEntryAsync(
        DateOnly date, string memo, JournalSource source, Guid sourceId,
        IEnumerable<(Guid AccountId, decimal Debit, decimal Credit, string? Description)> lines, CancellationToken ct)
    {
        var entry = new JournalEntry { Number = await NextNumberAsync(ct), Date = date, Memo = memo, Source = source, SourceId = sourceId };
        foreach (var l in lines.Where(l => l.Debit != 0 || l.Credit != 0))
            entry.AddLine(l.AccountId, l.Debit, l.Credit, l.Description);
        entry.Post(clock.GetUtcNow().UtcDateTime);
        db.JournalEntries.Add(entry);
        return entry;
    }

    /// <summary>Creates and posts a reversal of a posted entry. The caller is responsible for SaveChanges.</summary>
    internal async Task<JournalEntry> ReverseInternalAsync(JournalEntry entry, DateOnly? date, string? memo, CancellationToken ct)
    {
        var reversal = entry.CreateReversal(await NextNumberAsync(ct), date ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), memo);
        reversal.Post(clock.GetUtcNow().UtcDateTime);
        db.JournalEntries.Add(reversal);
        return reversal;
    }

    /// <summary>
    /// Returns the tenant's system account for <paramref name="tag"/>. If a tenant created before that system
    /// account existed lacks it, it is added from the default chart (saved with the caller's SaveChanges).
    /// </summary>
    internal async Task<Account> GetSystemAccountAsync(SystemAccountTag tag, CancellationToken ct)
    {
        var account = db.Accounts.Local.FirstOrDefault(a => a.SystemTag == tag)
                      ?? await db.Accounts.SingleOrDefaultAsync(a => a.SystemTag == tag, ct);
        if (account is not null) return account;

        var template = DefaultChartOfAccounts.Create().FirstOrDefault(a => a.SystemTag == tag)
            ?? throw new DomainException($"The required system account '{tag}' is missing from your chart of accounts.");
        if (await db.Accounts.AnyAsync(a => a.Code == template.Code, ct))
            throw new DomainException($"The required system account '{template.Name}' is missing and code {template.Code} is already in use.");
        db.Accounts.Add(template);
        return template;
    }

    internal async Task<int> NextNumberAsync(CancellationToken ct)
    {
        var dbMax = await db.JournalEntries.MaxAsync(j => (int?)j.Number, ct) ?? 0;
        var localMax = db.JournalEntries.Local.Select(j => j.Number).DefaultIfEmpty(0).Max();
        return Math.Max(dbMax, localMax) + 1;
    }

    private async Task<JournalEntry> LoadAsync(Guid id, bool tracking, CancellationToken ct)
    {
        var q = db.JournalEntries.Include(j => j.Lines).ThenInclude(l => l.Account).AsQueryable();
        if (!tracking) q = q.AsNoTracking();
        return await q.SingleOrDefaultAsync(j => j.Id == id, ct) ?? throw new NotFoundException("Journal entry", id);
    }

    /// <summary>Every referenced account must exist in the current tenant (query filter) and be active.</summary>
    private async Task ValidateAccountsAsync(IReadOnlyList<JournalLineInput>? lines, CancellationToken ct)
    {
        if (lines is null || lines.Count == 0) throw new DomainException("A journal entry requires at least two lines.");
        var ids = lines.Select(l => l.AccountId).Distinct().ToList();
        var found = await db.Accounts.Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.IsActive }).ToListAsync(ct);
        var missing = ids.FirstOrDefault(id => found.All(f => f.Id != id));
        if (missing != Guid.Empty || ids.Contains(Guid.Empty)) throw new NotFoundException("Account", missing);
        if (found.Any(f => !f.IsActive)) throw new DomainException("Journal lines cannot use inactive accounts.");
    }
}
