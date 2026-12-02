using OAS.Contracts.Common.Pagination;
namespace OAS.Contracts.Accounting.PaymentVouchers;

public sealed record PaymentVoucherDirectoryAmounts(Guid VoucherId, decimal? AllocatedBase,
    decimal? UnallocatedBase, bool IsReversed, bool HasPostedJournal, string? AllocationStatus = null);
public sealed record PaymentVoucherCurrencyBalance(string Currency, decimal Amount, byte DecimalPlaces);
public sealed record PaymentVoucherDirectorySummary(long Draft, long Approved, long Posted,
    IReadOnlyList<PaymentVoucherCurrencyBalance> Unallocated, long UnknownBalances);
public sealed record PaymentVoucherDirectoryDto(PagedResult<PaymentVoucherDto> Page,
    IReadOnlyList<PaymentVoucherDirectoryAmounts> Amounts, PaymentVoucherDirectorySummary? Summary);
