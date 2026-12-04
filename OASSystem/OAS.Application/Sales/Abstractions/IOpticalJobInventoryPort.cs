namespace OAS.Application.Sales.Abstractions;

public sealed record OpticalJobMaterialIssueLine(Guid ProductVariantId, decimal Quantity);
public sealed record OpticalJobInventoryPostingResult(Guid InventoryTransactionId, decimal TotalCostBase);

public interface IOpticalJobInventoryPort
{
    Task<decimal> ReserveReplacementAsync(Guid jobId, Guid remakeId, Guid warehouseId, Guid variantId, decimal quantity, DateTimeOffset atUtc, CancellationToken ct = default);
    Task<decimal> GetReservedReplacementAsync(Guid remakeId, Guid warehouseId, Guid variantId, CancellationToken ct = default);
    Task ReleaseReplacementAsync(Guid remakeId, DateTimeOffset atUtc, bool consuming, CancellationToken ct = default);
    Task<decimal> GetAvailableQuantityAsync(Guid warehouseId, Guid productVariantId, CancellationToken cancellationToken = default);
    Task<OpticalJobInventoryPostingResult> IssueMaterialsAsync(Guid opticalJobId, Guid requestId, string jobCode, Guid warehouseId,
        IReadOnlyCollection<OpticalJobMaterialIssueLine> lines, string createdBy, DateTimeOffset atUtc,
        CancellationToken cancellationToken = default);
    Task<OpticalJobInventoryPostingResult> ScrapAsync(Guid breakageId, string jobCode, Guid warehouseId,
        Guid productVariantId, decimal quantity, string createdBy, DateTimeOffset atUtc,
        CancellationToken cancellationToken = default);
}
