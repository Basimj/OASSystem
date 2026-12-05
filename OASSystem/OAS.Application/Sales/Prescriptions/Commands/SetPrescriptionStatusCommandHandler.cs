using MediatR;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Abstractions.Security;
using OAS.Application.Common.Exceptions;
using OAS.Application.Sales.Abstractions;
using OAS.Application.Sales.Common;
using OAS.Application.Sales.Services;
using OAS.Contracts.Sales.Prescriptions;
using OAS.Domain.Sales.Entities;
using OAS.Domain.Sales.Enums;

namespace OAS.Application.Sales.Prescriptions.Commands;

public sealed class SetPrescriptionStatusCommandHandler(IPrescriptionAggregateRepository repository, IUnitOfWork unitOfWork, SalesDtoAssembler assembler,
    IReadRepository<CustomerOrder, Guid> orders, IReadRepository<CustomerOrderLine, Guid> orderLines,
    IReadRepository<SalesInvoice, Guid> invoices, IReadRepository<SalesInvoiceLine, Guid> invoiceLines,
    IReadRepository<CustomerOrderLineOpticalSnapshot, Guid> orderSnapshots,
    IReadRepository<SalesInvoiceLinePrescriptionSnapshot, Guid> invoiceSnapshots,
    ICurrentUser user, TimeProvider clock)
    : IRequestHandler<SetPrescriptionStatusCommand, PrescriptionDto>
{
    public async Task<PrescriptionDto> Handle(SetPrescriptionStatusCommand request, CancellationToken ct)
    {
        if (request.Request.Status != OAS.Contracts.Sales.Enums.PrescriptionStatus.Cancelled)
            throw new ConflictException("sales_revision_status", "لا يمكن اعتماد إصدار سابق؛ يصبح الإصدار الجديد نشطًا عند حفظه فقط.");
        var entity = await repository.GetAggregateAsync(request.PrescriptionId, true, ct)
            ?? throw new NotFoundException(nameof(Prescription), request.PrescriptionId);
        SalesConcurrency.Ensure(request.Request.RowVersion, entity.RowVersion, "الوصفة");
        var id = request.Request.RevisionId ?? throw new ConflictException("sales_revision_required", "حدد الإصدار؛ لا يمكن إلغاء سجل الوصفة بالكامل.");
        var revision = entity.Revisions.SingleOrDefault(x => x.Id == id)
            ?? throw new NotFoundException(nameof(PrescriptionRevision), id);
        SalesConcurrency.Ensure(request.Request.RevisionRowVersion ?? string.Empty, revision.RowVersion, "الإصدار");
        var reason = request.Request.CancellationReason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw new ConflictException("sales_revision_cancel_reason", "حدد سبب الإلغاء (حتى 500 حرف).");
        if (!revision.IsActive) throw new ConflictException("sales_revision_cancelled", "الإصدار ملغى بالفعل.");
        if (!revision.IsCurrent) throw new ConflictException("sales_revision_not_current", "يمكن إلغاء الإصدار النشط الحالي فقط.");
        var orderSnapshotLines = (await orderSnapshots.ListAsync(new Specification<CustomerOrderLineOpticalSnapshot>().Where(x => x.PrescriptionRevisionId == id && x.IsActive), ct)).Select(x => x.CustomerOrderLineId).ToArray();
        var invoiceSnapshotLines = (await invoiceSnapshots.ListAsync(new Specification<SalesInvoiceLinePrescriptionSnapshot>().Where(x => x.PrescriptionRevisionId == id && x.IsActive), ct)).Select(x => x.SalesInvoiceLineId).ToArray();
        var orderIds = (await orderLines.ListAsync(new Specification<CustomerOrderLine>().Where(x => (x.PrescriptionRevisionId == id || orderSnapshotLines.Contains(x.Id)) && x.IsActive), ct)).Select(x => x.CustomerOrderId).Distinct().ToArray();
        var invoiceIds = (await invoiceLines.ListAsync(new Specification<SalesInvoiceLine>().Where(x => (x.PrescriptionRevisionId == id || invoiceSnapshotLines.Contains(x.Id)) && x.IsActive), ct)).Select(x => x.SalesInvoiceId).Distinct().ToArray();
        if (await orders.CountAsync(new Specification<CustomerOrder>().Where(x => (x.PrescriptionRevisionId == id || orderIds.Contains(x.Id)) && x.Status != CustomerOrderStatus.Completed && x.Status != CustomerOrderStatus.Cancelled), ct) > 0 ||
            await invoices.CountAsync(new Specification<SalesInvoice>().Where(x => (x.PrescriptionRevisionId == id || invoiceIds.Contains(x.Id)) && x.Status != SalesInvoiceStatus.Posted && x.Status != SalesInvoiceStatus.Cancelled), ct) > 0)
            throw new ConflictException("sales_revision_in_use", "الإصدار مرتبط بطلب أو فاتورة قيد التنفيذ. عالج المستند أولًا.");
        entity.CancelRevision(id, reason, clock.GetUtcNow(), user.UserId);
        repository.Update(entity);
        await unitOfWork.SaveChangesAsync(ct);
        return await assembler.PrescriptionAsync(entity, ct);
    }
}
