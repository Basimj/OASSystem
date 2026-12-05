using NUnit.Framework;
using OAS.Application.Sales.Prescriptions.Specifications;
using OAS.Contracts.Common.Pagination;
using OAS.Domain.Sales.Entities;

namespace OAS.Tests.Sales.Prescriptions;

[TestFixture]
public sealed class PrescriptionSpecificationFactoryTests
{
    [Test]
    public void CustomerSearch_RespectsMatchedCustomerIds()
    {
        var customerId = Guid.NewGuid();
        var prescription = Prescription.Create(Guid.NewGuid(), "RX-2026-001", customerId, new DateOnly(2026, 11, 12));
        var factory = new PrescriptionSpecificationFactory();
        var spec = factory.CreatePageSpecification(new PageRequest { Search = "عميل تجريبي", Status = "Draft" }, [customerId]);
        Assert.That(spec.Criteria, Is.Not.Null);
        Assert.That(spec.Criteria!.Compile()(prescription), Is.True);
    }

    [Test]
    public void StatusFilter_RemainsActiveTogetherWithCustomerSearch()
    {
        var customerId = Guid.NewGuid();
        var prescription = Prescription.Create(Guid.NewGuid(), "RX-2026-002", customerId, new DateOnly(2026, 11, 12));
        var factory = new PrescriptionSpecificationFactory();
        var spec = factory.CreatePageSpecification(new PageRequest { Search = "عميل تجريبي", Status = "Cancelled" }, [customerId]);
        Assert.That(spec.Criteria, Is.Not.Null);
        Assert.That(spec.Criteria!.Compile()(prescription), Is.False);
    }

    [Test]
    public void SearchByCode_StillWorksWithoutCustomerMatch()
    {
        var prescription = Prescription.Create(Guid.NewGuid(), "RX-2026-003", Guid.NewGuid(), new DateOnly(2026, 11, 12));
        var factory = new PrescriptionSpecificationFactory();
        var spec = factory.CreatePageSpecification(new PageRequest { Search = "RX-2026" }, []);
        Assert.That(spec.Criteria!.Compile()(prescription), Is.True);
    }
    [TestCase(12, true)]
    [TestCase(13, true)]
    [TestCase(11, false)]
    [TestCase(14, false)]
    public void DateRange_IsInclusiveAndCombinesWithStatusAndSearch(int day, bool expected)
    {
        var prescription = Prescription.Create(Guid.NewGuid(), "RX-2026-004", Guid.NewGuid(), new DateOnly(2026, 11, day));
        var spec = new PrescriptionSpecificationFactory().CreatePageSpecification(new PageRequest
        {
            Search = "RX-2026", Status = "Draft", DateFrom = new DateOnly(2026, 11, 12), DateTo = new DateOnly(2026, 11, 13)
        });
        Assert.That(spec.Criteria!.Compile()(prescription), Is.EqualTo(expected));
    }
}
