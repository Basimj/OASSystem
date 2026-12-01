using NUnit.Framework;
using OAS.Application.Accounting.PaymentAllocations;
using OAS.Contracts.Common.Pagination;

namespace OAS.Tests.Accounting.Application.Vouchers;

[TestFixture]
public sealed class VoucherAllocationListStatusTests
{
    [Test]
    public void ClassifiesEachEligibleLineIndependently()
    {
        Assert.That(VoucherAllocationListStatus.Classify([]), Is.EqualTo("not-applicable"));
        Assert.That(VoucherAllocationListStatus.Classify([(150m, 0m), (10m, 0m)]), Is.EqualTo("none"));
        Assert.That(VoucherAllocationListStatus.Classify([(150m, 150m), (10m, 0m)]), Is.EqualTo("partial"));
        Assert.That(VoucherAllocationListStatus.Classify([(150m, 149.9999m), (10m, 10m)]), Is.EqualTo("partial"));
        Assert.That(VoucherAllocationListStatus.Classify([(150m, 150m), (10m, 10m)]), Is.EqualTo("full"));
    }

    [Test]
    public async Task FiltersAcrossSourcePagesBeforePaginating()
    {
        var rows = Enumerable.Range(1, 450).ToArray();
        Task<PagedResult<int>> Load(PageRequest r) => Task.FromResult(new PagedResult<int>
        {
            Items = rows.Skip((r.PageNumber - 1) * r.PageSize).Take(r.PageSize).ToArray(),
            PageNumber = r.PageNumber, PageSize = r.PageSize, TotalCount = rows.Length
        });
        var result = await VoucherAllocationListStatus.PageAsync(new PageRequest
            { PageNumber = 2, PageSize = 20, AllocationStatus = "full" }, Load,
            x => x % 10 == 0 ? "full" : "none");
        Assert.That(result.TotalCount, Is.EqualTo(45));
        Assert.That(result.TotalPages, Is.EqualTo(3));
        Assert.That(result.Items, Is.EqualTo(Enumerable.Range(21, 20).Select(x => x * 10)));
    }
}
