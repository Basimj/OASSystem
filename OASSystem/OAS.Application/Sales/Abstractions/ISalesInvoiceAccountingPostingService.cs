using OAS.Domain.Sales.Entities;

namespace OAS.Application.Sales.Abstractions;

public interface ISalesInvoiceAccountingPostingService
{
    Task<Guid> PostAsync(SalesInvoice invoice, Guid postedBy, DateTime postedAtUtc, CancellationToken cancellationToken = default);
    Task<Guid> PostFinancialOnlyAsync(SalesInvoice invoice, Guid postedBy, DateTime postedAtUtc, CancellationToken cancellationToken = default);
    Task PostDeferredCostAsync(SalesInvoice invoice, IReadOnlyList<SalesInventoryLineCostResult> costs, Guid postedBy, DateTime postedAtUtc, CancellationToken cancellationToken = default);
}
