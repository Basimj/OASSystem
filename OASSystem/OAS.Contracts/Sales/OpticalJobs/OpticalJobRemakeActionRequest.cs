namespace OAS.Contracts.Sales.OpticalJobs;

public sealed record OpticalJobRemakeActionRequest(
    string RowVersion,
    string RemakeRowVersion,
    Guid? WarehouseId = null,
    bool ChangeWarehouseOnly = false,
    string? CancellationReason = null);
