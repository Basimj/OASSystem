using MediatR;
using OAS.Application.Abstractions.Messaging;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Accounting.Abstractions;
using OAS.Application.Inventory.Repositories;
using OAS.Application.Sales.Authorization;
using OAS.Contracts.Sales.OpticalJobs;
using OAS.Domain.Entities.Inventory;
using OAS.Domain.Sales.Entities;
using OAS.Domain.Sales.Enums;

namespace OAS.Application.Sales.OpticalJobs.Queries;

public sealed record GetOpticalBreakagePostingReadinessQuery(Guid JobId, Guid LineId, Guid? WarehouseId, decimal Quantity, bool RequiresReplacement)
    : IQuery<OpticalPostingReadinessDto>, IAuthorizedRequest
{
    public IReadOnlyCollection<string> RequiredPermissions { get; } = [SalesPermissions.OpticalJobs.RecordBreakage];
}

public sealed record GetOpticalRemakePostingReadinessQuery(Guid JobId, Guid RemakeId, Guid? WarehouseId, bool ChangeWarehouseOnly = false)
    : IQuery<OpticalPostingReadinessDto>, IAuthorizedRequest
{
    public IReadOnlyCollection<string> RequiredPermissions { get; } = [SalesPermissions.OpticalJobs.Remake];
}

