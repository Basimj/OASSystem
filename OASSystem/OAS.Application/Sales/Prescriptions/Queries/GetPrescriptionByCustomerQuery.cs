using MediatR;
using OAS.Application.Abstractions.Messaging;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Sales.Abstractions;
using OAS.Application.Sales.Authorization;
using OAS.Application.Sales.Services;
using OAS.Contracts.Sales.Prescriptions;
using OAS.Domain.Sales.Entities;

namespace OAS.Application.Sales.Prescriptions.Queries;

public sealed record GetPrescriptionByCustomerQuery(Guid CustomerId) : IQuery<PrescriptionDto?>, IAuthorizedRequest
{
    public IReadOnlyCollection<string> RequiredPermissions { get; } = [SalesPermissions.Prescriptions.View];
}

public sealed class GetPrescriptionByCustomerQueryHandler(IPrescriptionAggregateRepository repository, SalesDtoAssembler assembler)
    : IRequestHandler<GetPrescriptionByCustomerQuery, PrescriptionDto?>
{
    public async Task<PrescriptionDto?> Handle(GetPrescriptionByCustomerQuery request, CancellationToken ct)
    {
        var rows = await repository.ListAsync(new Specification<Prescription>().Where(x => x.CustomerId == request.CustomerId), ct);
        var row = rows.SingleOrDefault();
        if (row is null) return null;
        var full = await repository.GetAggregateAsync(row.Id, false, ct);
        return full is null ? null : await assembler.PrescriptionAsync(full, ct);
    }
}
