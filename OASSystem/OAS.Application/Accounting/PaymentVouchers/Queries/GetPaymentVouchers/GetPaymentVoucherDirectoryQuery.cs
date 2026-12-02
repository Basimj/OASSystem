using MediatR;
using OAS.Application.Abstractions.Messaging;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Accounting.Authorization;
using OAS.Application.Accounting.PaymentVouchers.Specifications;
using OAS.Contracts.Accounting.PaymentVouchers;
using OAS.Contracts.Common.Pagination;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;
using ContractPartyType = OAS.Contracts.Accounting.Enums.SettlementPartyType;

namespace OAS.Application.Accounting.PaymentVouchers.Queries.GetPaymentVouchers;

public sealed record GetPaymentVoucherDirectoryQuery(PageRequest Request, bool IncludeSummary = true)
    : IQuery<PaymentVoucherDirectoryDto>, IAuthorizedRequest
{
    public IReadOnlyCollection<string> RequiredPermissions { get; } = [AccountingPermissions.PaymentVouchers.View];
}

public sealed class GetPaymentVoucherDirectoryQueryHandler(ISender sender,
    IReadRepository<PaymentVoucher, Guid> vouchers,
    IReadRepository<PaymentAllocation, Guid> allocations,
    IReadRepository<JournalEntry, Guid> journals)
    : IRequestHandler<GetPaymentVoucherDirectoryQuery, PaymentVoucherDirectoryDto>
{
    private static readonly PaymentVoucherPageSpecification Factory = new();

    public async Task<PaymentVoucherDirectoryDto> Handle(GetPaymentVoucherDirectoryQuery request, CancellationToken ct)
    {
        var filter = (request.Request with { AllocationStatus = null }).Normalize();
        if (filter.ReceiptAllocationStatus is "full" or "partial" or "none")
            return await ReadFilteredAsync(filter, request.IncludeSummary, ct);
        var page = await sender.Send(new GetPaymentVouchersQuery(filter), ct);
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
                var batch = await sender.Send(new GetPaymentVouchersQuery(filter with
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
                    if (row.Lines.Count > 0 && row.Lines.All(l => l.PartyType is ContractPartyType.Customer or ContractPartyType.Employee or ContractPartyType.Other)) continue;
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
            totals.OrderBy(x => x.Key).Select(x => new PaymentVoucherCurrencyBalance(x.Key, x.Value.Amount, x.Value.Digits)).ToArray(), unknown));
    }

    // Allocation state is derived from active allocations and verified posted journals.
    // Scan bounded source pages, count matching records, and retain only the requested page.
    private async Task<PaymentVoucherDirectoryDto> ReadFilteredAsync(PageRequest filter, bool includeSummary, CancellationToken ct)
    {
        var rows = new List<PaymentVoucherDto>();
        var amounts = new List<PaymentVoucherDirectoryAmounts>();
        long count = 0;
        var totals = new Dictionary<string, (decimal Amount, byte Digits)>(StringComparer.OrdinalIgnoreCase);
        var skip = ((long)filter.PageNumber - 1) * filter.PageSize;
        if (filter.Status is null or "posted")
        {
            for (var n = 1; ; n++)
            {
                var batch = await sender.Send(new GetPaymentVouchersQuery(filter with
                {
                    Status = "posted", ReceiptAllocationStatus = null, PageNumber = n,
                    PageSize = PageRequest.MaximumPageSize
                }), ct);
                var balances = (await ReadAmounts(batch.Items, ct)).ToDictionary(a => a.VoucherId);
                foreach (var row in batch.Items)
                {
                    if (!balances.TryGetValue(row.Id, out var a) || a.IsReversed || !a.HasPostedJournal ||
                        a.UnallocatedBase is not decimal remaining || a.AllocationStatus != filter.ReceiptAllocationStatus) continue;
                    if (count >= skip && rows.Count < filter.PageSize) { rows.Add(row); amounts.Add(a); }
                    count++;
                    if (includeSummary && !string.IsNullOrWhiteSpace(row.BaseCurrencyCodeSnapshot))
                    {
                        var currency = row.BaseCurrencyCodeSnapshot;
                        var previous = totals.GetValueOrDefault(currency);
                        totals[currency] = (previous.Amount + (a.AllocationStatus == "full" ? 0m : remaining), (byte)Math.Max((int)previous.Digits, (int)(row.BaseCurrencyDecimalPlacesSnapshot ?? 2)));
                    }
                }
                if (!batch.HasNextPage) break;
            }
        }
        var page = new PagedResult<PaymentVoucherDto> { Items = rows, TotalCount = count, PageNumber = filter.PageNumber, PageSize = filter.PageSize };
        return new(page, amounts, includeSummary ? new PaymentVoucherDirectorySummary(0, 0, count,
            totals.OrderBy(x => x.Key).Select(x => new PaymentVoucherCurrencyBalance(x.Key, x.Value.Amount, x.Value.Digits)).ToArray(), 0) : null);
    }

    private async Task<IReadOnlyList<PaymentVoucherDirectoryAmounts>> ReadAmounts(IReadOnlyList<PaymentVoucherDto> rows, CancellationToken ct)
    {
        var posted = rows.Where(v => v.Status == OAS.Contracts.Accounting.Enums.PaymentVoucherStatus.Posted).ToArray();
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
            a.ReversedAtUtc == null && a.TargetDocumentType == AllocationTargetDocumentType.PurchaseInvoice && ((a.PaymentVoucherLineId.HasValue && lineIds.Contains(a.PaymentVoucherLineId.Value)) ||
            (a.PaymentSourceType == PaymentSourceType.PaymentVoucher && (voucherIds.Contains(a.PaymentSourceId) || lineIds.Contains(a.PaymentSourceId))))), ct);
        var byLine = active.ToLookup(a => a.PaymentVoucherLineId ?? a.PaymentSourceId);
        var result = new List<PaymentVoucherDirectoryAmounts>();
        foreach (var row in posted)
        {
            var journal = row.JournalEntryId is Guid jid ? journalById.GetValueOrDefault(jid) : null;
            var validJournal = journal is not null && journal.Status == JournalEntryStatus.Posted &&
                journal.SourceDocumentId == row.Id && journal.SourceDocumentType == "PaymentVoucher";
            if (journal?.ReversedJournalId is Guid reversalId)
            {
                var reversal = reversalById.GetValueOrDefault(reversalId);
                var reversed = validJournal && reversal?.Status == JournalEntryStatus.Posted &&
                    reversal.SourceDocumentId == row.Id && reversal.SourceDocumentType == "PaymentVoucherReversal";
                result.Add(new(row.Id, null, null, reversed, validJournal));
                continue;
            }
            var supplierLines = row.Lines.Where(l => l.PartyType == ContractPartyType.Supplier).ToArray();
            if (row.Lines.Count > 0 && row.Lines.All(l => l.PartyType is ContractPartyType.Customer or ContractPartyType.Employee or ContractPartyType.Other))
            { result.Add(new(row.Id, null, null, false, validJournal, "not-applicable")); continue; }
            var legacy = byLine[row.Id].ToArray();
            var mixed = supplierLines.Length != row.Lines.Count;
            // Legacy allocations without line linkage cannot be attributed safely on a mixed payment.
            var linked = supplierLines.SelectMany(l => byLine[l.Id]).Concat(legacy).DistinctBy(a => a.Id).ToArray();
            decimal? total = mixed
                ? (supplierLines.All(l => l.BaseAmount.HasValue) ? supplierLines.Sum(l => l.BaseAmount!.Value) : (decimal?)null)
                : row.BaseTotalAmount;
            if (!validJournal || total is not decimal supplierTotal || supplierLines.Length == 0 || row.Lines.Any(l => !l.PartyType.HasValue) ||
                string.IsNullOrWhiteSpace(row.BaseCurrencyCodeSnapshot) || (mixed && legacy.Length != 0) ||
                supplierLines.Any(l => !l.SupplierId.HasValue || l.SupplierId == Guid.Empty || !l.CurrencyId.HasValue || l.ExchangeRate is not > 0m || l.Amount <= 0m) ||
                linked.Any(a => !a.BaseAllocatedAmount.HasValue))
            { result.Add(new(row.Id, null, null, false, validJournal)); continue; }
            var allocated = linked.Sum(a => a.BaseAllocatedAmount!.Value);
            var state = ClassifyAllocationState(supplierLines, linked, allocated, supplierTotal);
            if (state is null || (state != "full" && allocated > supplierTotal))
            { result.Add(new(row.Id, null, null, false, validJournal)); continue; }
            result.Add(new(row.Id, allocated, state == "full" ? 0m : supplierTotal - allocated, false, true, state));
        }
        return result;
    }

    // Classify modern documents in the original currencies of each payment line.
    // Comparing only base amounts can misclassify fully allocated lines because
    // each separate allocation is rounded independently during posting.
    private static string? ClassifyAllocationState(IReadOnlyList<PaymentVoucherLineDto> supplierLines,
        IReadOnlyList<PaymentAllocation> active, decimal allocatedBase, decimal totalBase)
    {
        if (totalBase <= 0m || allocatedBase < 0m || active.Any(a => a.AllocatedAmount <= 0m)) return null;
        var lineIds = supplierLines.Select(l => l.Id).ToHashSet();
        if (active.Any(a => !lineIds.Contains(a.PaymentVoucherLineId ?? a.PaymentSourceId)))
        {
            // Historical voucher-level allocations have no line linkage.
            return allocatedBase > totalBase ? null : allocatedBase == 0m ? "none" : allocatedBase == totalBase ? "full" : "partial";
        }
        var allocatedByLine = active.GroupBy(a => a.PaymentVoucherLineId ?? a.PaymentSourceId)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.AllocatedAmount));
        if (supplierLines.Any(l => l.Amount <= 0m || allocatedByLine.GetValueOrDefault(l.Id) > l.Amount)) return null;
        if (active.Count == 0) return "none";
        return supplierLines.All(l => allocatedByLine.GetValueOrDefault(l.Id) == l.Amount) ? "full" : "partial";
    }

}
