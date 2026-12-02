using Microsoft.JSInterop;
using OAS.Client.Accounting.Common;
using OAS.Client.Accounting.Workspace;
using OAS.Client.Services.Http;
using OAS.Contracts.Accounting.PaymentVouchers;
using OAS.Contracts.Accounting.Enums;
using OAS.Contracts.Common.Pagination;

namespace OAS.Client.Accounting.Components;

public partial class AccountingWorkspaceHost
{
    private PageRequest _paymentDirectoryFilter = new() { PageSize = 10 };
    private PaymentVoucherDirectorySummary? _paymentDirectorySummary;
    private IReadOnlyDictionary<Guid, PaymentVoucherDirectoryAmounts> _paymentDirectoryAmounts = new Dictionary<Guid, PaymentVoucherDirectoryAmounts>();
    private bool _paymentDirectoryBusy;
    private bool _paymentDirectoryFailed;
    private PaymentAllocationEditor.FormModel? _paymentRowAllocation;
    private PaymentAllocationEditor? _paymentRowAllocationEditor;
    private bool _paymentRowAllocationChanged;
    private bool _paymentFiltersOpen;
    private bool PaymentDirectoryIsBusy => _paymentDirectoryBusy || _isLoading;

    private void TogglePaymentFilters() => _paymentFiltersOpen = !_paymentFiltersOpen;

    private Task SetPaymentSearchText(string? value)
    {
        _searchByEntity[AccountingEntityType.PaymentVouchers] = value ?? string.Empty;
        return Task.CompletedTask;
    }

    private Task SearchPaymentDirectoryAsync(string? value) =>
        ApplyPaymentDirectoryFiltersAsync(_paymentDirectoryFilter with { Search = value });

    private Task ApplyPaymentAdvancedFiltersAsync(PageRequest filter) =>
        ApplyPaymentDirectoryFiltersAsync(filter with { Search = CurrentSearch });

    private Task RefreshPaymentDirectoryAsync() =>
        string.Equals(CurrentSearch.Trim(), _paymentDirectoryFilter.Search ?? string.Empty, StringComparison.Ordinal)
            ? RefreshActiveAsync()
            : SearchPaymentDirectoryAsync(CurrentSearch);

    private async Task PrintPaymentDirectoryListAsync() => await ReceiptDirectoryJs.InvokeVoidAsync("print");

    private PageRequest PaymentDirectoryRequest => _paymentDirectoryFilter with
    {
        PageNumber = GetPage(AccountingEntityType.PaymentVouchers),
        SortBy = "VoucherDate", SortDirection = SortDirection.Descending
    };

    private async Task LoadPaymentDirectoryAsync()
    {
        _paymentDirectoryBusy = true;
        _paymentDirectoryFailed = false;
        try
        {
            var request = PaymentDirectoryRequest;
            var directory = await AccountingService.GetPaymentVoucherDirectoryAsync(request);
            if (request.PageNumber > Math.Max(1, directory.Page.TotalPages))
            {
                _pageByEntity[AccountingEntityType.PaymentVouchers] = Math.Max(1, directory.Page.TotalPages);
                directory = await AccountingService.GetPaymentVoucherDirectoryAsync(PaymentDirectoryRequest);
            }
            _paymentsPage = directory.Page;
            _paymentDirectorySummary = directory.Summary;
            _paymentDirectoryAmounts = directory.Amounts.ToDictionary(a => a.VoucherId);
            RememberPaymentSourceLookups(_paymentsPage.Items);
        }
        catch (ApiClientException ex) { _paymentDirectoryFailed = true; ShowAccountingError(ex.Error); }
        catch (Exception) { _paymentDirectoryFailed = true; ApiFeedback.ShowUnexpected(); }
        finally { _paymentDirectoryBusy = false; }
    }

    private async Task ApplyPaymentDirectoryFiltersAsync(PageRequest filter)
    {
        if (_paymentDirectoryBusy) return;
        _paymentDirectoryFilter = (filter with { ReceiptPartySearch = null }).Normalize();
        _searchByEntity[AccountingEntityType.PaymentVouchers] = _paymentDirectoryFilter.Search ?? string.Empty;
        _pageByEntity[AccountingEntityType.PaymentVouchers] = 1;
        await LoadEntityListAsync(AccountingEntityType.PaymentVouchers);
    }

