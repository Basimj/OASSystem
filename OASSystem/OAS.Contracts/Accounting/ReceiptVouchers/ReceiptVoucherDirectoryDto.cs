using OAS.Contracts.Common.Pagination;
namespace OAS.Contracts.Accounting.ReceiptVouchers;

public sealed record ReceiptVoucherDirectoryAmounts(Guid VoucherId, decimal? AllocatedBase,
    decimal? UnallocatedBase, bool IsReversed, bool HasPostedJournal, string? AllocationStatus = null);
public sealed record ReceiptVoucherCurrencyBalance(string Currency, decimal Amount, byte DecimalPlaces);
public sealed record ReceiptVoucherDirectorySummary(long Draft, long Approved, long Posted,
    IReadOnlyList<ReceiptVoucherCurrencyBalance> Unallocated, long UnknownBalances);
public sealed record ReceiptVoucherDirectoryDto(PagedResult<ReceiptVoucherDto> Page,
    IReadOnlyList<ReceiptVoucherDirectoryAmounts> Amounts, ReceiptVoucherDirectorySummary? Summary);
