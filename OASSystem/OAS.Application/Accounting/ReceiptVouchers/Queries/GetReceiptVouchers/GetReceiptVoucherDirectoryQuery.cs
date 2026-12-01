using MediatR;
using OAS.Application.Abstractions.Messaging;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Accounting.Authorization;
using OAS.Application.Accounting.ReceiptVouchers.Specifications;
using OAS.Contracts.Accounting.ReceiptVouchers;
using OAS.Contracts.Common.Pagination;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;

namespace OAS.Application.Accounting.ReceiptVouchers.Queries.GetReceiptVouchers;

public sealed record GetReceiptVoucherDirectoryQuery(PageRequest Request, bool IncludeSummary = true)
    : IQuery<ReceiptVoucherDirectoryDto>, IAuthorizedRequest
{
    public IReadOnlyCollection<string> RequiredPermissions { get; } = [AccountingPermissions.ReceiptVouchers.View];
}

public sealed class GetReceiptVoucherDirectoryQueryHandler(ISender sender,
    IReadRepository<ReceiptVoucher, Guid> vouchers,
    IReadRepository<PaymentAllocation, Guid> allocations,
    IReadRepository<JournalEntry, Guid> journals)
    : IRequestHandler<GetReceiptVoucherDirectoryQuery, ReceiptVoucherDirectoryDto>
{
    private static readonly ReceiptVoucherPageSpecification Factory = new();

    public async Task<ReceiptVoucherDirectoryDto> Handle(GetReceiptVoucherDirectoryQuery request, CancellationToken ct)
    {
        var filter = request.Request.Normalize();
        var page = await sender.Send(new GetReceiptVouchersQuery(filter), ct);
        var amounts = await ReadAmounts(page.Items, ct);
        if (!request.IncludeSummary) return new(page, amounts, null);

        bool Matches(string status) => filter.Status is null || filter.Status == status;
        async Task<long> Count(string status) => Matches(status)
            ? await vouchers.CountAsync(Factory.CreatePageSpecification(filter with { Status = status }), ct) : 0;
        var draft = await Count("draft");
        var approved = await Count("approved");
        long posted = 0, unknown = 0;
        var totals = new Dictionary<string, (decimal Amount, byte Digits)>(StringComparer.OrdinalIgnoreCase);
        // Bounded batches, deterministic ordering, and no aggregation of different base currencies.
        if (Matches("posted"))
        {
            for (var n = 1; ; n++)
            {
                var batch = await sender.Send(new GetReceiptVouchersQuery(filter with
                {
                    Status = "posted", PageNumber = n, PageSize = PageRequest.MaximumPageSize,
                    SortBy = "VoucherDate", SortDirection = SortDirection.Descending
                }), ct);
                var balances = (await ReadAmounts(batch.Items, ct)).ToDictionary(a => a.VoucherId);
                foreach (var row in batch.Items)
                {
                    var a = balances[row.Id];
                    if (a.IsReversed) continue;
                    if (a.HasPostedJournal) posted++;
                    if (a.UnallocatedBase is not decimal amount || string.IsNullOrWhiteSpace(row.BaseCurrencyCodeSnapshot))
                    { unknown++; continue; }
                    var code = row.BaseCurrencyCodeSnapshot;
                    var previous = totals.GetValueOrDefault(code);
                    totals[code] = (previous.Amount + amount, (byte)Math.Max((int)previous.Digits, (int)(row.BaseCurrencyDecimalPlacesSnapshot ?? 2)));
                }
                if (!batch.HasNextPage) break;
            }
        }
        return new(page, amounts, new(draft, approved, posted,
            totals.OrderBy(x => x.Key).Select(x => new ReceiptVoucherCurrencyBalance(x.Key, x.Value.Amount, x.Value.Digits)).ToArray(), unknown));
    }

    private async Task<IReadOnlyList<ReceiptVoucherDirectoryAmounts>> ReadAmounts(IReadOnlyList<ReceiptVoucherDto> rows, CancellationToken ct)
    {
        var posted = rows.Where(v => v.Status == OAS.Contracts.Accounting.Enums.ReceiptVoucherStatus.Posted).ToArray();
        if (posted.Length == 0) return [];
        var voucherIds = posted.Select(v => v.Id).ToArray();
        var lineIds = posted.SelectMany(v => v.Lines).Select(l => l.Id).ToArray();
        var journalIds = posted.Where(v => v.JournalEntryId.HasValue).Select(v => v.JournalEntryId!.Value).ToArray();
        var journalRows = await journals.ListAsync(new Specification<JournalEntry>().Where(j => journalIds.Contains(j.Id)), ct);
        var journalById = journalRows.ToDictionary(j => j.Id);
        var reversalIds = journalRows.Where(j => j.ReversedJournalId.HasValue).Select(j => j.ReversedJournalId!.Value).Distinct().ToArray();
        var reversals = reversalIds.Length == 0 ? Array.Empty<JournalEntry>() :
            (await journals.ListAsync(new Specification<JournalEntry>().Where(j => reversalIds.Contains(j.Id)), ct)).ToArray();
        var reversalById = reversals.ToDictionary(j => j.Id);
        var active = await allocations.ListAsync(new Specification<PaymentAllocation>().Where(a =>
            a.ReversedAtUtc == null && ((a.ReceiptVoucherLineId.HasValue && lineIds.Contains(a.ReceiptVoucherLineId.Value)) ||
            (a.PaymentSourceType == PaymentSourceType.ReceiptVoucher && (voucherIds.Contains(a.PaymentSourceId) || lineIds.Contains(a.PaymentSourceId))))), ct);
        var byLine = active.ToLookup(a => a.ReceiptVoucherLineId ?? a.PaymentSourceId);
        var result = new List<ReceiptVoucherDirectoryAmounts>();
        foreach (var row in posted)
        {
            var journal = row.JournalEntryId is Guid jid ? journalById.GetValueOrDefault(jid) : null;
            var validJournal = journal is not null && journal.Status == JournalEntryStatus.Posted &&
                journal.SourceDocumentId == row.Id && journal.SourceDocumentType == "ReceiptVoucher";
            if (journal?.ReversedJournalId is Guid reversalId)
            {
                var reversal = reversalById.GetValueOrDefault(reversalId);
                var reversed = validJournal && reversal?.Status == JournalEntryStatus.Posted &&
                    reversal.SourceDocumentId == row.Id && reversal.SourceDocumentType == "ReceiptVoucherReversal";
                result.Add(new(row.Id, null, null, reversed, validJournal));
                continue;
            }
            var linked = row.Lines.SelectMany(l => byLine[l.Id]).Concat(byLine[row.Id]).DistinctBy(a => a.Id).ToArray();
            if (!validJournal || row.BaseTotalAmount is not decimal total ||
                string.IsNullOrWhiteSpace(row.BaseCurrencyCodeSnapshot) || row.Lines.Count == 0 || linked.Any(a => !a.BaseAllocatedAmount.HasValue))
            { result.Add(new(row.Id, null, null, false, validJournal)); continue; }
            var allocated = linked.Sum(a => a.BaseAllocatedAmount!.Value);
            // Do not conceal invalid historical over-allocation with a zero clamp.
            result.Add(new(row.Id, allocated, total - allocated, false, true));
        }
        return result;
    }
}
