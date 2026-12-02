using NUnit.Framework;
using OAS.Contracts.Sales.OrderOperations;

namespace OAS.Tests.Sales.Application;

[TestFixture]
public sealed class CustomerOrderPaymentSummaryTests
{
    [Test]
    public void NoPostedInvoice_IsNotUnpaidOrPaid()
    {
        Assert.That(CustomerOrderPaymentSummaryDto.FromCurrencies([]).Status,
            Is.EqualTo(CustomerOrderPaymentStatus.NoPostedInvoice));
    }

    [TestCase(100, 0, 100, CustomerOrderPaymentStatus.Unpaid)]
    [TestCase(100, 40, 60, CustomerOrderPaymentStatus.PartiallyPaid)]
    [TestCase(100, 100, 0, CustomerOrderPaymentStatus.Paid)]
    [TestCase(0, 0, 0, CustomerOrderPaymentStatus.Paid)]
    public void Status_UsesNetInvoiceBalance(int total, int settled, int remaining, CustomerOrderPaymentStatus expected)
    {
        var result = CustomerOrderPaymentSummaryDto.FromCurrencies([new("YER", 2, total, settled, remaining)]);
        Assert.That(result.Status, Is.EqualTo(expected));
    }

    [Test]
    public void DifferentCurrencies_AreNeverAddedTogether()
    {
        var result = CustomerOrderPaymentSummaryDto.FromCurrencies([
            new("YER", 2, 1000m, 1000m, 0m), new("USD", 2, 20m, 0m, 20m)]);
        Assert.That(result.Status, Is.EqualTo(CustomerOrderPaymentStatus.PartiallyPaid));
        Assert.That(result.Currencies.Count, Is.EqualTo(2));
    }
}
