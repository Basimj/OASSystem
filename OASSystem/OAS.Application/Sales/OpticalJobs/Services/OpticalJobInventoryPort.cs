using OAS.Application.Abstractions.Numbering;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Common.Exceptions;
using OAS.Application.Inventory.Repositories;
using OAS.Application.Inventory.Services;
using OAS.Application.Sales.Abstractions;
using OAS.Domain.Entities.Inventory;
using OAS.Domain.Enums.Inventory;

namespace OAS.Application.Sales.OpticalJobs.Services;

public sealed class OpticalJobInventoryPort(
    IInventoryBalanceRepository balances,
    IInventoryTransactionRepository transactions,
    IRepository<InventoryTransactionLine, Guid> transactionLines,
    IInventoryPostingService posting,
    IReadRepository<Warehouse, Guid> warehouses,
    ISequenceNumberGenerator sequences,
    IRepository<StockReservation, Guid> reservations,
    IReadRepository<OAS.Domain.Accounting.Entities.FiscalPeriod, Guid> periods) : IOpticalJobInventoryPort
{
    private readonly List<StockReservation> _createdReservations = [];
    private async Task<IReadOnlyList<StockReservation>> ActiveReservationsAsync(Guid remakeId, CancellationToken ct)
    {
        var persisted = await reservations.ListAsync(new Specification<StockReservation>().Where(x => x.SourceModule == "Optical" &&
            x.SourceDocumentType == "OpticalRemake" && x.SourceLineId == remakeId && x.Status == StockReservationStatus.Active && x.IsActive).Tracking(), ct);
        return persisted.Concat(_createdReservations.Where(x => x.SourceLineId == remakeId))
            .Where(x => x.Status == StockReservationStatus.Active && x.IsActive).DistinctBy(x => x.Id).ToArray();
    }

    public async Task<decimal> GetReservedReplacementAsync(Guid remakeId, Guid warehouseId, Guid variantId, CancellationToken ct = default) =>
        (await ActiveReservationsAsync(remakeId, ct)).Where(x => x.WarehouseId == warehouseId && x.ProductVariantId == variantId).Sum(x => x.Quantity);

    public async Task<decimal> ReserveReplacementAsync(Guid jobId, Guid remakeId, Guid warehouseId, Guid variantId, decimal quantity, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        await EnsureSalesAllocatableWarehouseAsync(warehouseId, ct);
        var active = await ActiveReservationsAsync(remakeId, ct);
        if (active.Any(x => x.SourceDocumentId != jobId || x.WarehouseId != warehouseId || x.ProductVariantId != variantId))
            throw new ConflictException("optical_reservation_mismatch", "حجز البديل لا يطابق المعالجة والمخزن.");
        var reserved = active.Sum(x => x.Quantity);
        if (reserved > quantity) throw new ConflictException("optical_reservation_quantity", "كمية الحجز أكبر من كمية المعالجة.");
        if (reserved == quantity) return reserved;
        var balance = await balances.GetByWarehouseAndVariantAsync(warehouseId, variantId, ct);
        var additional = Math.Min(quantity - reserved, Math.Max(0m, balance?.AvailableQuantity ?? 0m));
        if (additional <= 0m || balance is null) return reserved;
        if (!balance.TryReserve(additional)) throw new ConflictException("optical_reservation_conflict", "تغير رصيد البديل؛ حدّث الأمر.");
        balances.Update(balance);
        var reservation = StockReservation.Create(Guid.NewGuid(), variantId, warehouseId, additional,
            "Optical", "OpticalRemake", jobId, remakeId, atUtc);
        await reservations.AddAsync(reservation, ct);
        _createdReservations.Add(reservation);
        return reserved + additional;
    }

    public async Task ReleaseReplacementAsync(Guid remakeId, DateTimeOffset atUtc, bool consuming, CancellationToken ct = default)
    {
        foreach (var reservation in await ActiveReservationsAsync(remakeId, ct))
        {
            var balance = await balances.GetByWarehouseAndVariantAsync(reservation.WarehouseId, reservation.ProductVariantId, ct)
                ?? throw new ConflictException("optical_reservation_conflict", "رصيد المخزون المرتبط بالحجز غير موجود.");
            balance.ReleaseReservation(reservation.Quantity);
            balances.Update(balance);
            if (consuming) reservation.Consume(atUtc); else reservation.Release(atUtc);
        }
        // The caller issues the material in the same database transaction. A posting failure rolls back both steps.
    }

    private async Task EnsureInventoryPeriodAsync(DateTimeOffset atUtc, CancellationToken ct)
    {
        var date = DateOnly.FromDateTime(atUtc.UtcDateTime);
        var matches = await periods.ListAsync(new Specification<OAS.Domain.Accounting.Entities.FiscalPeriod>()
            .Where(x => x.StartDate <= date && x.EndDate >= date), ct);
        if (matches.Count != 1 || !matches[0].CanPostAccounting() || matches[0].InventoryLocked)
            throw new ConflictException("optical_inventory_period_locked", "لا توجد فترة مالية ومخزنية مفتوحة لصرف مواد المعمل.");
    }

    public async Task<decimal> GetAvailableQuantityAsync(Guid warehouseId, Guid productVariantId, CancellationToken cancellationToken = default)
    {
        var warehouse = await warehouses.GetByIdAsync(warehouseId, cancellationToken);
        if (warehouse is null || !warehouse.IsActive || !warehouse.AllowsSalesAllocation) return 0m;
        return (await balances.GetByWarehouseAndVariantAsync(warehouseId, productVariantId, cancellationToken))?.AvailableQuantity ?? 0m;
    }

    public async Task<OpticalJobInventoryPostingResult> IssueMaterialsAsync(Guid opticalJobId, Guid requestId, string jobCode, Guid warehouseId,
        IReadOnlyCollection<OpticalJobMaterialIssueLine> lines, string createdBy, DateTimeOffset atUtc, CancellationToken cancellationToken = default)
    {
        if (requestId == Guid.Empty) throw new ConflictException("optical_job_material_request_id_required", "معرف طلب صرف المواد مطلوب.");
        if (lines.Count == 0) throw new ConflictException("optical_job_materials_required", "يجب تحديد مواد إضافية واحدة على الأقل للصرف.");
        await EnsureSalesAllocatableWarehouseAsync(warehouseId, cancellationToken);
        var existing = (await transactions.ListAsync(new Specification<InventoryTransaction>().Where(x =>
            x.TransactionType == InventoryTransactionType.ProductionIssue && x.ReferenceType == "OpticalJobMaterialIssue" && x.ReferenceId == requestId), cancellationToken)).FirstOrDefault();
        if (existing is not null)
        {
            var oldLines = await transactions.GetLinesAsync(existing.Id, cancellationToken);
            return new(existing.Id, oldLines.Sum(x => x.TotalCost));
        }

        await EnsureInventoryPeriodAsync(atUtc, cancellationToken);
        var seq = await sequences.NextAsync("InventoryTransaction", cancellationToken);
        var tx = new InventoryTransaction($"TXN-{atUtc.Year:0000}-{seq:000000}", InventoryTransactionType.ProductionIssue, atUtc,
            sourceWarehouseId: warehouseId, referenceType: "OpticalJobMaterialIssue", referenceId: requestId,
            reason: $"Optical job additional materials {jobCode}");
        await transactions.AddAsync(tx, cancellationToken);
        decimal total = 0m;
        foreach (var material in lines.GroupBy(x => x.ProductVariantId).Select(g => new OpticalJobMaterialIssueLine(g.Key, g.Sum(x => x.Quantity))))
        {
            if (material.ProductVariantId == Guid.Empty || material.Quantity <= 0m)
                throw new ConflictException("optical_job_material_invalid", "بيانات مادة الإنتاج غير صالحة.");
            var cost = await posting.GetAvailableOutboundUnitCostAsync(warehouseId, material.ProductVariantId, material.Quantity, cancellationToken);
            var line = new InventoryTransactionLine(tx.Id, material.ProductVariantId, material.Quantity, cost, $"Optical job {jobCode}");
            await transactionLines.AddAsync(line, cancellationToken);
            await posting.PostMovementAsync(warehouseId, material.ProductVariantId, InventoryMovementType.Out, material.Quantity, cost,
                tx.Id, line.Id, atUtc, createdBy, cancellationToken);
            total += line.TotalCost;
        }
        tx.Post(atUtc, createdBy);
        return new(tx.Id, total);
    }

    public async Task<OpticalJobInventoryPostingResult> ScrapAsync(Guid breakageId, string jobCode, Guid warehouseId,
        Guid productVariantId, decimal quantity, string createdBy, DateTimeOffset atUtc, CancellationToken cancellationToken = default)
    {
        await EnsureSalesAllocatableWarehouseAsync(warehouseId, cancellationToken);
        var existing = (await transactions.ListAsync(new Specification<InventoryTransaction>().Where(x =>
            x.TransactionType == InventoryTransactionType.Scrap && x.ReferenceType == "OpticalJobBreakage" && x.ReferenceId == breakageId), cancellationToken)).FirstOrDefault();
        if (existing is not null)
        {
            var oldLines = await transactions.GetLinesAsync(existing.Id, cancellationToken);
            return new(existing.Id, oldLines.Sum(x => x.TotalCost));
        }
        if (warehouseId == Guid.Empty || productVariantId == Guid.Empty || quantity <= 0m)
            throw new ConflictException("optical_breakage_inventory_invalid", "بيانات المخزون للكسر غير صالحة.");

        await EnsureInventoryPeriodAsync(atUtc, cancellationToken);
        var seq = await sequences.NextAsync("InventoryTransaction", cancellationToken);
        var tx = new InventoryTransaction($"TXN-{atUtc.Year:0000}-{seq:000000}", InventoryTransactionType.Scrap, atUtc,
            sourceWarehouseId: warehouseId, referenceType: "OpticalJobBreakage", referenceId: breakageId,
            reason: $"Optical breakage {jobCode}");
        await transactions.AddAsync(tx, cancellationToken);
        var cost = await posting.GetAvailableOutboundUnitCostAsync(warehouseId, productVariantId, quantity, cancellationToken);
        var line = new InventoryTransactionLine(tx.Id, productVariantId, quantity, cost, $"Breakage {jobCode}");
        await transactionLines.AddAsync(line, cancellationToken);
        await posting.PostMovementAsync(warehouseId, productVariantId, InventoryMovementType.Out, quantity, cost,
            tx.Id, line.Id, atUtc, createdBy, cancellationToken);
        tx.Post(atUtc, createdBy);
        return new(tx.Id, line.TotalCost);
    }
    private async Task EnsureSalesAllocatableWarehouseAsync(Guid warehouseId, CancellationToken cancellationToken)
    {
        var warehouse = await warehouses.GetByIdAsync(warehouseId, cancellationToken)
            ?? throw new ConflictException("optical_job_warehouse_missing", "مخزن مواد المعمل غير موجود.");
        if (!warehouse.IsActive)
            throw new ConflictException("optical_job_warehouse_inactive", "مخزن مواد المعمل غير فعال.");
        if (!warehouse.AllowsSalesAllocation)
            throw new ConflictException("optical_job_warehouse_quarantined", "لا يمكن صرف مواد إنتاج من مخزن حجر/غير مخصص للبيع.");
    }
}
