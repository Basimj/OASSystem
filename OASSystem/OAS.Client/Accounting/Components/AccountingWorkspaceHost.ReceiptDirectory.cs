using Microsoft.JSInterop;
using OAS.Client.Accounting.Common;
using OAS.Client.Accounting.Workspace;
using OAS.Client.Services.Http;
using OAS.Contracts.Accounting.ReceiptVouchers;
using OAS.Contracts.Accounting.Enums;
using OAS.Contracts.Common.Pagination;

namespace OAS.Client.Accounting.Components;

public partial class AccountingWorkspaceHost
{
    private PageRequest _receiptDirectoryFilter = new() { PageSize = 10 };
    private ReceiptVoucherDirectorySummary? _receiptDirectorySummary;
    private IReadOnlyDictionary<Guid, ReceiptVoucherDirectoryAmounts> _receiptDirectoryAmounts = new Dictionary<Guid, ReceiptVoucherDirectoryAmounts>();
    private bool _receiptDirectoryBusy;
    private bool _receiptDirectoryFailed;
    private PaymentAllocationEditor.FormModel? _receiptRowAllocation;
    private PaymentAllocationEditor? _receiptRowAllocationEditor;
    private bool _receiptRowAllocationChanged;
    private bool _receiptFiltersOpen;
    private bool ReceiptDirectoryIsBusy => _receiptDirectoryBusy || _isLoading;

    private void ToggleReceiptFilters() => _receiptFiltersOpen = !_receiptFiltersOpen;

    private Task SetReceiptSearchText(string? value)
    {
        _searchByEntity[AccountingEntityType.ReceiptVouchers] = value ?? string.Empty;
        return Task.CompletedTask;
    }

    private Task SearchReceiptDirectoryAsync(string? value) =>
        ApplyReceiptDirectoryFiltersAsync(_receiptDirectoryFilter with { Search = value });

    private Task ApplyReceiptAdvancedFiltersAsync(PageRequest filter) =>
        ApplyReceiptDirectoryFiltersAsync(filter with { Search = CurrentSearch });

    private Task RefreshReceiptDirectoryAsync() =>
        string.Equals(CurrentSearch.Trim(), _receiptDirectoryFilter.Search ?? string.Empty, StringComparison.Ordinal)
            ? RefreshActiveAsync()
            : SearchReceiptDirectoryAsync(CurrentSearch);

    private async Task PrintReceiptDirectoryListAsync() => await ReceiptDirectoryJs.InvokeVoidAsync("print");

    private PageRequest ReceiptDirectoryRequest => _receiptDirectoryFilter with
    {
        PageNumber = GetPage(AccountingEntityType.ReceiptVouchers),
        SortBy = "VoucherDate", SortDirection = SortDirection.Descending
    };

    private async Task LoadReceiptDirectoryAsync()
    {
        _receiptDirectoryBusy = true;
        _receiptDirectoryFailed = false;
        try
        {
            var request = ReceiptDirectoryRequest;
            var directory = await AccountingService.GetReceiptVoucherDirectoryAsync(request);
            if (request.PageNumber > Math.Max(1, directory.Page.TotalPages))
            {
                _pageByEntity[AccountingEntityType.ReceiptVouchers] = Math.Max(1, directory.Page.TotalPages);
                directory = await AccountingService.GetReceiptVoucherDirectoryAsync(ReceiptDirectoryRequest);
            }
            _receiptsPage = directory.Page;
            _receiptDirectorySummary = directory.Summary;
            _receiptDirectoryAmounts = directory.Amounts.ToDictionary(a => a.VoucherId);
            RememberPaymentSourceLookups(_receiptsPage.Items);
        }
        catch (ApiClientException ex) { _receiptDirectoryFailed = true; ShowAccountingError(ex.Error); }
        catch (Exception) { _receiptDirectoryFailed = true; ApiFeedback.ShowUnexpected(); }
        finally { _receiptDirectoryBusy = false; }
    }

    private async Task ApplyReceiptDirectoryFiltersAsync(PageRequest filter)
    {
        if (_receiptDirectoryBusy) return;
        _receiptDirectoryFilter = (filter with { ReceiptPartySearch = null }).Normalize();
        _searchByEntity[AccountingEntityType.ReceiptVouchers] = _receiptDirectoryFilter.Search ?? string.Empty;
        _pageByEntity[AccountingEntityType.ReceiptVouchers] = 1;
        await LoadEntityListAsync(AccountingEntityType.ReceiptVouchers);
    }

    private async Task GoToReceiptDirectoryPageAsync(int page)
    {
        if (_receiptDirectoryBusy || page < 1 || page > Math.Max(1, _receiptsPage.TotalPages)) return;
        _pageByEntity[AccountingEntityType.ReceiptVouchers] = page;
        await LoadEntityListAsync(AccountingEntityType.ReceiptVouchers);
    }

