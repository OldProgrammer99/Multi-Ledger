using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MultiLedger.Api.Infrastructure;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Services;

namespace MultiLedger.Api.Controllers;

// Pay rates and wages are sensitive: all payroll endpoints are limited to administrators and accountants.

[ApiController]
[Route("api/employees")]
[Authorize(Policy = Policies.CanWrite)]
public sealed class EmployeesController(EmployeeService employees) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<EmployeeDto>>> List([FromQuery] bool includeInactive = true, CancellationToken ct = default) =>
        Ok(await employees.ListAsync(includeInactive, ct));

    [HttpPost]
    public async Task<ActionResult<EmployeeDto>> Create(UpsertEmployeeRequest req, CancellationToken ct) => Ok(await employees.CreateAsync(req, ct));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<EmployeeDto>> Update(Guid id, UpsertEmployeeRequest req, CancellationToken ct) => Ok(await employees.UpdateAsync(id, req, ct));
}

[ApiController]
[Route("api/timecards")]
[Authorize(Policy = Policies.CanWrite)]
public sealed class TimecardsController(TimecardService timecards, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TimecardDto>>> List(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? employeeId, [FromQuery] Guid? estimateId, CancellationToken ct) =>
        Ok(await timecards.ListAsync(from, to, employeeId, estimateId, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), ct));

    [HttpPost]
    public async Task<ActionResult<TimecardDto>> Create(UpsertTimecardRequest req, CancellationToken ct) => Ok(await timecards.CreateAsync(req, ct));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<TimecardDto>> Update(Guid id, UpsertTimecardRequest req, CancellationToken ct) => Ok(await timecards.UpdateAsync(id, req, ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await timecards.DeleteAsync(id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/payroll")]
[Authorize(Policy = Policies.CanWrite)]
public sealed class PayrollController(PayrollService payroll) : ControllerBase
{
    [HttpGet("runs")]
    public async Task<ActionResult<IReadOnlyList<PayrollRunDto>>> Runs(CancellationToken ct) => Ok(await payroll.ListRunsAsync(ct));

    [HttpGet("runs/{id:guid}")]
    public async Task<ActionResult<PayrollRunDto>> Run(Guid id, CancellationToken ct) => Ok(await payroll.GetRunAsync(id, ct));

    /// <summary>Pay stubs for a run: every employee, or one with ?employeeId=.</summary>
    [HttpGet("runs/{id:guid}/stubs")]
    public async Task<ActionResult<IReadOnlyList<PayStubDto>>> Stubs(Guid id, [FromQuery] Guid? employeeId, [FromServices] PayStubService stubs, CancellationToken ct) =>
        Ok(await stubs.ListAsync(id, employeeId, ct));

    /// <summary>Pay stubs as a PDF, one employee per page, or one employee's with ?employeeId=.</summary>
    [HttpGet("runs/{id:guid}/stubs/pdf")]
    public async Task<IActionResult> StubsPdf(Guid id, [FromQuery] Guid? employeeId, [FromServices] PayStubService stubs, CancellationToken ct)
    {
        var file = await stubs.PdfAsync(id, employeeId, ct);
        Response.Headers.CacheControl = "no-store";
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpPost("preview")]
    public async Task<ActionResult<PayrollPreviewDto>> Preview(PayrollPeriodRequest req, CancellationToken ct) => Ok(await payroll.PreviewAsync(req, ct));

    [HttpPost("runs")]
    public async Task<ActionResult<PayrollRunDto>> Create(PayrollPeriodRequest req, CancellationToken ct) => Ok(await payroll.RunAsync(req, ct));

    [HttpGet("hours")]
    public async Task<ActionResult<HoursSummaryDto>> Hours([FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        Ok(await payroll.HoursSummaryAsync(from, to, ct));

    [HttpGet("settings")]
    public async Task<ActionResult<PayrollSettingsDto>> Settings([FromServices] PayrollSettingsService settings, CancellationToken ct) => Ok(await settings.GetAsync(ct));

    [HttpPut("settings"), Authorize(Policy = Policies.Admin)]
    public async Task<ActionResult<PayrollSettingsDto>> UpdateSettings(UpdatePayrollSettingsRequest req, [FromServices] PayrollSettingsService settings, CancellationToken ct) =>
        Ok(await settings.UpdateAsync(req, ct));

    [HttpPost("other-taxes"), Authorize(Policy = Policies.Admin)]
    public async Task<ActionResult<OtherTaxDto>> CreateTax(UpsertOtherTaxRequest req, [FromServices] PayrollSettingsService settings, CancellationToken ct) =>
        Ok(await settings.CreateTaxAsync(req, ct));

    [HttpPut("other-taxes/{id:guid}"), Authorize(Policy = Policies.Admin)]
    public async Task<ActionResult<OtherTaxDto>> UpdateTax(Guid id, UpsertOtherTaxRequest req, [FromServices] PayrollSettingsService settings, CancellationToken ct) =>
        Ok(await settings.UpdateTaxAsync(id, req, ct));

    [HttpPost("other-taxes/oregon"), Authorize(Policy = Policies.Admin)]
    public async Task<ActionResult<IReadOnlyList<OtherTaxDto>>> AddOregonTaxes([FromServices] PayrollSettingsService settings, CancellationToken ct) =>
        Ok(await settings.AddOregonTaxesAsync(ct));

    [HttpGet("w2")]
    public async Task<ActionResult<IReadOnlyList<int>>> W2Years([FromServices] W2Service w2, CancellationToken ct) => Ok(await w2.YearsAsync(ct));

    [HttpGet("w2/{year:int}")]
    public async Task<ActionResult<W2BatchDto>> W2s(int year, [FromServices] W2Service w2, CancellationToken ct) => Ok(await w2.ListAsync(year, ct));

    [HttpPost("w2/{year:int}"), Authorize(Policy = Policies.Admin)]
    public async Task<ActionResult<W2BatchDto>> GenerateW2s(int year, [FromServices] W2Service w2, CancellationToken ct) => Ok(await w2.GenerateAsync(year, ct));

    /// <summary>All W-2s for the year in one PDF, or one employee's with ?id=.</summary>
    [HttpGet("w2/{year:int}/pdf")]
    public async Task<IActionResult> W2Pdf(int year, [FromQuery] Guid? id, [FromServices] W2Service w2, CancellationToken ct)
    {
        var file = await w2.PdfAsync(year, id, ct);
        Response.Headers.CacheControl = "no-store";
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpGet("job-costs")]
    public async Task<ActionResult<IReadOnlyList<JobCostDto>>> JobCosts([FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        Ok(await payroll.JobCostsAsync(from, to, ct));
}
