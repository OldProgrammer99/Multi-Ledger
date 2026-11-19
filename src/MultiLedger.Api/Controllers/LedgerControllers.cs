using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MultiLedger.Api.Infrastructure;
using MultiLedger.Domain.Ledger;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Reports;
using MultiLedger.Infrastructure.Services;

namespace MultiLedger.Api.Controllers;

[ApiController]
[Route("api/accounts")]
public sealed class AccountsController(AccountService accounts) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<AccountDto>>> List([FromQuery] bool includeInactive = true, CancellationToken ct = default) =>
        Ok(await accounts.ListAsync(includeInactive, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<AccountDto>> Get(Guid id, CancellationToken ct) => Ok(await accounts.GetAsync(id, ct));

    [HttpPost, Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<AccountDto>> Create(UpsertAccountRequest req, CancellationToken ct) => Ok(await accounts.CreateAsync(req, ct));

    [HttpPut("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<AccountDto>> Update(Guid id, UpsertAccountRequest req, CancellationToken ct) => Ok(await accounts.UpdateAsync(id, req, ct));
}

[ApiController]
[Route("api/journal")]
public sealed class JournalController(JournalService journal) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<JournalEntryDto>>> List(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] JournalStatus? status, CancellationToken ct) =>
        Ok(await journal.ListAsync(from, to, status, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<JournalEntryDto>> Get(Guid id, CancellationToken ct) => Ok(await journal.GetAsync(id, ct));

    [HttpPost, Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<JournalEntryDto>> Create(UpsertJournalEntryRequest req, CancellationToken ct) =>
        Ok(await journal.CreateDraftAsync(req, ct));

    [HttpPut("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<JournalEntryDto>> Update(Guid id, UpsertJournalEntryRequest req, CancellationToken ct) =>
        Ok(await journal.UpdateDraftAsync(id, req, ct));

    [HttpDelete("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await journal.DeleteDraftAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/post"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<JournalEntryDto>> Post(Guid id, CancellationToken ct) => Ok(await journal.PostAsync(id, ct));

    [HttpPost("{id:guid}/reverse"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<JournalEntryDto>> Reverse(Guid id, ReverseJournalEntryRequest? req, CancellationToken ct) =>
        Ok(await journal.ReverseAsync(id, req ?? new ReverseJournalEntryRequest(null, null), ct));
}

[ApiController]
[Route("api/ledger")]
public sealed class LedgerController(LedgerService ledger) : ControllerBase
{
    [HttpGet("accounts/{accountId:guid}")]
    public async Task<ActionResult<AccountLedgerDto>> AccountLedger(Guid accountId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        Ok(await ledger.GetAccountLedgerAsync(accountId, from, to, ct));

    [HttpGet("trial-balance")]
    public async Task<ActionResult<TrialBalanceDto>> TrialBalance([FromQuery] DateOnly? asOf, CancellationToken ct) =>
        Ok(await ledger.GetTrialBalanceAsync(asOf, ct));

    [HttpGet("dashboard")]
    public async Task<ActionResult<DashboardDto>> Dashboard(CancellationToken ct) => Ok(await ledger.GetDashboardAsync(ct));
}

[ApiController]
[Route("api/reports")]
public sealed class ReportsController(FinancialReportService reports, TimeProvider clock) : ControllerBase
{
    private static readonly Dictionary<string, ReportKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["balance-sheet"] = ReportKind.BalanceSheet,
        ["income-statement"] = ReportKind.IncomeStatement,
        ["profit-and-loss"] = ReportKind.ProfitAndLoss,
        ["cash-flow"] = ReportKind.CashFlow,
    };

    /// <summary>
    /// A financial statement for from..to (default: year to date) as pdf, xlsx or csv.
    /// columns: total, month, quarter or year (balance sheet, profit and loss, cash flow).
    /// </summary>
    [HttpGet("{report}")]
    public async Task<IActionResult> Get(string report, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] string? columns, [FromQuery] string format = "pdf", CancellationToken ct = default)
    {
        if (!Kinds.TryGetValue(report, out var kind)) return NotFound();
        if (!Enum.TryParse<ReportFormat>(format, true, out var fmt) || !Enum.IsDefined(fmt))
            return Problem(statusCode: 400, title: "Format must be pdf, xlsx or csv.");
        ReportColumns? split = null;
        if (!string.IsNullOrEmpty(columns))
        {
            if (!Enum.TryParse<ReportColumns>(columns, true, out var c) || !Enum.IsDefined(c))
                return Problem(statusCode: 400, title: "Columns must be total, month, quarter or year.");
            split = c;
        }
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var end = to ?? today;
        var file = await reports.ExportAsync(kind, from ?? new DateOnly(end.Year, 1, 1), end, split, fmt, ct);
        Response.Headers.CacheControl = "no-store";
        return File(file.Content, file.ContentType, file.FileName);
    }
}

[ApiController]
[Route("api/exports")]
[Authorize(Policy = Policies.CanWrite)]
public sealed class ExportsController(ExportService exports) : ControllerBase
{
    [HttpGet]
    public ActionResult<IReadOnlyList<string>> Datasets() => Ok(ExportService.Datasets);

    [HttpGet("{dataset}")]
    public async Task<IActionResult> Export(string dataset, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
    {
        var file = await exports.ExportAsync(dataset, from, to, ct);
        Response.Headers.CacheControl = "no-store";
        return File(file.Content, file.ContentType, file.FileName);
    }
}
