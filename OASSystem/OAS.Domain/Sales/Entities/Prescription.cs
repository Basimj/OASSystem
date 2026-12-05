using OAS.Domain.Common.Entities;
using OAS.Domain.Exceptions;
using OAS.Domain.Sales.Enums;
using OAS.Domain.Sales.Rules;

namespace OAS.Domain.Sales.Entities;

public sealed class Prescription : AuditableEntity<Guid>
{
    private readonly List<PrescriptionRevision> _revisions = [];

    private Prescription() { }

    private Prescription(
        Guid id,
        string prescriptionCode,
        Guid customerId,
        DateOnly prescriptionDate,
        string? prescribedBy,
        string? clinicName,
        string? notes)
    {
        Id = SalesDomainGuard.Required(id, "Prescription id");
        PrescriptionCode = SalesDomainGuard.Required(prescriptionCode, 40, "Prescription code");
        CustomerId = SalesDomainGuard.Required(customerId, "Customer id");
        PrescriptionDate = prescriptionDate;
        PrescribedBy = SalesDomainGuard.Optional(prescribedBy, 150, "Prescribed by");
        ClinicName = SalesDomainGuard.Optional(clinicName, 150, "Clinic name");
        Notes = SalesDomainGuard.Optional(notes, 1000, "Prescription notes");
        Status = PrescriptionStatus.Draft;
        IsActive = true;
    }

    public string PrescriptionCode { get; private set; } = string.Empty;
    public Guid CustomerId { get; private set; }
    public DateOnly PrescriptionDate { get; private set; }
    public PrescriptionStatus Status { get; private set; }
    public string? PrescribedBy { get; private set; }
    public string? ClinicName { get; private set; }
    public string? Notes { get; private set; }
    public bool IsActive { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public IReadOnlyCollection<PrescriptionRevision> Revisions => _revisions.AsReadOnly();

    public static Prescription Create(
        Guid id,
        string prescriptionCode,
        Guid customerId,
        DateOnly prescriptionDate,
        string? prescribedBy = null,
        string? clinicName = null,
        string? notes = null) =>
        new(id, prescriptionCode, customerId, prescriptionDate, prescribedBy, clinicName, notes);

    public void UpdateDetails(
        DateOnly prescriptionDate,
        string? prescribedBy,
        string? clinicName,
        string? notes)
    {
        EnsureEditable();
        PrescriptionDate = prescriptionDate;
        PrescribedBy = SalesDomainGuard.Optional(prescribedBy, 150, "Prescribed by");
        ClinicName = SalesDomainGuard.Optional(clinicName, 150, "Clinic name");
        Notes = SalesDomainGuard.Optional(notes, 1000, "Prescription notes");
        _revisions.SingleOrDefault(x => x.IsCurrent && x.IsActive)?.SetExam(PrescriptionDate, PrescribedBy, ClinicName, Notes);
    }

    public PrescriptionRevision AddRevision(
        Guid revisionId,
        DateOnly effectiveDate,
        string? reason = null)
    {
        EnsureEditable();

        foreach (var current in _revisions.Where(x => x.IsCurrent))
            current.MarkSuperseded();

        var nextRevision = _revisions.Count == 0
            ? 1
            : _revisions.Max(x => x.RevisionNumber) + 1;

        var revision = PrescriptionRevision.Create(
            revisionId,
            Id,
            nextRevision,
            effectiveDate,
            reason,
            isCurrent: true,
            isActive: true);

        revision.SetExam(PrescriptionDate, PrescribedBy, ClinicName, Notes);
        _revisions.Add(revision);
        return revision;
    }

    public void SetRevisionExam(PrescriptionRevision revision, DateOnly date, string? doctor, string? clinic, string? notes)
    {
        if (!_revisions.Contains(revision) || !revision.IsCurrent)
            throw new DomainException("Only the current revision can receive exam details.");
        UpdateDetails(date, doctor, clinic, notes);
    }

    public void CancelRevision(Guid id, string reason, DateTimeOffset at, string? actor)
    {
        var revision = _revisions.SingleOrDefault(x => x.Id == id)
            ?? throw new DomainException("Prescription revision not found.");
        if (!revision.IsCurrent || !revision.IsActive)
            throw new DomainException("Only the current active prescription revision can be cancelled.");
        revision.Cancel(reason, at, actor);
        Status = PrescriptionStatus.Draft;
        IsActive = true;
    }

    public void SetStatus(PrescriptionStatus status)
    {
        SalesDomainGuard.Defined(status, "Prescription status");
        if (status != PrescriptionStatus.Active)
            throw new DomainException("Change prescription status through creation or cancellation of the current revision.");
        EnsureReadyForActivation();
        Status = PrescriptionStatus.Active;
        IsActive = true;
    }

    private void EnsureReadyForActivation()
    {
        var currentRevision = _revisions.SingleOrDefault(x => x.IsCurrent && x.IsActive);

        if (currentRevision is null)
            throw new DomainException("A prescription cannot be activated without a current active revision.");

        if (currentRevision.EyeDetails.Count == 0)
            throw new DomainException("A prescription cannot be activated without eye details in its current revision.");
    }

    private void EnsureEditable()
    {
        if (Status is PrescriptionStatus.Superseded or PrescriptionStatus.Cancelled)
            throw new DomainException("Superseded or cancelled prescriptions cannot be modified.");
    }
}
