using OAS.Contracts.Sales.Enums;

namespace OAS.Contracts.Sales.OpticalJobs;

public sealed record OpticalJobRemakeDto(
    Guid Id,
    Guid OpticalJobId,
    Guid? SourceQualityCheckId,
    Guid? SourceBreakageId,
    Guid OpticalJobLineId,
    Guid? ProductVariantId,
    decimal Quantity,
    OpticalRemakeStatus Status,
    string Reason,
    Guid? ReplacementPurchaseRequestLineId,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string RowVersion,
    bool IsRework = false,
    Guid? ReplacementWarehouseId = null,
    string? ReplacementWarehouseName = null,
    string? PurchaseRequestCode = null,
    Guid? PurchaseRequestId = null,
    bool ReplacementIssued = false,
    decimal? TotalCostBase = null,
    Guid? InventoryTransactionId = null,
    string? InventoryTransactionNumber = null,
    Guid? JournalEntryId = null,
    string? JournalNumber = null,
    Guid? ResultQualityCheckId = null);
