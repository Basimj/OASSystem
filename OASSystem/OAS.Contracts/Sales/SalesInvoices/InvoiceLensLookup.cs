namespace OAS.Contracts.Sales.SalesInvoices;

public sealed record InvoiceLensLookupRequest(Guid SeedVariantId, decimal SPH, decimal CYL, decimal? ADD, Guid? WarehouseId, bool CreateIfMissing = false, Guid? ProductId = null);
public sealed record InvoiceLensLookupResult(Guid? VariantId, string? SKU, string? VariantName, decimal AvailableQuantity, bool Created, decimal? SellingPrice = null);
