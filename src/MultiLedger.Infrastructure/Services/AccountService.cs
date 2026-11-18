using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;

namespace MultiLedger.Infrastructure.Services;

/// <summary>Chart of accounts for the current tenant.</summary>
public sealed class AccountService(AppDbContext db)
{
    public async Task<IReadOnlyList<AccountDto>> ListAsync(bool includeInactive = true, CancellationToken ct = default)
    {
        var q = db.Accounts.AsNoTracking();
        if (!includeInactive) q = q.Where(a => a.IsActive);
        return (await q.OrderBy(a => a.Code).ToListAsync(ct)).Select(a => a.ToDto()).ToList();
    }

    public async Task<AccountDto> GetAsync(Guid id, CancellationToken ct = default) =>
        (await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Account", id)).ToDto();

    public async Task<AccountDto> CreateAsync(UpsertAccountRequest req, CancellationToken ct = default)
    {
        Validate(req);
        var code = req.Code.Trim();
        if (await db.Accounts.AnyAsync(a => a.Code == code, ct)) throw new DomainException($"Account code {code} already exists.");
        var account = new Account { Code = code, Name = req.Name.Trim(), Type = req.Type, Description = req.Description, IsActive = req.IsActive };
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        return account.ToDto();
    }

    public async Task<AccountDto> UpdateAsync(Guid id, UpsertAccountRequest req, CancellationToken ct = default)
    {
        Validate(req);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Account", id);
        var code = req.Code.Trim();
        if (code != account.Code && await db.Accounts.AnyAsync(a => a.Code == code && a.Id != id, ct))
            throw new DomainException($"Account code {code} already exists.");

        if (req.Type != account.Type)
        {
            if (account.SystemTag != SystemAccountTag.None) throw new DomainException("The type of a system account cannot be changed.");
            if (await db.JournalLines.AnyAsync(l => l.AccountId == id, ct))
                throw new DomainException("The type of an account with journal activity cannot be changed.");
        }
        if (!req.IsActive && account.SystemTag != SystemAccountTag.None)
            throw new DomainException("System accounts cannot be deactivated.");

        account.Code = code;
        account.Name = req.Name.Trim();
        account.Type = req.Type;
        account.Description = req.Description;
        account.IsActive = req.IsActive;
        await db.SaveChangesAsync(ct);
        return account.ToDto();
    }

    private static void Validate(UpsertAccountRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Code) || req.Code.Trim().Length > 20) throw new DomainException("Account code is required (max 20 characters).");
        if (string.IsNullOrWhiteSpace(req.Name)) throw new DomainException("Account name is required.");
        if (!Enum.IsDefined(req.Type)) throw new DomainException("Invalid account type.");
    }
}
