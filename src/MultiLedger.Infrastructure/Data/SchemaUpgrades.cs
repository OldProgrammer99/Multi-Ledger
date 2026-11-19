using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace MultiLedger.Infrastructure.Data;

/// <summary>
/// Additive schema changes for databases created by an earlier version. EnsureCreated builds a new
/// database with the full current schema but never alters an existing one, so every table and column
/// added to the model after release is listed here and created at startup if it's missing. Upgrades are
/// idempotent and only ever add things, so existing data is untouched.
/// This is a stopgap: adopt EF Core migrations before making non-additive changes (see README).
/// </summary>
public static partial class SchemaUpgrades
{
    /// <param name="SqliteDefault">SQL literal that fills the column for existing rows; null makes the column nullable.</param>
    /// <param name="SqlServerDefault">SQL Server literal, if different from the SQLite one.</param>
    public sealed record AddColumn(string Table, string Column, string SqliteType, string SqlServerType, string? SqliteDefault, string? SqlServerDefault = null);

    private static AddColumn Int(string table, string column, int value) => new(table, column, "INTEGER", "int", $"{value}", $"{value}");
    private static AddColumn Bool(string table, string column) => new(table, column, "INTEGER", "bit", "0", "0");
    private static AddColumn Money(string table, string column) => new(table, column, "TEXT", "decimal(18,2)", "'0'", "0");
    private static AddColumn Text(string table, string column, int length) => new(table, column, "TEXT", $"nvarchar({length})", null);

    /// <summary>Columns added to existing tables, oldest first.</summary>
    public static readonly IReadOnlyList<AddColumn> Columns =
    [
        new("Tenants", "CheckPaperColor", "INTEGER", "int", "1", "1"), // CheckPaperColor.Blue
        // Payroll withholding and 401(k)
        Int("Tenants", "PayPeriodsPerYear", 26),
        Int("Tenants", "StateTaxMethod", 1), // Oregon
        Money("Tenants", "StateFlatRate"),
        Text("Tenants", "EmployerEin", 20),
        Text("Tenants", "EmployerAddress", 300),
        Text("Tenants", "StateEmployerId", 30),
        Money("Tenants", "RetirementMatchPercent"),
        Int("Tenants", "RetirementMatchGroups", 1),
        new("Tenants", "RetirementMatchCaps", "TEXT", "nvarchar(200)", "'0'", "'0'"),
        new("Employees", "BirthDate", "TEXT", "date", null),
        Text("Employees", "SsnLast4", 4),
        Text("Employees", "Address", 300),
        Int("Employees", "W4Version", 1),
        Int("Employees", "FederalFilingStatus", 1),
        Bool("Employees", "MultipleJobs"),
        Money("Employees", "DependentsCredit"),
        Money("Employees", "OtherIncome"),
        Money("Employees", "Deductions"),
        Money("Employees", "ExtraWithholding"),
        Int("Employees", "FederalAllowances", 0),
        Int("Employees", "StateFilingStatus", 1),
        Int("Employees", "StateAllowances", 0),
        Money("Employees", "ExtraStateWithholding"),
        Int("Employees", "RetirementDeferralType", 0),
        Money("Employees", "RetirementDeferralValue"),
    ];

    /// <summary>
    /// Tables added after release. Their CREATE TABLE and CREATE INDEX statements are taken from the
    /// provider's own script for the current model, so they always match the EF mapping exactly.
    /// </summary>
    public static readonly IReadOnlyList<string> Tables = ["Employees", "PayrollRuns", "Timecards", "OtherPayrollTaxes", "PayrollRunLines", "W2Forms"];

