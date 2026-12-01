using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;
using OAS.Contracts.Common.Pagination;

namespace OAS.Application.Accounting.PaymentAllocations;

public static class VoucherAllocationListStatus
{
    // Compare each eligible source line in its own currency; never add unlike currencies.
    public static string Classify(IEnumerable<(decimal Amount, decimal Applied)> lines)
    {
        var eligible = lines.Where(x => x.Amount > 0m).ToArray();
        if (eligible.Length == 0) return "not-applicable";
        if (eligible.All(x => x.Applied >= x.Amount)) return "full";
        return eligible.Any(x => x.Applied > 0m) ? "partial" : "none";
    }

    public static async Task<Dictionary<Guid, decimal>> AppliedAsync(
        IReadRepository<PaymentAllocation, Guid> repository, PaymentSourceType sourceType,
        IEnumerable<Guid> ids, CancellationToken ct)
    {
        var result = new Dictionary<Guid, decimal>();
        foreach (var chunk in ids.Distinct().Chunk(500))
        {
            var rows = await repository.ListAsync(new Specification<PaymentAllocation>().Where(x =>
                x.PaymentSourceType == sourceType && x.ReversedAtUtc == null && chunk.Contains(x.PaymentSourceId)), ct);
            foreach (var group in rows.GroupBy(x => x.PaymentSourceId))
                result[group.Key] = group.Sum(x => x.AllocatedAmount);
        }
        return result;
    }

    public static async Task<Dictionary<Guid, bool>> JournalStatesAsync(
        IReadRepository<JournalEntry, Guid> repository, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var result = new Dictionary<Guid, bool>();
        foreach (var chunk in ids.Distinct().Chunk(500))
        {
            var rows = await repository.ListAsync(new Specification<JournalEntry>().Where(x => chunk.Contains(x.Id)), ct);
            foreach (var row in rows) result[row.Id] = row.ReversedJournalId.HasValue;
        }
        return result;
    }

    // With no allocation filter, enrich only the requested page. With a filter, scan
    // matching vouchers in bounded batches on the server and paginate AFTER classification.
    public static async Task<PagedResult<T>> PageAsync<T>(PageRequest request,
        Func<PageRequest, Task<PagedResult<T>>> load, Func<T, string> status)
    {
        if (request.AllocationStatus is not ("full" or "partial" or "none")) return await load(request);
        if (request.Status is "draft" or "approved" or "cancelled")
            return new PagedResult<T> { PageNumber = request.PageNumber, PageSize = request.PageSize };
        var items = new List<T>();
        long count = 0;
        long skip = (request.PageNumber - 1L) * request.PageSize;
        for (var number = 1; ; number++)
        {
            var page = await load(request with { PageNumber = number, PageSize = PageRequest.MaximumPageSize, AllocationStatus = null, Status = "posted" });
            foreach (var item in page.Items.Where(x => status(x) == request.AllocationStatus))
            {
                if (count >= skip && items.Count < request.PageSize) items.Add(item);
                count++;
            }
            if (!page.HasNextPage || page.Items.Count == 0) break;
        }
        return new PagedResult<T> { Items = items, TotalCount = count, PageNumber = request.PageNumber, PageSize = request.PageSize };
    }
}
