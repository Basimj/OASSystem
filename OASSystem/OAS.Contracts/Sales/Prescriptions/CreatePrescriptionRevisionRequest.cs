namespace OAS.Contracts.Sales.Prescriptions;

public sealed record CreatePrescriptionRevisionRequest(
    DateOnly EffectiveDate,
    string? Reason,
    IReadOnlyList<PrescriptionEyeDetailRequest> EyeDetails,
    string PrescriptionRowVersion)
{
    public DateOnly? PrescriptionDate { get; init; }
    public string? PrescribedBy { get; init; }
    public string? ClinicName { get; init; }
    public string? Notes { get; init; }
}
