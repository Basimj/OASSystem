using OAS.Contracts.Sales.Enums;

namespace OAS.Contracts.Sales.CustomerOrders;

public sealed record CustomerOrderLineDto(
    Guid Id,
    Guid CustomerOrderId,
    int LineNumber,
    Guid? GroupId,
    SalesLineType LineType,
    Guid? ProductVariantId,
    Guid? WarehouseId,
    string DescriptionSnapshot,
    decimal Quantity,
    decimal BaseUnitPrice,
    decimal ActualUnitPrice,
    SalesDiscountType DiscountType,
    decimal? DiscountValue,
    decimal DiscountAmount,
    decimal? TaxRate,
    decimal TaxAmount,
    decimal NetAmount,
    decimal FinalAmount,
    Guid? PrescriptionRevisionId,
    EyeSide? PrescriptionEye,
    bool RequiresProduction,
    string? Notes,
    bool IsActive,
    string RowVersion,
    string? ProductCode = null,
    string? ProductName = null,
    string? WarehouseCode = null,
    string? WarehouseName = null,
    string? PrescriptionCode = null,
    int? PrescriptionRevisionNumber = null,
    Guid? ProductCategoryId = null,
    string? ProductCategoryCode = null,
    string? ProductCategoryName = null,
    Guid? ProductTypeId = null,
    string? ProductTypeCode = null,
    string? ProductTypeName = null,
    string? ProductTypeSystemKey = null,
    bool? ProductIsStockItem = null,
    CustomerOrderLineOpticalSnapshotDto? OpticalSnapshot = null,
    bool? ProductIsPrescriptionLens = null,
    decimal? LensSPH = null,
    decimal? LensCYL = null,
    decimal? LensADD = null)
{
    public Guid? ProductId { get; init; }
    public string? ProductDefinitionName { get; init; }
    public decimal HeaderDiscountAllocated { get; init; }
}
