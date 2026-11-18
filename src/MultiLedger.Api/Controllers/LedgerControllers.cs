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
[Route("api/exports")]
[Authorize(Policy = Policies.CanWrite)]
public sealed class ExportsController(ExportService exports, BalanceSheetService balanceSheets) : ControllerBase
{
    [HttpGet]
    public ActionResult<IReadOnlyList<string>> Datasets() => Ok(ExportService.Datasets);

    /// <summary>Year-end balance sheets for fromYear..toYear as an Excel workbook, with major problems highlighted.</summary>
    [HttpGet("balance-sheet")]
    public async Task<IActionResult> BalanceSheet([FromQuery] int? fromYear, [FromQuery] int? toYear, CancellationToken ct)
    {
        var file = await balanceSheets.ExportXlsxAsync(fromYear, toYear, ct);
        Response.Headers.CacheControl = "no-store";
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpGet("{dataset}")]
    public async Task<IActionResult> Export(string dataset, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
    {
        var file = await exports.ExportAsync(dataset, from, to, ct);
        Response.Headers.CacheControl = "no-store";
        return File(file.Content, file.ContentType, file.FileName);
    }
}
