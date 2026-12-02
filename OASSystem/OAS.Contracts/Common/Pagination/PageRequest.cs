namespace OAS.Contracts.Common.Pagination;

public sealed record PageRequest
{
    public const int DefaultPageSize = 20;
    public const int MaximumPageSize = 200;

    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = DefaultPageSize;
    public string? Search { get; init; }
    // Optional server-side status filter used by multiple accounting list endpoints.
    public string? Status { get; init; }
    public string? AllocationStatus { get; init; }
    public Guid? CashCurrencyId { get; init; }
    public bool? CashReceipt { get; init; }
    // Expense-specific filters. Other page specifications intentionally ignore these.
    public DateOnly? DateFrom { get; init; }
    public DateOnly? DateTo { get; init; }
    public Guid? ExpenseTypeId { get; init; }
    // Fiscal-period directory scope. Ignored by unrelated list endpoints.
    public Guid? ExchangeRateCurrencyId { get; init; }
    public Guid? FiscalYearId { get; init; }
    // Posting profile directory filters; ignored by unrelated specifications.
    public string? PostingModule { get; init; }
    public string? PostingDocumentType { get; init; }
    public int? PaymentMethod { get; init; }
    // Voucher directory line filters (receipt-prefixed names retained for wire compatibility).
    public int? ReceiptPartyType { get; init; }
    public string? ReceiptPartySearch { get; init; }
    public string? ReceiptCurrencyCode { get; init; }
    public string? ReceiptAllocationStatus { get; init; }
    public string? SortBy { get; init; }
    public SortDirection SortDirection { get; init; } = SortDirection.Ascending;

    public PageRequest Normalize() => this with
    {
        PageNumber = Math.Max(1, PageNumber),
        PageSize = Math.Clamp(PageSize, 1, MaximumPageSize),
        Search = string.IsNullOrWhiteSpace(Search) ? null : Search.Trim(),
        Status = string.IsNullOrWhiteSpace(Status) ? null : Status.Trim().ToLowerInvariant(),
        AllocationStatus = string.IsNullOrWhiteSpace(AllocationStatus) ? null : AllocationStatus.Trim().ToLowerInvariant(),
        PostingModule = string.IsNullOrWhiteSpace(PostingModule) ? null : PostingModule.Trim(),
        PostingDocumentType = string.IsNullOrWhiteSpace(PostingDocumentType) ? null : PostingDocumentType.Trim(),
        ReceiptAllocationStatus = string.IsNullOrWhiteSpace(ReceiptAllocationStatus) ? null : ReceiptAllocationStatus.Trim().ToLowerInvariant(),
        SortBy = string.IsNullOrWhiteSpace(SortBy) ? null : SortBy.Trim()
    };
}
