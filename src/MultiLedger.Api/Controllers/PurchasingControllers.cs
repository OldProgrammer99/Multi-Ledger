using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MultiLedger.Api.Infrastructure;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Services;

namespace MultiLedger.Api.Controllers;

[ApiController]
[Route("api/vendors")]
public sealed class VendorsController(VendorService vendors) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<VendorDto>>> List([FromQuery] string? search, [FromQuery] bool includeInactive = false, CancellationToken ct = default) =>
        Ok(await vendors.ListAsync(search, includeInactive, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<VendorDto>> Get(Guid id, CancellationToken ct) => Ok(await vendors.GetAsync(id, ct));

    [HttpPost, Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<VendorDto>> Create(UpsertVendorRequest req, CancellationToken ct) => Ok(await vendors.CreateAsync(req, ct));

    [HttpPut("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<VendorDto>> Update(Guid id, UpsertVendorRequest req, CancellationToken ct) => Ok(await vendors.UpdateAsync(id, req, ct));

    [HttpDelete("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await vendors.DeleteAsync(id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/purchase-orders")]
public sealed class PurchaseOrdersController(PurchaseOrderService orders) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PurchaseOrderDto>>> List(
        [FromQuery] PurchaseOrderStatus? status, [FromQuery] Guid? vendorId, [FromQuery] Guid? estimateId, CancellationToken ct) =>
        Ok(await orders.ListAsync(status, vendorId, estimateId, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<PurchaseOrderDto>> Get(Guid id, CancellationToken ct) => Ok(await orders.GetAsync(id, ct));

    [HttpPost, Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<PurchaseOrderDto>> Create(UpsertPurchaseOrderRequest req, CancellationToken ct) => Ok(await orders.CreateAsync(req, ct));

    [HttpPut("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<PurchaseOrderDto>> Update(Guid id, UpsertPurchaseOrderRequest req, CancellationToken ct) => Ok(await orders.UpdateAsync(id, req, ct));

    [HttpDelete("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await orders.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/issue"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<PurchaseOrderDto>> Issue(Guid id, CancellationToken ct) => Ok(await orders.IssueAsync(id, ct));

    [HttpPost("{id:guid}/cancel"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<PurchaseOrderDto>> Cancel(Guid id, CancellationToken ct) => Ok(await orders.CancelAsync(id, ct));
}
