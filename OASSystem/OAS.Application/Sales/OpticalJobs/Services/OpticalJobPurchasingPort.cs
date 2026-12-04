using OAS.Application.Abstractions.Persistence;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Entities.Inventory;
using OAS.Application.Abstractions.Security;
using OAS.Application.Purchasing.Abstractions;
using OAS.Application.Purchasing.Common;
using OAS.Application.Sales.Abstractions;
using OAS.Domain.Purchasing.Entities;
using OAS.Domain.Purchasing.Enums;
using OAS.Domain.Sales.Entities;

namespace OAS.Application.Sales.OpticalJobs.Services;

public sealed class OpticalJobPurchasingPort(IPurchaseRequestRepository requests, IPurchasingReferenceDataPort references,
    IPurchasingCodeService codes, ICurrentUser currentUser, IReadRepository<Warehouse, Guid> warehouses) : IOpticalJobPurchasingPort
{
    public async Task<bool> IsReplacementDemandValidAsync(Guid purchaseRequestLineId, CancellationToken ct = default)
    {
        var request = await requests.GetByLineIdAsync(purchaseRequestLineId, ct);
        return request is not null && request.Status is not (PurchaseRequestStatus.Cancelled or PurchaseRequestStatus.Rejected);
    }

    public async Task<string> ReleaseReplacementDemandAsync(OpticalJob job, Guid purchaseRequestLineId, bool allowCancellation, DateTimeOffset atUtc, CancellationToken cancellationToken = default)
    {
        var snapshot = await requests.GetByLineIdAsync(purchaseRequestLineId, cancellationToken);
        if (snapshot is null) return "تم فصل مرجع طلب التوريد السابق غير الموجود.";
        var request = await requests.GetForUpdateAsync(snapshot.Id, cancellationToken);
        if (request is null) return "تم فصل مرجع طلب التوريد السابق غير الموجود.";
        // Only an exclusive, unallocated lab draft can be cancelled automatically.
        // Existing approvals or purchasing commitments belong to purchasing, not the lab.
        if (allowCancellation && request.Status == PurchaseRequestStatus.Draft && request.RequestType == PurchaseRequestType.Manual &&
            request.CustomerOrderId == job.CustomerOrderId && request.Reason == "بديل معمل" &&
            request.Lines.Count == 1 && request.Lines.Single().Id == purchaseRequestLineId)
        {
            var allocated = await requests.GetAllocatedQuantitiesAsync([purchaseRequestLineId], cancellationToken);
            if (!allocated.TryGetValue(purchaseRequestLineId, out var quantity) || quantity == 0m)
            {
                request.Cancel(atUtc, currentUser.UserId, "لم يعد طلب البديل مطلوبًا للمعالجة.");
                requests.Update(request);
                return $"تم إلغاء طلب التوريد المسودة {request.RequestCode}.";
            }
        }
        return $"تم فصل طلب التوريد {request.RequestCode} عن المعالجة؛ راجع الطلب في المشتريات دون إلغاء التزاماته تلقائيًا.";
    }

    public async Task<Guid?> CreateReplacementDemandAsync(OpticalJob job, OpticalJobLine line, Guid warehouseId,
        Guid productVariantId, decimal quantity, DateOnly requestDate, string reason, CancellationToken cancellationToken = default)
    {
        PurchasingApplicationGuard.Warehouse(await references.GetWarehouseAsync(warehouseId, cancellationToken));
        var warehouse = await warehouses.GetByIdAsync(warehouseId, cancellationToken);
        if (warehouse is null || !warehouse.IsActive || !warehouse.AllowsSalesAllocation)
            throw new ConflictException("optical_job_warehouse_invalid", "اختر مخزنًا فعالًا ومخصصًا للبيع لصرف البديل.");
        PurchasingApplicationGuard.Product(await references.GetProductVariantAsync(productVariantId, cancellationToken));
        // A replacement is a new production expense, not the original customer's shortage.
        // Its own request line is returned directly, including before SaveChanges.
        var requestId = Guid.NewGuid();
        var due = job.RequiredDate is { } required && required >= requestDate ? required : requestDate;
        var notes = $"بديل معمل {job.JobCode}: {reason}";
        var request = PurchaseRequest.Create(requestId, await codes.NextPurchaseRequestCodeAsync(requestDate, cancellationToken),
            PurchaseRequestType.Manual, warehouseId, job.CustomerOrderId, requestDate, due,
            "بديل معمل", notes[..Math.Min(notes.Length, 1000)], currentUser.UserId);
        var replacement = PurchaseRequestLine.Create(Guid.NewGuid(), requestId, 1, productVariantId, quantity, due,
            line.CustomerOrderLineId, notes: notes[..Math.Min(notes.Length, 500)]);
        request.AddLine(replacement);
        await requests.AddAsync(request, cancellationToken);
        return replacement.Id;
    }
}
