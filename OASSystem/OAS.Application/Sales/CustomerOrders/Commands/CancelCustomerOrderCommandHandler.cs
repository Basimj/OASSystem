using MediatR;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Abstractions.Security;
using OAS.Application.Common.Exceptions;
using OAS.Application.Sales.Abstractions;
using OAS.Application.Sales.Common;
using OAS.Application.Sales.Services;
using OAS.Contracts.Sales.CustomerOrders;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Sales.Entities;
using OAS.Domain.Sales.Enums;
using OAS.Domain.Features.Employees.Entities;

namespace OAS.Application.Sales.CustomerOrders.Commands;

public sealed class CancelCustomerOrderCommandHandler(
    ICustomerOrderAggregateRepository repository,
    IReadRepository<SalesInvoice, Guid> invoices,
    IReadRepository<CustomerAdvance, Guid> advances,
    IRepository<OpticalJob, Guid> opticalJobs,
    IRepository<OpticalJobStatusHistory, Guid> labHistory,
    IReadRepository<OpticalJobRemake, Guid> labRemakes,
    IReadRepository<OpticalJobBreakage, Guid> labBreakages,
    IReadRepository<Employee, Guid> employees,
    ICustomerDemandProcurementPort customerDemand,
    ISalesStockReservationService stock,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IUnitOfWork unitOfWork,
    SalesDtoAssembler assembler) : IRequestHandler<CancelCustomerOrderCommand, CustomerOrderDto>
{
    public async Task<CustomerOrderDto> Handle(CancelCustomerOrderCommand request, CancellationToken ct)
    {
        var order = await repository.GetAggregateAsync(request.OrderId, true, ct)
            ?? throw new NotFoundException(nameof(CustomerOrder), request.OrderId);
        SalesConcurrency.Ensure(request.Request.RowVersion, order.RowVersion, "طلب العميل");

        var linkedInvoices = await invoices.ListAsync(
            new Specification<SalesInvoice>().Where(x =>
                x.CustomerOrderId == order.Id && x.Status != SalesInvoiceStatus.Cancelled),
            ct);
        if (linkedInvoices.Count > 0)
        {
            var hasPosted = linkedInvoices.Any(x => x.Status == SalesInvoiceStatus.Posted);
            throw new ConflictException(
                hasPosted ? "sales_order_cancel_posted_invoice" : "sales_order_cancel_invoice_exists",
                hasPosted
                    ? "لا يمكن إلغاء طلب العميل لأن له فاتورة مرحلة. يجب معالجة الفاتورة ماليًا عبر المرتجع/التصحيح قبل إلغاء الطلب."
                    : "لا يمكن إلغاء طلب العميل قبل إلغاء الفاتورة المرتبطة به.");
        }

        var activeAdvances = await advances.ListAsync(
            new Specification<CustomerAdvance>().Where(x =>
                x.CustomerOrderId == order.Id && x.IsActive),
            ct);
        if (activeAdvances.Count > 0)
            throw new ConflictException(
                "sales_order_cancel_advance_exists",
                "لا يمكن إلغاء طلب العميل لوجود عربون فعال. يجب رد العربون أو تسويته أولًا.");

        var activeJobs = await opticalJobs.ListAsync(
            new Specification<OpticalJob>().Where(x => x.CustomerOrderId == order.Id && x.IsActive).Tracking(), ct);
        foreach (var lab in activeJobs)
        {
            if (lab.StartedAtUtc.HasValue || lab.Status is not (OpticalJobStatus.Approved or OpticalJobStatus.AwaitingMaterials or OpticalJobStatus.MaterialsAvailable) ||
                await labRemakes.CountAsync(new Specification<OpticalJobRemake>().Where(x => x.OpticalJobId == lab.Id), ct) > 0 ||
                await labBreakages.CountAsync(new Specification<OpticalJobBreakage>().Where(x => x.OpticalJobId == lab.Id), ct) > 0)
                throw new ConflictException("sales_order_cancel_optical_job_started", "بدأ تصنيع الطلب أو توجد معالجة مرتبطة به؛ لا يمكن إلغاؤه دون تسوية المواد والعمل المنفذ.");
        }

        // Cancel only shortage requests that have not been committed to a purchase order.
        // The procurement port blocks cancellation if any customer demand is already committed.
        await customerDemand.CancelUncommittedDemandForOrderAsync(
            order.Id,
            "إلغاء طلب العميل",
            ct);

        var now = timeProvider.GetUtcNow();
        await stock.ReleaseOrderReservationsAsync(order.Id, now, ct);
        order.Cancel(now, currentUser.UserId);
        foreach (var lab in activeJobs)
        {
            var from = lab.Status;
            lab.Cancel();
            opticalJobs.Update(lab);
            var technician = lab.AssignedTechnicianId is Guid tech ? await employees.GetByIdAsync(tech, ct) : null;
            var actor = Guid.TryParse(currentUser.UserId, out var id) && id != Guid.Empty ? id : new Guid("00000000-0000-0000-0000-000000000001");
            await labHistory.AddAsync(OpticalJobStatusHistory.Create(Guid.NewGuid(), lab.Id, from, lab.Status,
                "تم إلغاء أمر المعمل من طلب العميل قبل بدء التصنيع.", actor, now, null, lab.AssignedTechnicianId, technician?.DisplayName), ct);
        }
        repository.Update(order);
        await unitOfWork.SaveChangesAsync(ct);
        return await assembler.OrderAsync(order, ct);
    }
}
