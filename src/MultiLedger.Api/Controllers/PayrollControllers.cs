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

    [HttpPost("preview")]
    public async Task<ActionResult<PayrollPreviewDto>> Preview(PayrollPeriodRequest req, CancellationToken ct) => Ok(await payroll.PreviewAsync(req, ct));

    [HttpPost("runs")]
    public async Task<ActionResult<PayrollRunDto>> Create(PayrollPeriodRequest req, CancellationToken ct) => Ok(await payroll.RunAsync(req, ct));

    [HttpGet("hours")]
    public async Task<ActionResult<HoursSummaryDto>> Hours([FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        Ok(await payroll.HoursSummaryAsync(from, to, ct));

    [HttpGet("job-costs")]
    public async Task<ActionResult<IReadOnlyList<JobCostDto>>> JobCosts([FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        Ok(await payroll.JobCostsAsync(from, to, ct));
}
