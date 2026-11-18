using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Services;

/// <summary>
/// CSV / ZIP data exports. Every query goes through the tenant-filtered DbContext, so an export
/// can only ever contain the requesting tenant's own data.
/// </summary>
public sealed class ExportService(AppDbContext db, LedgerService ledger, TenantContext tenantContext, TimeProvider clock)
{
    public static readonly IReadOnlyList<string> Datasets =
        ["clients", "vendors", "accounts", "estimates", "invoices", "purchase-orders", "payments", "journal", "trial-balance", "all"];

    public async Task<ExportFile> ExportAsync(string dataset, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        tenantContext.RequireTenantId();
        var key = (dataset ?? "").Trim().ToLowerInvariant();
        if (key == "all") return await ExportAllAsync(from, to, ct);
        if (!Datasets.Contains(key)) throw new DomainException($"Unknown export '{dataset}'. Valid values: {string.Join(", ", Datasets)}.");
        var csv = await BuildCsvAsync(key, from, to, ct);
        return new ExportFile($"{key}-{Stamp()}.csv", "text/csv", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray());
    }

    private async Task<ExportFile> ExportAllAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var tenantId = tenantContext.RequireTenantId();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var key in Datasets.Where(d => d != "all"))
            {
                var entry = zip.CreateEntry($"{key}.csv", CompressionLevel.Optimal);
                await using var s = entry.Open();
                await using var w = new StreamWriter(s, new UTF8Encoding(true));
                await w.WriteAsync(await BuildCsvAsync(key, from, to, ct));
            }
            var manifest = zip.CreateEntry("manifest.json");
            await using (var s = manifest.Open())
            {
                await JsonSerializer.SerializeAsync(s, new
                {
                    organization = tenant.Name,
                    organizationId = tenant.Slug,
                    exportedUtc = clock.GetUtcNow().UtcDateTime,
                    from, to,
                    files = Datasets.Where(d => d != "all").Select(d => $"{d}.csv")
                }, new JsonSerializerOptions { WriteIndented = true }, ct);
            }
        }
        return new ExportFile($"{tenant.Slug}-export-{Stamp()}.zip", "application/zip", ms.ToArray());
    }

    private async Task<string> BuildCsvAsync(string key, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        switch (key)
        {
            case "clients":
            {
                var rows = await db.Clients.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
                return Csv.Build(["Id", "Name", "Email", "Phone", "BillingAddress", "IsActive"],
                    rows.Select(c => new object?[] { c.Id, c.Name, c.Email, c.Phone, c.BillingAddress, c.IsActive }));
            }
            case "accounts":
            {
                var rows = await db.Accounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct);
                return Csv.Build(["Id", "Code", "Name", "Type", "SystemTag", "IsActive"],
                    rows.Select(a => new object?[] { a.Id, a.Code, a.Name, a.Type, a.SystemTag, a.IsActive }));
            }
            case "estimates":
            {
                var q = db.Estimates.AsNoTracking().Include(e => e.Client).AsQueryable();
                if (from.HasValue) q = q.Where(e => e.IssueDate >= from.Value);
                if (to.HasValue) q = q.Where(e => e.IssueDate <= to.Value);
                var rows = await q.OrderBy(e => e.Number).ToListAsync(ct);
                return Csv.Build(["Number", "Client", "IssueDate", "ExpiryDate", "Status", "Subtotal", "TaxRate", "TaxAmount", "Total"],
                    rows.Select(e => new object?[] { e.Number, e.Client?.Name, e.IssueDate, e.ExpiryDate, e.Status, e.Subtotal, e.TaxRate, e.TaxAmount, e.Total }));
            }
            case "invoices":
            {
                var q = db.Invoices.AsNoTracking().Include(i => i.Client).AsQueryable();
                if (from.HasValue) q = q.Where(i => i.IssueDate >= from.Value);
                if (to.HasValue) q = q.Where(i => i.IssueDate <= to.Value);
                var rows = await q.Include(i => i.Estimate).OrderBy(i => i.Number).ToListAsync(ct);
                return Csv.Build(["Number", "Client", "EstimateNumber", "IssueDate", "DueDate", "Status", "Subtotal", "TaxRate", "TaxAmount", "Total", "AmountPaid", "BalanceDue"],
                    rows.Select(i => new object?[] { i.Number, i.Client?.Name, i.Estimate?.Number, i.IssueDate, i.DueDate, i.Status, i.Subtotal, i.TaxRate, i.TaxAmount, i.Total, i.AmountPaid, i.BalanceDue }));
            }
            case "vendors":
            {
                var rows = await db.Vendors.AsNoTracking().OrderBy(v => v.Name).ToListAsync(ct);
                return Csv.Build(["Id", "Name", "Email", "Phone", "Address", "IsActive"],
                    rows.Select(v => new object?[] { v.Id, v.Name, v.Email, v.Phone, v.Address, v.IsActive }));
            }
            case "purchase-orders":
            {
                var q = db.PurchaseOrders.AsNoTracking().Include(p => p.Vendor).Include(p => p.Estimate).Include(p => p.ExpenseAccount).AsQueryable();
                if (from.HasValue) q = q.Where(p => p.OrderDate >= from.Value);
                if (to.HasValue) q = q.Where(p => p.OrderDate <= to.Value);
                var rows = await q.OrderBy(p => p.Number).ToListAsync(ct);
                return Csv.Build(["Number", "Vendor", "EstimateNumber", "Account", "OrderDate", "ExpectedDate", "Status", "Subtotal", "TaxRate", "TaxAmount", "Total", "AmountPaid", "BalanceDue"],
                    rows.Select(p => new object?[] { p.Number, p.Vendor?.Name, p.Estimate?.Number, p.ExpenseAccount?.Code, p.OrderDate, p.ExpectedDate, p.Status, p.Subtotal, p.TaxRate, p.TaxAmount, p.Total, p.AmountPaid, p.BalanceDue }));
            }
            case "payments":
            {
                var q = db.Payments.AsNoTracking()
                    .Include(p => p.Invoice).Include(p => p.PurchaseOrder).Include(p => p.Client).Include(p => p.Vendor).Include(p => p.OffsetAccount)
                    .AsQueryable();
                if (from.HasValue) q = q.Where(p => p.Date >= from.Value);
                if (to.HasValue) q = q.Where(p => p.Date <= to.Value);
                var rows = await q.OrderBy(p => p.Number).ToListAsync(ct);
                return Csv.Build(["Number", "Direction", "Date", "Party", "InvoiceNumber", "PurchaseOrderNumber", "Account", "Amount", "Method", "Status", "Reference", "Memo", "GatewayTransactionId", "FailureReason"],
                    rows.Select(p => new object?[] { p.Number, p.Direction, p.Date, p.Client?.Name ?? p.Vendor?.Name, p.Invoice?.Number, p.PurchaseOrder?.Number,
                        p.OffsetAccount?.Code, p.Amount, p.Method, p.Status, p.Reference, p.Memo, p.GatewayTransactionId, p.FailureReason }));
            }
            case "journal":
            {
                var q = db.JournalEntries.AsNoTracking().Include(j => j.Lines).ThenInclude(l => l.Account).AsQueryable();
                if (from.HasValue) q = q.Where(j => j.Date >= from.Value);
                if (to.HasValue) q = q.Where(j => j.Date <= to.Value);
                var entries = await q.OrderBy(j => j.Number).AsSplitQuery().ToListAsync(ct);
                return Csv.Build(["EntryNumber", "Date", "Status", "Source", "Memo", "AccountCode", "AccountName", "Debit", "Credit", "LineDescription"],
                    entries.SelectMany(j => j.Lines.Select(l => new object?[]
                        { j.Number, j.Date, j.Status, j.Source, j.Memo, l.Account?.Code, l.Account?.Name, l.Debit, l.Credit, l.Description })));
            }
            case "trial-balance":
            {
                var tb = await ledger.GetTrialBalanceAsync(to, ct);
                var rows = tb.Rows.Select(r => new object?[] { r.Code, r.Name, r.Type, r.Debit, r.Credit }).ToList();
                rows.Add(["", "TOTAL", "", tb.TotalDebit, tb.TotalCredit]);
                return Csv.Build(["AccountCode", "AccountName", "Type", "Debit", "Credit"], rows);
            }
            default:
                throw new DomainException($"Unknown export '{key}'.");
        }
    }

    private string Stamp() => clock.GetUtcNow().UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
}

/// <summary>RFC 4180 CSV builder with spreadsheet formula-injection protection.</summary>
public static class Csv
{
    public static string Build(IReadOnlyList<string> headers, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", headers.Select(h => Escape(h))));
        foreach (var row in rows) sb.AppendLine(string.Join(",", row.Select(Format)));
        return sb.ToString();
    }

    public static string Format(object? value) => value switch
    {
        null => "",
        decimal d => d.ToString("0.00##", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime d => d.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        int or long => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        IFormattable f => Escape(f.ToString(null, CultureInfo.InvariantCulture)),
        _ => Escape(value.ToString() ?? "")
    };

    public static string Escape(string value)
    {
        // Neutralize values a spreadsheet would execute as a formula (CSV injection).
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
