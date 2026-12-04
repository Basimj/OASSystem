using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Sales.Abstractions;
using OAS.Domain.Sales.Entities;
using OAS.Domain.Sales.Enums;

namespace OAS.Application.Sales.OpticalJobs.Services;

/// <summary>
/// Resumes optical remakes when a supplier receipt supplies their replacement material.
/// Reserve delivered materials; issue and accounting belong to StartRemakeAsync.
/// </summary>
public sealed class OpticalReplacementReceiptService(
    IRepository<OpticalJobRemake, Guid> remakes,
    IRepository<OpticalJobBreakage, Guid> breakages,
    IReadRepository<OpticalJob, Guid> jobs,
    IOpticalJobInventoryPort inventory,
    TimeProvider timeProvider) : IOpticalReplacementReceiptService
{
    public async Task ReconcileAsync(Guid warehouseId, IReadOnlyCollection<Guid> purchaseRequestLineIds,
        CancellationToken cancellationToken = default)
    {
        if (warehouseId == Guid.Empty || purchaseRequestLineIds.Count == 0) return;
        var sourceIds = purchaseRequestLineIds.Where(x => x != Guid.Empty).Distinct().ToArray();
        if (sourceIds.Length == 0) return;

        var rows = await remakes.ListAsync(new Specification<OpticalJobRemake>()
            .Where(x => x.Status == OpticalRemakeStatus.AwaitingMaterials &&
                        x.ReplacementPurchaseRequestLineId.HasValue &&
                        sourceIds.Contains(x.ReplacementPurchaseRequestLineId.Value))
            .Tracking(), cancellationToken);

        foreach (var remake in rows)
        {
            if (remake.IsRework || !remake.ProductVariantId.HasValue ||
                (remake.ReplacementWarehouseId.HasValue && remake.ReplacementWarehouseId.Value != warehouseId)) continue;
            remake.ConfigureTreatment(false, warehouseId);
            if (remake.SourceBreakageId.HasValue)
            {
                var breakage = await breakages.GetForUpdateAsync(remake.SourceBreakageId.Value, cancellationToken);
                if (breakage is null || breakage.Status is OpticalBreakageStatus.Closed or OpticalBreakageStatus.Cancelled) continue;
                if (breakage.InventoryTransactionId.HasValue)
                {
                    remake.MarkReady();
                    remakes.Update(remake);
                    continue;
                }
            }
            var job = await jobs.GetByIdAsync(remake.OpticalJobId, cancellationToken);
            if (job is null || !job.IsActive) continue;
            var reserved = await inventory.ReserveReplacementAsync(job.Id, remake.Id, warehouseId,
                remake.ProductVariantId.Value, remake.Quantity, timeProvider.GetUtcNow(), cancellationToken);
            if (reserved < remake.Quantity) { remakes.Update(remake); continue; }

            remake.MarkReady();
            remakes.Update(remake);
        }
    }
}
