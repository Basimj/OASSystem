using OAS.Contracts.Sales.Enums;

namespace OAS.Contracts.Sales.Prescriptions;

public sealed record SetPrescriptionStatusRequest(
    PrescriptionStatus Status,
    string RowVersion)
{
    public Guid? RevisionId { get; init; }
    public string? RevisionRowVersion { get; init; }
    public string? CancellationReason { get; init; }
}
