using MediatR;
using OAS.Application.Accounting.PaymentAllocations;
using OAS.Domain.Accounting.Enums;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Accounting.ReceiptVouchers.Mapping;
using OAS.Application.Accounting.ReceiptVouchers.Specifications;
using OAS.Contracts.Accounting.ReceiptVouchers;
using OAS.Contracts.Common.Pagination;
using OAS.Domain.Accounting.Entities;

namespace OAS.Application.Accounting.ReceiptVouchers.Queries.GetReceiptVouchers;

public sealed class GetReceiptVouchersQueryHandler(
    IReadRepository<ReceiptVoucher, Guid> repository,
    IReadRepository<ReceiptVoucherLine, Guid> lineRepository,
    ReceiptVoucherMapper mapper,
    IReadRepository<PaymentAllocation, Guid> allocationRepository,
    IReadRepository<JournalEntry, Guid> journalRepository)
    : IRequestHandler<GetReceiptVouchersQuery, PagedResult<ReceiptVoucherDto>>
{
    private static readonly ReceiptVoucherPageSpecification SpecificationFactory = new();

    public async Task<PagedResult<ReceiptVoucherDto>> Handle(
        GetReceiptVouchersQuery request,
        CancellationToken cancellationToken)
    {
        return await VoucherAllocationListStatus.PageAsync(request.Request.Normalize(),
            pageRequest => LoadPageAsync(pageRequest, cancellationToken), x => x.AllocationStatus);
    }

    private async Task<PagedResult<ReceiptVoucherDto>> LoadPageAsync(PageRequest normalized, CancellationToken cancellationToken)
    {
        var spec = SpecificationFactory.CreatePageSpecification(normalized);
        var page = await repository.GetPageAsync(spec, cancellationToken);

        // The generic paged repository does NOT load the Lines navigation.
        // Load the lines only for the voucher IDs on this page, not all vouchers.
        // Otherwise the list silently shows "جهة أخرى" and no currencies/amounts.
        var voucherIds = page.Items.Select(x => x.Id).ToArray();
        IReadOnlyList<ReceiptVoucherLine> lines = voucherIds.Length == 0
            ? Array.Empty<ReceiptVoucherLine>()
            : await lineRepository.ListAsync(
                new Specification<ReceiptVoucherLine>()
                    .Where(x => voucherIds.Contains(x.ReceiptVoucherId)),
                cancellationToken);
        var linesByVoucher = lines.ToLookup(x => x.ReceiptVoucherId);

        var eligible = lines.Where(x => x.PartyType == SettlementPartyType.Customer && x.CustomerId.HasValue && x.CustomerId != Guid.Empty && x.CurrencyId.HasValue && x.ExchangeRate > 0m && x.Amount > 0m).ToLookup(x => x.ReceiptVoucherId);
        var applied = await VoucherAllocationListStatus.AppliedAsync(allocationRepository,
            PaymentSourceType.ReceiptVoucher, eligible.SelectMany(x => x).Select(x => x.Id), cancellationToken);
        var journalStates = await VoucherAllocationListStatus.JournalStatesAsync(journalRepository,
            page.Items.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value), cancellationToken);

        return new PagedResult<ReceiptVoucherDto>
        {
            Items = page.Items.Select(v =>
            {
                var reversed = v.JournalEntryId is Guid id && journalStates.GetValueOrDefault(id);
                var canAllocate = v.Status == ReceiptVoucherStatus.Posted && v.JournalEntryId is Guid journalId &&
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
