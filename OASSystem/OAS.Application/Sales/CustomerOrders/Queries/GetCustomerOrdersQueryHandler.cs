using MediatR;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Domain.Sales.Entities;
using OAS.Domain.Sales.Enums;
using OAS.Application.Sales.Abstractions;
using OAS.Application.Sales.CustomerOrders.Specifications;
using OAS.Application.Sales.Services;
using OAS.Contracts.Common.Pagination;
using OAS.Contracts.Sales.CustomerOrders;

namespace OAS.Application.Sales.CustomerOrders.Queries;

public sealed class GetCustomerOrdersQueryHandler(ICustomerOrderAggregateRepository repository, CustomerOrderSpecificationFactory specs, SalesDtoAssembler assembler, IReadRepository<SalesInvoice, Guid> invoices)
    : IRequestHandler<GetCustomerOrdersQuery, PagedResult<CustomerOrderDto>>
{
    public async Task<PagedResult<CustomerOrderDto>> Handle(GetCustomerOrdersQuery request, CancellationToken ct)
    {
        var r = request.Request.Normalize();
        var page = await repository.GetPageAsync(specs.CreatePageSpecification(r), ct);
        var items = new List<CustomerOrderDto>(page.Items.Count);
        var ids = page.Items.Select(x => x.Id).ToArray();
        var invoiceRows = ids.Length == 0 ? Array.Empty<SalesInvoice>() : await invoices.ListAsync(new Specification<SalesInvoice>().Where(x => x.CustomerOrderId.HasValue && ids.Contains(x.CustomerOrderId.Value) && x.Status != SalesInvoiceStatus.Cancelled), ct);
        var byOrder = invoiceRows.GroupBy(x => x.CustomerOrderId!.Value).ToDictionary(x => x.Key, x => x.OrderByDescending(y => y.CreatedAtUtc).First());
        foreach (var item in page.Items)
        {
            var full = await repository.GetAggregateAsync(item.Id, false, ct) ?? item;
            var dto = await assembler.OrderAsync(full, ct);
            if (byOrder.TryGetValue(item.Id, out var invoice))
            {
                dto = dto with { SalesInvoiceId = invoice.Id, SalesInvoiceCode = invoice.InvoiceCode, SalesInvoicePosted = invoice.Status == SalesInvoiceStatus.Posted };
                if (invoice.Status == SalesInvoiceStatus.Posted)
                {
                    var payment = await assembler.PaymentSummaryAsync(invoice, ct);
                    dto = dto with { InvoicePaidAmount = payment.PaidAmount, InvoiceOutstandingAmount = payment.OutstandingAmount };
                }
            }
            items.Add(dto);
        }
        return new PagedResult<CustomerOrderDto> { Items = items, PageNumber = r.PageNumber, PageSize = r.PageSize, TotalCount = page.TotalCount };
    }
}
