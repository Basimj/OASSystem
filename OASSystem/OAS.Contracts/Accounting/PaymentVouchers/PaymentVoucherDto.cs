using OAS.Contracts.Accounting.Enums;
namespace OAS.Contracts.Accounting.PaymentVouchers;
public sealed record PaymentVoucherDto(
    Guid Id,string VoucherNumber,DateOnly VoucherDate,
    Guid? BaseCurrencyId,string? BaseCurrencyCodeSnapshot,byte? BaseCurrencyDecimalPlacesSnapshot,decimal? BaseTotalAmount,
    PaymentVoucherStatus Status,string? Description,Guid? JournalEntryId,string? CreatedBy,DateTimeOffset CreatedAtUtc,Guid? PostedBy,DateTimeOffset? PostedAtUtc,string RowVersion,
    IReadOnlyList<PaymentVoucherLineDto> Lines)
{
    public string AllocationStatus { get; init; } = "not-applicable";
    public bool IsReversed { get; init; }
    public bool CanAllocate { get; init; }
}