public sealed class GetOpticalPostingReadinessQueryHandler(
    IReadRepository<OpticalJob, Guid> jobs,
    IReadRepository<OpticalJobLine, Guid> lines,
    IReadRepository<OpticalJobRemake, Guid> remakes,
    IReadRepository<OpticalJobBreakage, Guid> breakages,
    IReadRepository<Warehouse, Guid> warehouses,
    IInventoryBalanceRepository balances,
    IProfileAccountingPostingService posting,
    TimeProvider timeProvider)
    : IRequestHandler<GetOpticalBreakagePostingReadinessQuery, OpticalPostingReadinessDto>,
      IRequestHandler<GetOpticalRemakePostingReadinessQuery, OpticalPostingReadinessDto>
{
    private static OpticalPostingReadinessDto Ready() => new(true);
    private static OpticalPostingReadinessDto Block(string code, string message) => new(false, code, message);

    public async Task<OpticalPostingReadinessDto> Handle(GetOpticalBreakagePostingReadinessQuery request, CancellationToken ct)
    {
        var job = await jobs.GetByIdAsync(request.JobId, ct);
        if (job is null || job.Status != OpticalJobStatus.InProduction)
            return Block("optical_breakage_state_invalid", "سجل المعالجة أثناء التصنيع أو من نتيجة فحص الجودة عند الفشل.");
        var line = await lines.GetByIdAsync(request.LineId, ct);
        if (line is null || line.OpticalJobId != job.Id || line.ProductVariantId is not Guid variantId)
            return Block("optical_breakage_line_mismatch", "سطر أو صنف الكسر لا ينتمي إلى أمر المعمل.");
        if (request.Quantity <= 0m || request.Quantity > line.Quantity)
            return Block("optical_breakage_quantity_invalid", "كمية الكسر غير صالحة.");
        if (!request.RequiresReplacement) return Ready();
        return await CheckIssueAsync(request.WarehouseId, variantId, request.Quantity, ct);
    }

    public async Task<OpticalPostingReadinessDto> Handle(GetOpticalRemakePostingReadinessQuery request, CancellationToken ct)
    {
        var job = await jobs.GetByIdAsync(request.JobId, ct);
        if (job is null || job.Status is not (OpticalJobStatus.InProduction or OpticalJobStatus.AwaitingQC or OpticalJobStatus.QCPassed))
            return Block("optical_remake_job_state", "لا يمكن بدء المعالجة في المرحلة الحالية.");
        var remake = await remakes.GetByIdAsync(request.RemakeId, ct);
        if (remake is null || remake.OpticalJobId != job.Id)
            return Block("optical_remake_job_mismatch", "إعادة التصنيع لا تخص أمر المعمل.");
        if (request.ChangeWarehouseOnly)
        {
            if (remake.Status != OpticalRemakeStatus.AwaitingMaterials || remake.StartedAtUtc.HasValue || remake.IsRework || remake.ProductVariantId is not Guid replacementVariant)
                return Block("optical_remake_warehouse_locked", "تغيير المخزن متاح فقط قبل صرف البديل وللمعالجات المنتظرة للمواد.");
            if (remake.SourceBreakageId is Guid sourceId)
            {
                var source = await breakages.GetByIdAsync(sourceId, ct);
                if (source is null || source.OpticalJobId != job.Id || source.OpticalJobLineId != remake.OpticalJobLineId ||
                    source.ProductVariantId != replacementVariant || source.Quantity != remake.Quantity || !source.RequiresReplacement ||
                    source.InventoryTransactionId.HasValue || source.Status is OpticalBreakageStatus.Closed or OpticalBreakageStatus.Cancelled)
                    return Block("optical_remake_warehouse_locked", "لا يمكن تغيير مخزن معالجة كسر مصروفة أو غير صالحة.");
            }
            if (request.WarehouseId is not Guid target || target == Guid.Empty)
                return Block("optical_remake_warehouse_required", "اختر مخزن البديل.");
            var targetWarehouse = await warehouses.GetByIdAsync(target, ct);
            if (targetWarehouse is null || !targetWarehouse.IsActive || !targetWarehouse.AllowsSalesAllocation)
                return Block("optical_job_warehouse_invalid", "اختر مخزنًا فعالًا ومخصصًا للبيع.");
            var targetBalance = await balances.GetByWarehouseAndVariantAsync(target, replacementVariant, ct);
            return targetBalance is not null && targetBalance.AvailableQuantity >= remake.Quantity
                ? Ready() : Block("optical_remake_materials_unavailable", "الكمية المتاحة في المخزن المختار غير كافية.");
        }
        if (job.Status == OpticalJobStatus.QCPassed && remake.Status is (OpticalRemakeStatus.InProduction or OpticalRemakeStatus.AwaitingQC) ||
            job.Status == OpticalJobStatus.AwaitingQC && remake.Status == OpticalRemakeStatus.InProduction) return Ready();
        if (remake.Status is not (OpticalRemakeStatus.Open or OpticalRemakeStatus.Ready or OpticalRemakeStatus.AwaitingMaterials))
            return Block("optical_remake_not_ready", "إعادة التصنيع بدأت بالفعل أو ليست قابلة للبدء.");
        if (remake.IsRework || remake.ProductVariantId is not Guid variantId) return Ready();
        if (remake.SourceBreakageId is Guid breakageId)
        {
            var source = await breakages.GetByIdAsync(breakageId, ct);
            if (source is null || source.OpticalJobId != job.Id || source.OpticalJobLineId != remake.OpticalJobLineId ||
                source.ProductVariantId != variantId || source.Quantity != remake.Quantity || !source.RequiresReplacement ||
                source.Status is OpticalBreakageStatus.Cancelled or OpticalBreakageStatus.Closed)
                return Block("optical_remake_breakage_mismatch", "بيانات الكسر لا تطابق إعادة التصنيع.");
            if (source.InventoryTransactionId.HasValue) return Ready();
        }
        if (remake.Status == OpticalRemakeStatus.AwaitingMaterials && remake.ReplacementPurchaseRequestLineId.HasValue)
            return Block("optical_remake_materials_unavailable", "بانتظار استلام طلب شراء البديل المرتبط. حدّث الأمر بعد الاستلام.");
        return await CheckIssueAsync(remake.ReplacementWarehouseId ?? request.WarehouseId, variantId, remake.Quantity, ct);
    }

    private async Task<OpticalPostingReadinessDto> CheckIssueAsync(Guid? warehouseId, Guid variantId, decimal quantity, CancellationToken ct)
    {
        if (warehouseId is not Guid id || id == Guid.Empty)
            return Block("optical_remake_warehouse_required", "اختر مخزن البديل قبل المتابعة.");
        var warehouse = await warehouses.GetByIdAsync(id, ct);
        if (warehouse is null || !warehouse.IsActive || !warehouse.AllowsSalesAllocation)
            return Block("optical_job_warehouse_invalid", "اختر مخزنًا فعالًا ومخصصًا للبيع لصرف البديل.");
        var balance = await balances.GetByWarehouseAndVariantAsync(id, variantId, ct);
        // Insufficient stock creates a purchase request, not a journal. Zero-cost issues do not post a journal either.
        if (balance is null || balance.AvailableQuantity < quantity || balance.AverageUnitCost == 0m)
            return Ready();
        var issue = await posting.CheckOpticalPostingAsync(DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime), ct);
        return issue is null ? Ready() : Block(issue.Value.Code, issue.Value.Message);
    }
}
