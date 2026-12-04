using MediatR;
using OAS.Application.Abstractions.Messaging;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Accounting.Abstractions;
using OAS.Application.Inventory.Repositories;
using OAS.Application.Sales.Authorization;
using OAS.Application.Sales.Abstractions;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Domain.Accounting.Entities;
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

public sealed record GetOpticalRemakePostingReadinessQuery(Guid JobId, Guid RemakeId, Guid? WarehouseId, bool ChangeWarehouseOnly = false, bool CancelTreatment = false)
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
    TimeProvider timeProvider,
    IOpticalJobInventoryPort inventory,
    IReadRepository<FiscalPeriod, Guid> periods)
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
        if (request.WarehouseId is not Guid warehouseId || warehouseId == Guid.Empty)
            return Block("optical_remake_warehouse_required", "اختر مخزن البديل.");
        var warehouse = await warehouses.GetByIdAsync(warehouseId, ct);
        return warehouse is { IsActive: true, AllowsSalesAllocation: true } ? Ready() : Block("optical_job_warehouse_invalid", "اختر مخزنًا فعالًا ومخصصًا للبيع.");
    }

    public async Task<OpticalPostingReadinessDto> Handle(GetOpticalRemakePostingReadinessQuery request, CancellationToken ct)
    {
        var job = await jobs.GetByIdAsync(request.JobId, ct);
        if (job is null || job.Status is not (OpticalJobStatus.InProduction or OpticalJobStatus.AwaitingQC or OpticalJobStatus.QCPassed))
            return Block("optical_remake_job_state", "لا يمكن بدء المعالجة في المرحلة الحالية.");
        var remake = await remakes.GetByIdAsync(request.RemakeId, ct);
        if (remake is null || remake.OpticalJobId != job.Id)
            return Block("optical_remake_job_mismatch", "إعادة التصنيع لا تخص أمر المعمل.");
        if (request.CancelTreatment)
            return job.Status == OpticalJobStatus.InProduction && !remake.StartedAtUtc.HasValue &&
                remake.Status is (OpticalRemakeStatus.Open or OpticalRemakeStatus.Ready or OpticalRemakeStatus.AwaitingMaterials) &&
                !remake.SourceQualityCheckId.HasValue && !remake.SourceBreakageId.HasValue
                ? Ready() : Block("optical_treatment_cancel_locked", "لا يمكن إلغاء هذه المعالجة دون معالجة آثارها أو نتيجة الجودة.");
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
            return targetBalance is not null && targetBalance.AvailableQuantity + await inventory.GetReservedReplacementAsync(remake.Id, target, replacementVariant, ct) >= remake.Quantity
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
        return await CheckIssueAsync(remake.ReplacementWarehouseId ?? request.WarehouseId, variantId, remake.Quantity, ct, remake.Id);
    }

    private async Task<OpticalPostingReadinessDto> CheckIssueAsync(Guid? warehouseId, Guid variantId, decimal quantity, CancellationToken ct, Guid? remakeId = null)
    {
        if (warehouseId is not Guid id || id == Guid.Empty)
            return Block("optical_remake_warehouse_required", "اختر مخزن البديل قبل المتابعة.");
        var warehouse = await warehouses.GetByIdAsync(id, ct);
        if (warehouse is null || !warehouse.IsActive || !warehouse.AllowsSalesAllocation)
            return Block("optical_job_warehouse_invalid", "اختر مخزنًا فعالًا ومخصصًا للبيع لصرف البديل.");
        var balance = await balances.GetByWarehouseAndVariantAsync(id, variantId, ct);
        // Insufficient stock creates a purchase request, not a journal. Zero-cost issues do not post a journal either.
        var reserved = remakeId.HasValue ? await inventory.GetReservedReplacementAsync(remakeId.Value, id, variantId, ct) : 0m;
        if (balance is null || balance.AvailableQuantity + reserved < quantity) return Ready();
        var date = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var matches = await periods.ListAsync(new Specification<FiscalPeriod>().Where(x => x.StartDate <= date && x.EndDate >= date), ct);
        if (matches.Count != 1 || !matches[0].CanPostAccounting() || matches[0].InventoryLocked)
            return Block("optical_inventory_period_locked", "لا توجد فترة مالية ومخزنية مفتوحة لصرف مواد المعمل.");
        if (balance.AverageUnitCost == 0m) return Ready();
        var issue = await posting.CheckOpticalPostingAsync(date, ct);
        return issue is null ? Ready() : Block(issue.Value.Code, issue.Value.Message);
    }
}