    private Task ChangeReceiptDirectoryPageSizeAsync(int size) =>
        ApplyReceiptDirectoryFiltersAsync(_receiptDirectoryFilter with { PageSize = size });

    private string ReceiptDirectoryParty(ReceiptVoucherDto voucher) =>
        VoucherPartyText(voucher.Lines.Select(l => (l.PartyType, l.CustomerId, l.SupplierId,
            l.EmployeeId, l.PartyNameSnapshot, l.CounterpartyAccountId)));

    private async Task PrintReceiptDirectoryVoucherAsync(Guid id)
    {
        await OpenCurrentRecordAsync(id);
        if (Workspace.ActiveTab?.EntityId == id && CanPrintActive) await PrintActiveVoucherAsync();
    }

    private Task OpenReceiptRowAllocationAsync(Guid id)
    {
        var voucher = _receiptsPage.Items.FirstOrDefault(v => v.Id == id);
        if (voucher is null || voucher.Status != ReceiptVoucherStatus.Posted ||
            !_receiptDirectoryAmounts.TryGetValue(id, out var amount) || amount.IsReversed || !amount.HasPostedJournal ||
            !voucher.CanAllocate) return Task.CompletedTask;
        _receiptRowAllocationChanged = false;
        _receiptRowAllocation = new() { InitialVoucherId = id, PaymentSourceType = PaymentSourceType.ReceiptVoucher, TargetDocumentType = AllocationTargetDocumentType.SalesInvoice };
        return Task.CompletedTask;
    }

    private void MarkReceiptRowAllocationChanged() => _receiptRowAllocationChanged = true;

    private async Task CloseReceiptRowAllocation()
    {
        if (_receiptRowAllocation is null) return;
        if (_receiptRowAllocationEditor?.HasUnfinishedWork == true) { Snackbar.Warning("احفظ التخصيصات المحددة أو ألغها قبل إغلاق النافذة."); return; }
        var refresh = _receiptRowAllocationChanged;
        _receiptRowAllocationChanged = false;
        _receiptRowAllocation = null;
        _receiptRowAllocationEditor = null;
        if (refresh) await RefreshAllocationListAfterChangeAsync();
    }

    private async Task OpenReceiptRowAllocationDetailAsync(Guid id)
    {
        await CloseReceiptRowAllocation();
        if (_receiptRowAllocation is null) await OpenExistingAllocationAsync(id);
    }

    private async Task ExportReceiptDirectoryAsync()
    {
        if (_spreadsheetBusy || _receiptDirectoryBusy) return;
        _spreadsheetBusy = true;
        try
        {
            var request = ReceiptDirectoryRequest with { PageNumber = 1, PageSize = PageRequest.MaximumPageSize };
            var csv = new System.Text.StringBuilder();
            // CSV is Excel-compatible and represents exactly the active filters, not the current page.
            static string Cell(string? value)
            {
                var v = value ?? string.Empty;
                if (v.TrimStart().StartsWith('=') || v.TrimStart().StartsWith('+') || v.TrimStart().StartsWith('-') || v.TrimStart().StartsWith('@')) v = "'" + v;
                return "\"" + v.Replace("\"", "\"\"") + "\"";
            }
            static string Number(decimal? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
            void Row(params string?[] cells) => csv.AppendLine(string.Join(",", cells.Select(Cell)));
            Row("رقم السند", "تاريخ السند", "الطرف", "نوع الطرف", "العملة الأساسية", "الإجمالي الأساسي", "المخصص الأساسي", "غير المخصص الأساسي", "الحالة", "البيان");
            for (var n = 1; ; n++)
            {
                var data = await AccountingService.GetReceiptVoucherDirectoryAsync(request with { PageNumber = n }, false);
                var amounts = data.Amounts.ToDictionary(a => a.VoucherId);
                foreach (var v in data.Page.Items)
                {
                    var a = amounts.GetValueOrDefault(v.Id);
                    Row(v.VoucherNumber, v.VoucherDate.ToString("yyyy-MM-dd"), ReceiptDirectoryParty(v),
                        ReceiptVoucherDirectory.PartyTypeText(v), v.BaseCurrencyCodeSnapshot,
                        Number(v.BaseTotalAmount), Number(a?.AllocatedBase), Number(a?.UnallocatedBase),
                        a?.IsReversed == true ? "معكوس" : AccountingArabicPresenter.GetReceiptVoucherStatusText(v.Status), v.Description);
                }
                if (!data.Page.HasNextPage) break;
            }
            await SpreadsheetDownload.SaveAsync(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv.ToString())).ToArray(),
                "receipt-vouchers.csv", "text/csv;charset=utf-8");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
        finally { _spreadsheetBusy = false; }
    }
}
