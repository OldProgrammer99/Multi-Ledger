using Microsoft.EntityFrameworkCore;

namespace MultiLedger.Infrastructure.Data;

/// <summary>
/// Additive schema changes for databases created by an earlier version. EnsureCreated builds a new
/// database with the full current schema but never alters an existing one, so each column added to
/// the model after release is listed here and added at startup if it's missing. Every upgrade is
/// idempotent and only ever adds a column with a default, so existing data is untouched.
/// This is a stopgap: adopt EF Core migrations before making non-additive changes (see README).
/// </summary>
public static class SchemaUpgrades
{
    /// <param name="Default">SQL literal used to fill the column for existing rows.</param>
    public sealed record AddColumn(string Table, string Column, string SqliteType, string SqlServerType, string Default);

    public static readonly IReadOnlyList<AddColumn> Columns =
    [
        new("Tenants", "CheckPaperColor", "INTEGER", "int", "1"), // CheckPaperColor.Blue
    ];

    /// <summary>Adds any missing columns. Returns the "Table.Column" names that were added.</summary>
    public static async Task<IReadOnlyList<string>> ApplyAsync(AppDbContext db, CancellationToken ct = default)
    {
        var added = new List<string>();
        foreach (var c in Columns)
        {
            if (await ColumnExistsAsync(db, c, ct)) continue;
            // DDL can't take parameters for identifiers; every value here comes from the constant list above.
            var ddl = db.Database.IsSqlite()
                ? $"ALTER TABLE \"{c.Table}\" ADD COLUMN \"{c.Column}\" {c.SqliteType} NOT NULL DEFAULT {c.Default}"
                : db.Database.IsSqlServer()
                    ? $"ALTER TABLE [{c.Table}] ADD [{c.Column}] {c.SqlServerType} NOT NULL CONSTRAINT [DF_{c.Table}_{c.Column}] DEFAULT {c.Default}"
                    : throw new InvalidOperationException($"No schema upgrade is defined for provider {db.Database.ProviderName}.");
            await db.Database.ExecuteSqlRawAsync(ddl, ct);
            added.Add($"{c.Table}.{c.Column}");
        }
        return added;
    }

    private static async Task<bool> ColumnExistsAsync(AppDbContext db, AddColumn c, CancellationToken ct)
    {
        // Table and column names come from the constant list above, never from user input.
        var sql = db.Database.IsSqlite()
            ? $"SELECT COUNT(*) AS \"Value\" FROM pragma_table_info('{c.Table}') WHERE name = '{c.Column}'"
            : $"SELECT CASE WHEN COL_LENGTH('{c.Table}', '{c.Column}') IS NULL THEN 0 ELSE 1 END AS [Value]";
        return await db.Database.SqlQueryRaw<int>(sql).SingleAsync(ct) > 0;
    }
}
