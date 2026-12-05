using MediatR;
using Microsoft.EntityFrameworkCore;
using OAS.API.Accounting.Controllers;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Sales.Entities;
using OAS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using OAS.Application.Sales.Prescriptions.Commands;
using OAS.Application.Sales.Prescriptions.Queries;
using OAS.Contracts.Common.Pagination;
using OAS.Contracts.Sales.Common;
using OAS.Contracts.Sales.Prescriptions;

namespace OAS.API.Sales.Controllers;

[ApiController]
[Authorize]
[EnableRateLimiting("api")]
[Route("api/sales/prescriptions")]
public sealed class PrescriptionsController(ISender sender, OasDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PagedResult<PrescriptionDto>>> Get(
        [FromQuery] PageRequest request,
        CancellationToken cancellationToken)
        => Ok(await sender.Send(new GetPrescriptionsQuery(request), cancellationToken));

    [HttpGet("summary")]
    public async Task<ActionResult<PrescriptionDashboardSummaryDto>> GetSummary(CancellationToken cancellationToken)
        => Ok(await sender.Send(new GetPrescriptionDashboardSummaryQuery(), cancellationToken));

    [HttpGet("{id:guid}/documents")]
    public async Task<ActionResult<IReadOnlyList<PrescriptionRelatedDocumentDto>>> GetRelatedDocuments(Guid id, CancellationToken cancellationToken)
        => Ok(await sender.Send(new GetPrescriptionRelatedDocumentsQuery(id), cancellationToken));

    [HttpGet("by-customer/{customerId:guid}")]
    public async Task<ActionResult<PrescriptionDto>> GetByCustomer(Guid customerId, CancellationToken ct)
    {
        var dto = await sender.Send(new GetPrescriptionByCustomerQuery(customerId), ct);
        if (dto is null) return NoContent();
        return Ok(dto);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<PrescriptionDto>> GetById(
        Guid id,
        CancellationToken cancellationToken)
        => Ok(await sender.Send(new GetPrescriptionByIdQuery(id), cancellationToken));

    [HttpPost("code/reserve")]
    public async Task<ActionResult<SalesCodeReservationDto>> ReserveCode(
        CancellationToken cancellationToken)
        => Ok(await sender.Send(new ReservePrescriptionCodeCommand(), cancellationToken));

    [HttpPost]
    public async Task<ActionResult<PrescriptionDto>> Create(
        [FromBody] CreatePrescriptionRequest request,
        CancellationToken cancellationToken)
    {
        await EnsureNamedCustomerAsync(request.CustomerId, cancellationToken);
        var entity = await sender.Send(new CreatePrescriptionCommand(request), cancellationToken);
        var dto = await sender.Send(new GetPrescriptionByIdQuery(entity.Id), cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = entity.Id }, dto);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<PrescriptionDto>> Update(
        Guid id,
        [FromBody] UpdatePrescriptionRequest request,
        CancellationToken cancellationToken)
    {
        await sender.Send(new UpdatePrescriptionCommand(id, request), cancellationToken);
        return Ok(await sender.Send(new GetPrescriptionByIdQuery(id), cancellationToken));
    }

    [HttpPost("{id:guid}/revisions")]
    public async Task<ActionResult<PrescriptionDto>> CreateRevision(
        Guid id,
        [FromBody] CreatePrescriptionRevisionRequest request,
        CancellationToken cancellationToken)
    {
        var customerId = await db.Set<Prescription>().Where(x => x.Id == id).Select(x => (Guid?)x.CustomerId).SingleOrDefaultAsync(cancellationToken);
        if (customerId.HasValue) await EnsureNamedCustomerAsync(customerId.Value, cancellationToken);
        return Ok(await sender.Send(new CreatePrescriptionRevisionCommand(id, request), cancellationToken));
    }

    private async Task EnsureNamedCustomerAsync(Guid customerId, CancellationToken ct)
    {
        if (await WalkInCashSaleSettingsStore.GetCustomerIdAsync(db, ct) == customerId)
            throw new ConflictException("sales_named_customer_required", "لا يمكن تسجيل وصفة للعميل العام. اختر العميل الفعلي.");
    }

    [HttpPost("{id:guid}/status")]
    public async Task<ActionResult<PrescriptionDto>> SetStatus(
        Guid id,
        [FromBody] SetPrescriptionStatusRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Status == OAS.Contracts.Sales.Enums.PrescriptionStatus.Active)
        {
            var customerId = await db.Set<Prescription>().Where(x => x.Id == id).Select(x => (Guid?)x.CustomerId).SingleOrDefaultAsync(cancellationToken);
            if (customerId.HasValue) await EnsureNamedCustomerAsync(customerId.Value, cancellationToken);
        }
        return Ok(await sender.Send(new SetPrescriptionStatusCommand(id, request), cancellationToken));
    }
}
