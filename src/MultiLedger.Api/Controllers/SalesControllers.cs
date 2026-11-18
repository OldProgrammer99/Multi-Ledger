using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MultiLedger.Api.Infrastructure;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Services;

namespace MultiLedger.Api.Controllers;

[ApiController]
[Route("api/clients")]
public sealed class ClientsController(ClientService clients) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ClientDto>>> List([FromQuery] string? search, [FromQuery] bool includeInactive = false, CancellationToken ct = default) =>
        Ok(await clients.ListAsync(search, includeInactive, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ClientDto>> Get(Guid id, CancellationToken ct) => Ok(await clients.GetAsync(id, ct));

    [HttpPost, Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<ClientDto>> Create(UpsertClientRequest req, CancellationToken ct) => Ok(await clients.CreateAsync(req, ct));

    [HttpPut("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<ClientDto>> Update(Guid id, UpsertClientRequest req, CancellationToken ct) => Ok(await clients.UpdateAsync(id, req, ct));

    [HttpDelete("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await clients.DeleteAsync(id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/estimates")]
public sealed class EstimatesController(EstimateService estimates) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<EstimateDto>>> List([FromQuery] EstimateStatus? status, [FromQuery] Guid? clientId, CancellationToken ct) =>
        Ok(await estimates.ListAsync(status, clientId, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<EstimateDto>> Get(Guid id, CancellationToken ct) => Ok(await estimates.GetAsync(id, ct));

    [HttpPost, Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<EstimateDto>> Create(UpsertEstimateRequest req, CancellationToken ct) => Ok(await estimates.CreateAsync(req, ct));

    [HttpPut("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<EstimateDto>> Update(Guid id, UpsertEstimateRequest req, CancellationToken ct) => Ok(await estimates.UpdateAsync(id, req, ct));

    [HttpDelete("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await estimates.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/send"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<EstimateDto>> Send(Guid id, CancellationToken ct) => Ok(await estimates.SendAsync(id, ct));

    [HttpPost("{id:guid}/accept"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<EstimateDto>> Accept(Guid id, CancellationToken ct) => Ok(await estimates.AcceptAsync(id, ct));

    [HttpPost("{id:guid}/reject"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<EstimateDto>> Reject(Guid id, CancellationToken ct) => Ok(await estimates.RejectAsync(id, ct));

    [HttpPost("{id:guid}/convert"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<InvoiceDto>> Convert(Guid id, CancellationToken ct) => Ok(await estimates.ConvertToInvoiceAsync(id, ct));
}

[ApiController]
[Route("api/invoices")]
public sealed class InvoicesController(InvoiceService invoices) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<InvoiceDto>>> List(
        [FromQuery] InvoiceStatus? status, [FromQuery] Guid? clientId, [FromQuery] Guid? estimateId, CancellationToken ct) =>
        Ok(await invoices.ListAsync(status, clientId, estimateId, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<InvoiceDto>> Get(Guid id, CancellationToken ct) => Ok(await invoices.GetAsync(id, ct));

    [HttpPost, Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<InvoiceDto>> Create(UpsertInvoiceRequest req, CancellationToken ct) => Ok(await invoices.CreateAsync(req, ct));

    [HttpPut("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<InvoiceDto>> Update(Guid id, UpsertInvoiceRequest req, CancellationToken ct) => Ok(await invoices.UpdateAsync(id, req, ct));

    [HttpDelete("{id:guid}"), Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await invoices.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/issue"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<InvoiceDto>> Issue(Guid id, CancellationToken ct) => Ok(await invoices.IssueAsync(id, ct));

    [HttpPost("{id:guid}/void"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<InvoiceDto>> Void(Guid id, CancellationToken ct) => Ok(await invoices.VoidAsync(id, ct));
}

[ApiController]
[Route("api/payments")]
public sealed class PaymentsController(PaymentService payments) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PaymentDto>>> List(
        [FromQuery] Guid? invoiceId, [FromQuery] PaymentDirection? direction, [FromQuery] Guid? purchaseOrderId, CancellationToken ct) =>
        Ok(await payments.ListAsync(invoiceId, direction, purchaseOrderId, ct));

    /// <summary>Links an unlinked payment to an invoice (incoming) or purchase order (outgoing).</summary>
    [HttpPost("{id:guid}/link"), Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<PaymentDto>> Link(Guid id, LinkPaymentRequest req, CancellationToken ct) =>
        Ok(await payments.LinkAsync(id, req, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<PaymentDto>> Get(Guid id, CancellationToken ct) => Ok(await payments.GetAsync(id, ct));

    /// <summary>Records a payment. A declined card returns 422 with the failed payment record.</summary>
    [HttpPost, Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<PaymentDto>> Record(RecordPaymentRequest req, CancellationToken ct)
    {
        var result = await payments.RecordAsync(req, ct);
        return result.Status == PaymentStatus.Succeeded ? Ok(result) : UnprocessableEntity(result);
    }
}