    private async Task GoToPaymentDirectoryPageAsync(int page)
    {
        if (_paymentDirectoryBusy || page < 1 || page > Math.Max(1, _paymentsPage.TotalPages)) return;
        _pageByEntity[AccountingEntityType.PaymentVouchers] = page;
        await LoadEntityListAsync(AccountingEntityType.PaymentVouchers);
    }

    private Task ChangePaymentDirectoryPageSizeAsync(int size) =>
        ApplyPaymentDirectoryFiltersAsync(_paymentDirectoryFilter with { PageSize = size });

    private string PaymentDirectoryParty(PaymentVoucherDto voucher) =>
        VoucherPartyText(voucher.Lines.Select(l => (l.PartyType, l.CustomerId, l.SupplierId,
            l.EmployeeId, l.PartyNameSnapshot, l.CounterpartyAccountId)));

    private async Task PrintPaymentDirectoryVoucherAsync(Guid id)
    {
        await OpenCurrentRecordAsync(id);
        if (Workspace.ActiveTab?.EntityId == id && CanPrintActive) await PrintActiveVoucherAsync();
    }

    private Task OpenPaymentRowAllocationAsync(Guid id)
    {
        var voucher = _paymentsPage.Items.FirstOrDefault(v => v.Id == id);
        if (voucher is null || voucher.Status != PaymentVoucherStatus.Posted ||
            !_paymentDirectoryAmounts.TryGetValue(id, out var amount) || amount.IsReversed || !amount.HasPostedJournal ||
            !voucher.CanAllocate) return Task.CompletedTask;
        _paymentRowAllocationChanged = false;
        _paymentRowAllocation = new() { InitialVoucherId = id, PaymentSourceType = PaymentSourceType.PaymentVoucher, TargetDocumentType = AllocationTargetDocumentType.PurchaseInvoice };
        return Task.CompletedTask;
    }

    private void MarkPaymentRowAllocationChanged() => _paymentRowAllocationChanged = true;

    private async Task ClosePaymentRowAllocation()
    {
        if (_paymentRowAllocation is null) return;
        if (_paymentRowAllocationEditor?.HasUnfinishedWork == true) { Snackbar.Warning("احفظ التخصيصات المحددة أو ألغها قبل إغلاق النافذة."); return; }
        var refresh = _paymentRowAllocationChanged;
        _paymentRowAllocationChanged = false;
        _paymentRowAllocation = null;
        _paymentRowAllocationEditor = null;
        if (refresh) await RefreshAllocationListAfterChangeAsync();
    }

    private async Task OpenPaymentRowAllocationDetailAsync(Guid id)
    {
        await ClosePaymentRowAllocation();
        if (_paymentRowAllocation is null) await OpenExistingAllocationAsync(id);
    }

    private async Task ExportPaymentDirectoryAsync()
    {
        if (_spreadsheetBusy || _paymentDirectoryBusy) return;
        _spreadsheetBusy = true;
        try
        {
            var request = PaymentDirectoryRequest with { PageNumber = 1, PageSize = PageRequest.MaximumPageSize };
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
                var data = await AccountingService.GetPaymentVoucherDirectoryAsync(request with { PageNumber = n }, false);
                var amounts = data.Amounts.ToDictionary(a => a.VoucherId);
                foreach (var v in data.Page.Items)
                {
                    var a = amounts.GetValueOrDefault(v.Id);
                    Row(v.VoucherNumber, v.VoucherDate.ToString("yyyy-MM-dd"), PaymentDirectoryParty(v),
                        PaymentVoucherDirectory.PartyTypeText(v), v.BaseCurrencyCodeSnapshot,
                        Number(v.BaseTotalAmount), Number(a?.AllocatedBase), Number(a?.UnallocatedBase),
                        a?.IsReversed == true ? "معكوس" : AccountingArabicPresenter.GetPaymentVoucherStatusText(v.Status), v.Description);
                }
                if (!data.Page.HasNextPage) break;
            }
            await SpreadsheetDownload.SaveAsync(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv.ToString())).ToArray(),
                "payment-vouchers.csv", "text/csv;charset=utf-8");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
        finally { _spreadsheetBusy = false; }
    }
}
