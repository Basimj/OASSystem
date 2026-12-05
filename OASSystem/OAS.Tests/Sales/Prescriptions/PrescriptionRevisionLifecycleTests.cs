using NUnit.Framework;
using OAS.Domain.Sales.Entities;
using OAS.Domain.Sales.Enums;
using OAS.Domain.Exceptions;

namespace OAS.Tests.Sales.Prescriptions;

[TestFixture]
public sealed class PrescriptionRevisionLifecycleTests
{
    [Test]
    public void StatusCommandRejectsManualActivationBeforeAccessingPersistence()
    {
        var handler = new OAS.Application.Sales.Prescriptions.Commands.SetPrescriptionStatusCommandHandler(
            null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, TimeProvider.System);
        var request = new OAS.Application.Sales.Prescriptions.Commands.SetPrescriptionStatusCommand(
            Guid.NewGuid(), new OAS.Contracts.Sales.Prescriptions.SetPrescriptionStatusRequest(
                OAS.Contracts.Sales.Enums.PrescriptionStatus.Active, "unused"));
        var error = Assert.ThrowsAsync<OAS.Application.Common.Exceptions.ConflictException>(
            async () => await handler.Handle(request, CancellationToken.None));
        Assert.That(error!.Code, Is.EqualTo("sales_revision_status"));
    }

    [Test]
    public void NewExamAndCancellationPreserveHistoryAndDoNotReactivateOldExam()
    {
        var date = new DateOnly(2026, 11, 1);
        var rx = Prescription.Create(Guid.NewGuid(), "RX-01", Guid.NewGuid(), date, "Doctor A", "Clinic A", "First exam");
        var first = rx.AddRevision(Guid.NewGuid(), date);
        first.SetEyeDetail(Guid.NewGuid(), EyeSide.RightOD, sph: -1m);
        rx.SetStatus(PrescriptionStatus.Active);
        Assert.Throws<DomainException>(() => rx.SetStatus(PrescriptionStatus.Cancelled));
        var second = rx.AddRevision(Guid.NewGuid(), date.AddDays(5));
        second.SetEyeDetail(Guid.NewGuid(), EyeSide.RightOD, sph: -2m);
        rx.SetRevisionExam(second, date.AddDays(5), "Doctor B", "Clinic B", "Second exam");
        Assert.Throws<DomainException>(() => rx.CancelRevision(first.Id, "Old exam", DateTimeOffset.UtcNow, "tester"));
        Assert.That(first.IsActive, Is.True);
        Assert.That(second.IsCurrent, Is.True);
        rx.CancelRevision(second.Id, "Incorrect exam", DateTimeOffset.UtcNow, "tester");
        Assert.Multiple(() =>
        {
            Assert.That(first.PrescribedBy, Is.EqualTo("Doctor A"));
            Assert.That(first.EyeDetails.Single().SPH, Is.EqualTo(-1m));
            Assert.That(second.PrescribedBy, Is.EqualTo("Doctor B"));
            Assert.That(second.CancellationReason, Is.EqualTo("Incorrect exam"));
            Assert.That(second.IsActive, Is.False);
            Assert.That(rx.Revisions.Any(x => x.IsCurrent), Is.False);
            Assert.That(rx.Status, Is.EqualTo(PrescriptionStatus.Draft));
            Assert.That(rx.IsActive, Is.True);
        });
        Assert.Throws<DomainException>(() => rx.CancelRevision(second.Id, "Again", DateTimeOffset.UtcNow, "tester"));
        Assert.Throws<DomainException>(() => rx.SetStatus(PrescriptionStatus.Active));
        var third = rx.AddRevision(Guid.NewGuid(), date.AddDays(10));
        third.SetEyeDetail(Guid.NewGuid(), EyeSide.RightOD, sph: -3m);
        rx.SetStatus(PrescriptionStatus.Active);
        Assert.Multiple(() =>
        {
            Assert.That(third.RevisionNumber, Is.EqualTo(3));
            Assert.That(third.IsCurrent, Is.True);
            Assert.That(first.IsCurrent, Is.False);
            Assert.That(second.IsActive, Is.False);
            Assert.That(rx.Status, Is.EqualTo(PrescriptionStatus.Active));
        });
    }
}
