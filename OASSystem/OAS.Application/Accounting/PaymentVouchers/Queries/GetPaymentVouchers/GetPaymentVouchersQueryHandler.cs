using MediatR;
using OAS.Application.Accounting.PaymentAllocations;
using OAS.Domain.Accounting.Enums;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Accounting.PaymentVouchers.Mapping;
using OAS.Application.Accounting.PaymentVouchers.Specifications;
using OAS.Contracts.Accounting.PaymentVouchers;
using OAS.Contracts.Common.Pagination;
using OAS.Domain.Accounting.Entities;

namespace OAS.Application.Accounting.PaymentVouchers.Queries.GetPaymentVouchers;

public sealed class GetPaymentVouchersQueryHandler(
    IReadRepository<PaymentVoucher, Guid> repository,
    IReadRepository<PaymentVoucherLine, Guid> lineRepository,
    PaymentVoucherMapper mapper,
    IReadRepository<PaymentAllocation, Guid> allocationRepository,
    IReadRepository<JournalEntry, Guid> journalRepository)
    : IRequestHandler<GetPaymentVouchersQuery, PagedResult<PaymentVoucherDto>>
{
    private static readonly PaymentVoucherPageSpecification SpecificationFactory = new();

    public async Task<PagedResult<PaymentVoucherDto>> Handle(
        GetPaymentVouchersQuery request,
        CancellationToken cancellationToken)
    {
        return await VoucherAllocationListStatus.PageAsync(request.Request.Normalize(),
            pageRequest => LoadPageAsync(pageRequest, cancellationToken), x => x.AllocationStatus);
    }

    private async Task<PagedResult<PaymentVoucherDto>> LoadPageAsync(PageRequest normalized, CancellationToken cancellationToken)
    {
        var spec = SpecificationFactory.CreatePageSpecification(normalized);
        var page = await repository.GetPageAsync(spec, cancellationToken);

        // The generic paged repository does NOT load the Lines navigation.
        // Load the lines only for the voucher IDs on this page, not all vouchers.
        // Otherwise the list silently shows "جهة أخرى" and no currencies/amounts.
        var voucherIds = page.Items.Select(x => x.Id).ToArray();
        IReadOnlyList<PaymentVoucherLine> lines = voucherIds.Length == 0
            ? Array.Empty<PaymentVoucherLine>()
            : await lineRepository.ListAsync(
                new Specification<PaymentVoucherLine>()
                    .Where(x => voucherIds.Contains(x.PaymentVoucherId)),
                cancellationToken);
        var linesByVoucher = lines.ToLookup(x => x.PaymentVoucherId);

        var eligible = lines.Where(x => x.PartyType == SettlementPartyType.Supplier && x.SupplierId.HasValue && x.SupplierId != Guid.Empty && x.CurrencyId.HasValue && x.ExchangeRate > 0m && x.Amount > 0m).ToLookup(x => x.PaymentVoucherId);
        var applied = await VoucherAllocationListStatus.AppliedAsync(allocationRepository,
            PaymentSourceType.PaymentVoucher, eligible.SelectMany(x => x).Select(x => x.Id), cancellationToken);
        var journalStates = await VoucherAllocationListStatus.JournalStatesAsync(journalRepository,
            page.Items.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value), cancellationToken);

        return new PagedResult<PaymentVoucherDto>
        {
            Items = page.Items.Select(v =>
            {
                var reversed = v.JournalEntryId is Guid id && journalStates.GetValueOrDefault(id);
                var canAllocate = v.Status == PaymentVoucherStatus.Posted && v.JournalEntryId is Guid journalId &&
                    journalStates.ContainsKey(journalId) && !reversed && eligible[v.Id].Any();
                return mapper.ToRead(v, linesByVoucher[v.Id]) with
                {
                    IsReversed = reversed,
                    CanAllocate = canAllocate,
                    AllocationStatus = canAllocate ? VoucherAllocationListStatus.Classify(
                        eligible[v.Id].Select(l => (l.Amount, applied.GetValueOrDefault(l.Id)))) : "not-applicable"
                };
            }).ToArray(),
            PageNumber = normalized.PageNumber,
            PageSize = normalized.PageSize,
            TotalCount = page.TotalCount
        };
    }
}
