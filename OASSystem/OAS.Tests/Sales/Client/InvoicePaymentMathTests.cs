using NUnit.Framework;
using OAS.UiLib.Core.Models.Sales;

namespace OAS.Tests.Sales.Client;

[TestFixture]
public sealed class InvoicePaymentMathTests
{
    [Test]
    public void ConvertsFullAndPartialAmountsWithoutChangingEconomicValue()
    {
        Assert.That(InvoicePaymentMath.Convert(20m, 140m, 1m, 2), Is.EqualTo(2800m));
        Assert.That(InvoicePaymentMath.Convert(2800m, 1m, 140m, 2), Is.EqualTo(20m));
        Assert.That(InvoicePaymentMath.Convert(5m, 140m, 1m, 2), Is.EqualTo(700m));
        Assert.That(InvoicePaymentMath.Equivalent(700m, 1m, 2, 140m, 2), Is.EqualTo(5m));
    }
    [Test]
    public void RoundsToPaymentCurrencyAndRejectsInvalidRates()
    {
        Assert.That(InvoicePaymentMath.Convert(10m, 1m, 3m, 2), Is.EqualTo(3.33m));
        Assert.That(InvoicePaymentMath.BaseAmount(3.335m, 3m, 2, 2), Is.EqualTo(10.02m));
        Assert.Throws<ArgumentOutOfRangeException>(() => InvoicePaymentMath.Convert(20m, 1m, 0m, 2));
    }
}
