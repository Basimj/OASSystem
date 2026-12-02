namespace OAS.Contracts.Sales.OrderOperations;

public enum CustomerOrderPaymentStatus : byte
{
    NoPostedInvoice = 0,
    Unpaid = 1,
    PartiallyPaid = 2,
    Paid = 3
}

// Net invoice amounts after posted returns, in each invoice currency.
public sealed record CustomerOrderPaymentCurrencyDto(
    string CurrencyCode, byte DecimalPlaces, decimal Total, decimal Settled, decimal Remaining);

public sealed record CustomerOrderPaymentSummaryDto(
    CustomerOrderPaymentStatus Status,
    IReadOnlyList<CustomerOrderPaymentCurrencyDto> Currencies)
{
    public static CustomerOrderPaymentSummaryDto Empty { get; } = new(CustomerOrderPaymentStatus.NoPostedInvoice, []);

    public static CustomerOrderPaymentSummaryDto FromCurrencies(IReadOnlyList<CustomerOrderPaymentCurrencyDto> currencies)
    {
        if (currencies.Count == 0) return Empty;
        var status = currencies.All(x => x.Remaining <= 0m) ? CustomerOrderPaymentStatus.Paid
            : currencies.Any(x => x.Settled > 0m) ? CustomerOrderPaymentStatus.PartiallyPaid
            : CustomerOrderPaymentStatus.Unpaid;
        return new(status, currencies);
    }
}
