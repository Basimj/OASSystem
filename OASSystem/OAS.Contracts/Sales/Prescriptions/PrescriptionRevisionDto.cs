namespace OAS.Contracts.Sales.Prescriptions;

public sealed record PrescriptionRevisionDto(
    Guid Id,
    Guid PrescriptionId,
    int RevisionNumber,
    DateOnly EffectiveDate,
    string? Reason,
    bool IsCurrent,
    bool IsActive,
    string RowVersion,
    DateTimeOffset CreatedAtUtc,
    string? CreatedBy,
    DateTimeOffset? LastModifiedAtUtc,
    string? LastModifiedBy,
    IReadOnlyList<PrescriptionEyeDetailDto> EyeDetails)
{
    public DateOnly PrescriptionDate { get; init; }
    public string? PrescribedBy { get; init; }
    public string? ClinicName { get; init; }
    public string? Notes { get; init; }
    public string? CancellationReason { get; init; }
    public DateTimeOffset? CancelledAtUtc { get; init; }
    public string? CancelledBy { get; init; }
}
