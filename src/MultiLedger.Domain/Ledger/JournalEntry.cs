using MultiLedger.Domain.Common;

namespace MultiLedger.Domain.Ledger;

public enum JournalStatus
{
    Draft = 1,
    Posted = 2
}

public enum JournalSource
{
    Manual = 1,
    Invoice = 2,
    Payment = 3,
    Reversal = 4,
    Payroll = 5
}

/// <summary>A general-journal entry. Once posted it is immutable; corrections are made by reversal.</summary>
public class JournalEntry : TenantEntity
{
    public int Number { get; set; }
    public DateOnly Date { get; set; }
    public string Memo { get; set; } = string.Empty;
    public JournalStatus Status { get; set; } = JournalStatus.Draft;
    public JournalSource Source { get; set; } = JournalSource.Manual;
    public Guid? SourceId { get; set; }
    public Guid? ReversalOfId { get; set; }
    public Guid? ReversedById { get; set; }
    public DateTime? PostedUtc { get; set; }
    public List<JournalLine> Lines { get; set; } = [];

    public decimal TotalDebits => Lines.Sum(l => l.Debit);
    public decimal TotalCredits => Lines.Sum(l => l.Credit);

    public JournalLine AddLine(Guid accountId, decimal debit, decimal credit, string? description = null)
    {
        EnsureDraft();
        var line = new JournalLine
        {
            TenantId = TenantId,
            JournalEntryId = Id,
            AccountId = accountId,
            Debit = debit,
            Credit = credit,
            Description = description
        };
        ValidateLine(line);
        Lines.Add(line);
        return line;
    }

    public void ReplaceLines(IEnumerable<(Guid AccountId, decimal Debit, decimal Credit, string? Description)> lines)
    {
        EnsureDraft();
        Lines.Clear();
        foreach (var l in lines) AddLine(l.AccountId, l.Debit, l.Credit, l.Description);
    }

    /// <summary>Throws if the entry is not a valid, balanced double-entry transaction.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Memo)) throw new DomainException("A journal entry requires a memo.");
        if (Lines.Count < 2) throw new DomainException("A journal entry requires at least two lines.");
        foreach (var line in Lines) ValidateLine(line);
        if (TotalDebits != TotalCredits)
            throw new DomainException($"Journal entry is out of balance: debits {TotalDebits:0.00} do not equal credits {TotalCredits:0.00}.");
        if (TotalDebits == 0) throw new DomainException("A journal entry must have a non-zero amount.");
    }

    public void Post(DateTime nowUtc)
    {
        EnsureDraft();
        Validate();
        Status = JournalStatus.Posted;
        PostedUtc = nowUtc;
    }

    /// <summary>Creates a draft entry that exactly offsets this posted entry.</summary>
    public JournalEntry CreateReversal(int number, DateOnly date, string? memo = null)
    {
        if (Status != JournalStatus.Posted) throw new DomainException("Only posted entries can be reversed.");
        if (ReversedById.HasValue) throw new DomainException("This entry has already been reversed.");
        if (Source == JournalSource.Reversal) throw new DomainException("A reversal entry cannot itself be reversed.");

        var reversal = new JournalEntry
        {
            TenantId = TenantId,
            Number = number,
            Date = date,
            Memo = memo ?? $"Reversal of JE #{Number}: {Memo}",
            Source = JournalSource.Reversal,
            SourceId = Id,
            ReversalOfId = Id
        };
        foreach (var line in Lines)
            reversal.AddLine(line.AccountId, line.Credit, line.Debit, line.Description);
        ReversedById = reversal.Id;
        return reversal;
    }

    private void EnsureDraft()
    {
        if (Status != JournalStatus.Draft) throw new DomainException("Posted journal entries cannot be modified.");
    }

    private static void ValidateLine(JournalLine line)
    {
        if (line.AccountId == Guid.Empty) throw new DomainException("Every journal line requires an account.");
        if (line.Debit < 0 || line.Credit < 0) throw new DomainException("Debits and credits cannot be negative.");
        if ((line.Debit > 0) == (line.Credit > 0))
            throw new DomainException("Each journal line must have either a debit or a credit, not both.");
        if (Money.HasMoreThanTwoDecimals(line.Debit) || Money.HasMoreThanTwoDecimals(line.Credit))
            throw new DomainException("Amounts cannot have more than two decimal places.");
    }
}

public class JournalLine : TenantEntity
{
    public Guid JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public string? Description { get; set; }
}
