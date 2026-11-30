namespace OAS.UiLib.Core.Models.Sales;

/// <summary>Rates express base currency units for one unit of the corresponding currency.</summary>
public static class InvoicePaymentMath
{
    public static decimal Convert(decimal amount, decimal oldRate, decimal newRate, int newDecimalPlaces)
    {
        if (oldRate <= 0m || newRate <= 0m) throw new ArgumentOutOfRangeException(nameof(newRate));
        return Math.Round(amount * oldRate / newRate, newDecimalPlaces, MidpointRounding.AwayFromZero);
    }

    public static decimal BaseAmount(decimal amount, decimal rate, int paymentDecimalPlaces, int baseDecimalPlaces)
    {
        if (rate <= 0m) throw new ArgumentOutOfRangeException(nameof(rate));
        return Math.Round(Math.Round(amount, paymentDecimalPlaces, MidpointRounding.AwayFromZero) * rate, baseDecimalPlaces, MidpointRounding.AwayFromZero);
    }

    public static decimal Equivalent(decimal amount, decimal paymentRate, int paymentDecimalPlaces, decimal invoiceRate, int invoiceDecimalPlaces)
        => Convert(Math.Round(amount, paymentDecimalPlaces, MidpointRounding.AwayFromZero), paymentRate, invoiceRate, invoiceDecimalPlaces);
}