    /// <summary>
    /// Applies any missing upgrades. Returns what was added ("Table" or "Table.Column"). Missing tables are created
    /// first, from the current model, so they already have every column; then columns are added to older tables.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ApplyAsync(AppDbContext db, CancellationToken ct = default)
    {
        var added = new List<string>();
        var missing = new List<string>();
        foreach (var table in Tables)
            if (!await TableExistsAsync(db, table, ct)) missing.Add(table);
        if (missing.Count > 0)
        {
            // The provider's script lists tables in dependency order, followed by their indexes.
            foreach (var statement in CreateStatementsFor(db.Database.GenerateCreateScript(), missing))
                await db.Database.ExecuteSqlRawAsync(statement, ct);
            added.AddRange(missing);
        }

        foreach (var c in Columns)
        {
            if (await ColumnExistsAsync(db, c, ct)) continue;
            // DDL can't take parameters for identifiers; every value here comes from the constant list above.
            var sqlServerDefault = c.SqlServerDefault ?? c.SqliteDefault;
            var ddl = db.Database.IsSqlite()
                ? $"ALTER TABLE \"{c.Table}\" ADD COLUMN \"{c.Column}\" {c.SqliteType}" + (c.SqliteDefault is null ? " NULL" : $" NOT NULL DEFAULT {c.SqliteDefault}")
                : db.Database.IsSqlServer()
                    ? $"ALTER TABLE [{c.Table}] ADD [{c.Column}] {c.SqlServerType}" + (sqlServerDefault is null ? " NULL" : $" NOT NULL CONSTRAINT [DF_{c.Table}_{c.Column}] DEFAULT {sqlServerDefault}")
                    : throw new InvalidOperationException($"No schema upgrade is defined for provider {db.Database.ProviderName}.");
            await db.Database.ExecuteSqlRawAsync(ddl, ct);
            added.Add($"{c.Table}.{c.Column}");
        }
        return added;
    }

    /// <summary>The CREATE TABLE / CREATE INDEX statements in <paramref name="script"/> that belong to <paramref name="tables"/>.</summary>
    internal static IEnumerable<string> CreateStatementsFor(string script, IReadOnlyCollection<string> tables)
    {
        var withoutBatchSeparators = BatchSeparator().Replace(script, ";");
        foreach (var raw in withoutBatchSeparators.Split(';'))
        {
            var statement = raw.Trim();
            if (statement.Length == 0) continue;
            var table = CreateTable().Match(statement) is { Success: true } t ? t.Groups["name"].Value
                : CreateIndex().Match(statement) is { Success: true } i ? i.Groups["name"].Value
                : null;
            if (table is not null && tables.Contains(table)) yield return statement;
        }
    }

    private static async Task<bool> ColumnExistsAsync(AppDbContext db, AddColumn c, CancellationToken ct)
    {
        // Table and column names come from the constant lists above, never from user input.
        var sql = db.Database.IsSqlite()
            ? $"SELECT COUNT(*) AS \"Value\" FROM pragma_table_info('{c.Table}') WHERE name = '{c.Column}'"
            : $"SELECT CASE WHEN COL_LENGTH('{c.Table}', '{c.Column}') IS NULL THEN 0 ELSE 1 END AS [Value]";
        return await db.Database.SqlQueryRaw<int>(sql).SingleAsync(ct) > 0;
    }

    private static async Task<bool> TableExistsAsync(AppDbContext db, string table, CancellationToken ct)
    {
        var sql = db.Database.IsSqlite()
            ? $"SELECT COUNT(*) AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name = '{table}'"
            : $"SELECT CASE WHEN OBJECT_ID(N'{table}', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]";
        return await db.Database.SqlQueryRaw<int>(sql).SingleAsync(ct) > 0;
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex BatchSeparator();

    [GeneratedRegex(@"^CREATE\s+TABLE\s+(?:\[\w+\]\.)?[""\[](?<name>\w+)[""\]]", RegexOptions.IgnoreCase)]
    private static partial Regex CreateTable();

    [GeneratedRegex(@"^CREATE\s+(?:UNIQUE\s+)?(?:NONCLUSTERED\s+|CLUSTERED\s+)?INDEX\s+\S+\s+ON\s+(?:\[\w+\]\.)?[""\[](?<name>\w+)[""\]]", RegexOptions.IgnoreCase)]
    private static partial Regex CreateIndex();
}
