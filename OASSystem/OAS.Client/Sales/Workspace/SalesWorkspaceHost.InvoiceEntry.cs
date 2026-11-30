using OAS.Contracts.Accounting.PaymentAllocations;
using OAS.Contracts.Accounting.Enums;
using OAS.Contracts.Common.Pagination;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using OAS.Client.Services.Http;
using OAS.Contracts.Sales.Prescriptions;
using OAS.Contracts.Sales.Lookups;
using OAS.UiLib.Core.Models;
using OAS.Contracts.Sales.SalesInvoices;
using OAS.UiLib.Core.Models.Sales;

namespace OAS.Client.Sales.Workspace;

public partial class SalesWorkspaceHost
{
    [Inject] private OasApiClient InvoiceEntryApi { get; set; } = default!;
    private readonly Dictionary<UiSalesInvoiceFormModel, CustomerPrescriptionContextDto?> _invoicePrescriptions = [];
    private bool _postingInvoice, _closingInvoiceTabs;
    private bool InvoiceOperationBusy => ActiveTab?.IsSaving == true || _postingInvoice || _isConfirmingInvoice;

    private async Task OpenReceiptForInvoiceAsync(MouseEventArgs _)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel { Id: not null, Status: "Posted" } invoice) return;
        var pending = await ReadPendingInvoiceCollectionAsync(invoice.Id.Value);
        if (pending is not null)
        {
            await RecoverPendingInvoiceCollectionAsync(invoice, pending);
            return;
        }
        Navigation.NavigateTo($"/accounting/receipt-vouchers?salesInvoiceId={invoice.Id.Value:D}");
    }

    private void ToggleInvoiceExtraFields(MouseEventArgs _) => _activeSalesInvoiceEditor?.ToggleExtraFields();

    // A read-only history, loaded from persisted allocations, never from transient posting inputs.
    private Guid? _invoiceAllocationViewId;
    private long _invoiceAllocationViewVersion;
    private bool _invoiceAllocationViewLoading;
    private string? _invoiceAllocationViewError;
    private SalesInvoiceDto? _invoiceAllocationSnapshot;
    private IReadOnlyList<PaymentAllocationDto> _invoiceAllocationRows = [];

    private async Task ViewInvoiceAllocationsAsync(MouseEventArgs _)
    {
        if (ActiveTab?.Model is UiSalesInvoiceFormModel { Id: Guid id, Status: "Posted" }) await LoadInvoiceAllocationsAsync(id);
        else if (ActiveTab?.Model is UiCustomerOrderFormModel order && OrderInvoiceId(order) is Guid invoiceId) await LoadInvoiceAllocationsAsync(invoiceId);
    }

    private async Task LoadInvoiceAllocationsAsync(Guid id)
    {
        var version = ++_invoiceAllocationViewVersion;
        _invoiceAllocationViewId = id;
        _invoiceAllocationViewLoading = true;
        _invoiceAllocationViewError = null;
        _invoiceAllocationSnapshot = null;
        _invoiceAllocationRows = [];
        try
        {
            var snapshot = await Sales.GetSalesInvoiceByIdAsync(id)
                ?? throw new InvalidOperationException("لم يتم العثور على الفاتورة.");
            var rows = new List<PaymentAllocationDto>();
            for (var pageNo = 1; ; pageNo++)
            {
                var page = await Accounting.GetPaymentAllocationsPageAsync(new PageRequest
                { PageNumber = pageNo, PageSize = 200, Search = id.ToString("D") });
                if (version != _invoiceAllocationViewVersion) return;
                rows.AddRange(page.Items.Where(x => x.TargetDocumentType == AllocationTargetDocumentType.SalesInvoice && x.TargetDocumentId == id));
                if (!page.HasNextPage) break;
            }
            if (version != _invoiceAllocationViewVersion) return;
            _invoiceAllocationSnapshot = snapshot;
            _invoiceAllocationRows = rows.DistinctBy(x => x.Id).OrderBy(x => x.AllocatedAtUtc).ToArray();
        }
        catch (Exception)
        {
            if (version == _invoiceAllocationViewVersion)
                _invoiceAllocationViewError = "تعذر تحميل تخصيصات الفاتورة. أعد المحاولة.";
        }
        finally
        {
            if (version == _invoiceAllocationViewVersion) _invoiceAllocationViewLoading = false;
        }
    }

    private void CloseInvoiceAllocationView(MouseEventArgs _)
    {
        ++_invoiceAllocationViewVersion;
        _invoiceAllocationViewId = null;
        _invoiceAllocationViewLoading = false;
        _invoiceAllocationViewError = null;
        _invoiceAllocationSnapshot = null;
        _invoiceAllocationRows = [];
    }

    private static string InvoiceAllocationSourceText(PaymentSourceType source) => source switch
    {
        PaymentSourceType.ReceiptVoucher => "سند قبض",
        PaymentSourceType.CustomerAdvance => "دفعة مقدمة",
        PaymentSourceType.PaymentVoucher => "سند صرف",
        _ => source.ToString()
    };

    // Same currency conversion as SalesInvoiceBalanceService; use the recorded allocation snapshot.
    private static decimal InvoiceAllocationTargetAmount(PaymentAllocationDto row, SalesInvoiceDto invoice)
    {
        if (row.TargetDocumentAmount is > 0m) return row.TargetDocumentAmount.Value;
        if (row.CurrencyId == invoice.CurrencyId) return row.AllocatedAmount;
        var baseAmount = row.TargetBaseAllocatedAmount ?? row.BaseAllocatedAmount ??
            (row.ExchangeRate.HasValue ? Math.Round(row.AllocatedAmount * row.ExchangeRate.Value,
                invoice.BaseCurrencyDecimalPlacesSnapshot, MidpointRounding.AwayFromZero) : row.AllocatedAmount);
        return invoice.ExchangeRate <= 0m ? 0m : Math.Round(baseAmount / invoice.ExchangeRate,
            invoice.CurrencyDecimalPlacesSnapshot, MidpointRounding.AwayFromZero);
    }

    private static string AllocationViewMoney(decimal amount, string? currency, int decimals = 2) =>
        $"{amount.ToString($"N{Math.Clamp(decimals, 0, 8)}", System.Globalization.CultureInfo.InvariantCulture)} {currency}";


    private Task ConfirmInvoiceToolbarAsync(MouseEventArgs args) =>
        ActiveTab is { IsEditMode: false, IsDirty: false, Model: UiSalesInvoiceFormModel { Id: not null, Status: "Draft" } }
            ? ConfirmInvoiceCurrentAsync(args) : Task.CompletedTask;

    private async Task CancelInvoiceToolbarAsync(MouseEventArgs args)
    {
        if (ActiveTab?.IsNew == true) await ReturnToSalesListAsync();
        else if (ActiveTab?.IsEditMode == true) await CancelEditAsync(args);
        else await CancelInvoiceAsync(args);
    }

    private async Task<bool> SaveEnteredInvoiceDiscountAsync(SalesWorkspaceTabState tab, decimal? amount)
    {
        if (amount is null || tab.Model is not UiSalesInvoiceFormModel invoice || invoice.Id is not Guid id) return true;
        var request = new SetSalesInvoiceHeaderDiscountRequest(amount == 0m ? OAS.Contracts.Sales.Enums.SalesDiscountType.None : OAS.Contracts.Sales.Enums.SalesDiscountType.FixedAmount,
            amount == 0m ? null : amount, amount == 0m ? null : "خصم عام من الفاتورة", invoice.RowVersion);
        var response = await InvoiceEntryApi.PostResultAsync<SetSalesInvoiceHeaderDiscountRequest, SalesInvoiceDto>($"api/sales/invoices/{id:D}/header-discount", request);
        if (!TryGetApiResult(response, out var dto) || dto is null)
        {
            invoice.HeaderDiscountInput = amount;
            tab.BeginEdit(); tab.IsDirty = true;
            Snackbar.Warning("حُفظت المسودة، لكن لم يُحفظ الخصم العام. راجع الصلاحية والقيمة قبل التأكيد.");
            return false;
        }
        CompleteSave(tab, dto.Id, dto.InvoiceCode, OAS.Client.Sales.Mapping.SalesUiMapper.ToUi(dto));
        return true;
    }

    private async Task RefreshInvoicePrescriptionAsync(UiSalesInvoiceFormModel invoice)
    {
        if (!Guid.TryParse(invoice.CustomerId, out var customerId))
        {
            _invoicePrescriptions.Remove(invoice);
            invoice.PrescriptionRevisionId = string.Empty;
            invoice.PrescriptionCode = string.Empty;
            return;
        }
        _invoicePrescriptions.Remove(invoice);
        foreach (var line in invoice.Lines.Where(x => x.LineType == "Lens")) ClearInvoiceEye(line);
        try
        {
            var context = await Checkout.GetCustomerContextAsync(customerId);
            if (!Guid.TryParse(invoice.CustomerId, out var actual) || actual != customerId) return;
            _invoicePrescriptions[invoice] = context;
            invoice.PrescriptionRevisionId = context?.LatestRevisionId?.ToString() ?? string.Empty;
            invoice.PrescriptionCode = context?.LatestPrescriptionCode ?? string.Empty;
            foreach (var line in invoice.Lines.Where(x => x.LineType == "Lens"))
            {
                ApplyInvoiceEye(invoice, line);
                await PreviewInvoiceLensAsync(line);
            }
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
    }

    private async Task ApplyInvoiceEyeAsync(UiSalesLineModel line)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel invoice) return;
        if (!_invoicePrescriptions.ContainsKey(invoice) && Guid.TryParse(invoice.CustomerId, out var id))
        {
            try { _invoicePrescriptions[invoice] = await Checkout.GetCustomerContextAsync(id); }
            catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
        }
        ApplyInvoiceEye(invoice, line);
    }

    private static void ClearInvoiceEye(UiSalesLineModel line)
    {
        line.SPH = null; line.CYL = null; line.Axis = null; line.PD = null;
        line.ADD = line.LensADD; line.Prism = null; line.PrismBase = "None";
        line.MonocularPD = null; line.VA = null; line.FittingHeight = null;
        line.InvoiceLensStatus = null; line.InvoiceResolvedVariantId = string.Empty;
        line.PrescriptionRevisionId = string.Empty; line.OpticalMeasurementSource = "Manual";
    }

    private void ApplyInvoiceEye(UiSalesInvoiceFormModel invoice, UiSalesLineModel line)
    {
        _invoicePrescriptions.TryGetValue(invoice, out var context);
        var eye = line.PrescriptionEye == "RightOD" ? context?.OD : line.PrescriptionEye == "LeftOS" ? context?.OS : null;
        line.OpticalMeasurementSource = "Manual";
        line.PrescriptionRevisionId = string.Empty;
        if (eye is null) { line.ADD ??= line.LensADD; return; }
        line.SPH = eye.SPH; line.CYL = eye.CYL; line.Axis = eye.Axis;
        line.PD = eye?.PD ?? eye?.MonocularPD;
        line.ADD = eye?.ADD ?? line.LensADD;
        line.Prism = eye?.Prism; line.PrismBase = eye?.PrismBase?.ToString() ?? "None";
        line.MonocularPD = eye?.MonocularPD; line.VA = eye?.VA; line.FittingHeight = eye?.FittingHeight;
    }

    private static InvoiceLensLookupRequest? InvoiceLensRequest(UiSalesLineModel line, bool create)
        => line.LineType == "Lens" && Guid.TryParse(line.ProductVariantId, out var seed) && line.SPH.HasValue && line.CYL.HasValue
            ? new(seed, line.SPH.Value, line.CYL.Value, line.ADD, TryGuid(line.WarehouseId), create, TryGuid(line.InvoiceProductId)) : null;

    private async Task PreviewInvoiceLensAsync(UiSalesLineModel line)
    {
        var request = InvoiceLensRequest(line, false);
        var quantity = line.Quantity;
        line.InvoiceLensStatus = null;
        line.InvoiceResolvedVariantId = string.Empty;
        if (request is null) return;
        try
        {
            var result = await InvoiceEntryApi.PostAsync<InvoiceLensLookupRequest, InvoiceLensLookupResult>("api/sales/invoices/lens-variant/resolve", request);
            if (InvoiceLensRequest(line, false) != request || line.Quantity != quantity) return;
            line.InvoiceResolvedVariantId = result?.VariantId?.ToString() ?? string.Empty;
            line.InvoiceLensStatus = result?.VariantId is null ? "missing" : request.WarehouseId.HasValue && result.AvailableQuantity >= line.Quantity ? "available" : "shortage";
            var owner = Workspace.Tabs.Select(t => t.Model).OfType<UiSalesInvoiceFormModel>().FirstOrDefault(f => f.Lines.Contains(line));
            var price = result?.SellingPrice ?? (_products.TryGetValue(request.SeedVariantId, out var seed) ? seed.SellingPrice : (decimal?)null);
            var orderOwner = Workspace.Tabs.Select(t => t.Model).OfType<UiCustomerOrderFormModel>().FirstOrDefault(f => f.Lines.Contains(line));
            if ((owner is not null || orderOwner is not null) && price.HasValue)
            {
                var current = ConvertFromBaseForUi(price.Value, owner?.ExchangeRate ?? orderOwner!.ExchangeRate, owner?.CurrencyDecimalPlaces ?? orderOwner!.CurrencyDecimalPlaces);
                if (line.ActualUnitPrice == line.BaseUnitPrice) line.ActualUnitPrice = current;
                line.BaseUnitPrice = current;
            }
        }
        catch (ApiClientException) { if (InvoiceLensRequest(line,false) == request && line.Quantity == quantity) line.InvoiceLensStatus = "error"; }
    }

    private async Task<bool> ProvisionInvoiceLensesAsync(UiSalesInvoiceFormModel invoice)
    {
        foreach (var line in invoice.Lines.Where(x => x.LineType == "Lens" && (x.PrescriptionRequired || !string.IsNullOrWhiteSpace(x.InvoiceProductId))))
        {
            var request = InvoiceLensRequest(line, true);
            if (request is null) { Snackbar.Error("راجع قياسات العدسة."); return false; }
            var result = await InvoiceEntryApi.PostAsync<InvoiceLensLookupRequest, InvoiceLensLookupResult>("api/sales/invoices/lens-variant/resolve", request);
            if (result?.VariantId is not Guid id) { Snackbar.Error("تعذر تحديد صنف العدسة."); return false; }
            // Prescription lines are resolved again by the operational-order workflow.
            // Non-prescription lenses do not have a snapshot, so submit the exact variant directly.
            if (!line.PrescriptionRequired) line.ProductVariantId = id.ToString();
            line.InvoiceResolvedVariantId = id.ToString();
            line.InvoiceLensStatus = result.AvailableQuantity >= line.Quantity ? "available" : "shortage";
        }
        return true;
    }

    private readonly Dictionary<Guid, SalesCurrencyLookupDto> _invoicePaymentRates = [];
    private DateOnly? _invoicePaymentRateDate;
    private async Task RefreshInvoicePaymentRatesAsync()
    {
        var previous = new Dictionary<Guid, SalesCurrencyLookupDto>(_invoicePaymentRates);
        _invoicePaymentRates.Clear();
        _invoicePaymentRateDate = DateOnly.FromDateTime(DateTime.UtcNow);
        try
        {
            var rows = await Sales.SearchCurrenciesAsync(_invoicePaymentRateDate.Value, null, 50);
            foreach (var row in rows) _invoicePaymentRates[row.Id] = row;
            if (ActiveTab?.Model is UiSalesInvoiceFormModel invoice)
            {
                foreach (var id in invoice.PaymentLines.Select(x => TryGuid(x.CurrencyId)).Append(TryGuid(invoice.CurrencyId)).OfType<Guid>().Distinct())
                {
                    if (_invoicePaymentRates.ContainsKey(id) || (!previous.TryGetValue(id, out var known) && !_currencies.TryGetValue(id, out known))) continue;
                    var matches = await Sales.SearchCurrenciesAsync(_invoicePaymentRateDate.Value, known.Code, 50);
                    foreach (var row in matches) _invoicePaymentRates[row.Id] = row;
                }
            }
        }
        catch (ApiClientException ex) { _invoicePaymentRates.Clear(); ApiFeedback.Show(ex.Error); }
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchInvoicePaymentCurrenciesAsync(string q, CancellationToken ct)
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        if (_invoicePaymentRateDate != date) { _invoicePaymentRates.Clear(); _invoicePaymentRateDate = date; }
        var rows = await Sales.SearchCurrenciesAsync(date, q, 20, ct);
        foreach (var row in rows) _invoicePaymentRates[row.Id] = row;
        return rows.Select(x => new UiLookupItem(x.Id.ToString(), $"{x.Code} - {x.NameAr}",
            x.HasEffectiveExchangeRate ? $"سعر التحصيل: {x.EffectiveExchangeRate:N4}" : x.AvailabilityMessage,
            "fa-solid fa-coins", !x.IsActive || !x.HasEffectiveExchangeRate)).ToArray();
    }

    private (decimal Rate, int DecimalPlaces)? InvoicePaymentRate(string currencyId)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel invoice ||
            _invoicePaymentRateDate != DateOnly.FromDateTime(DateTime.UtcNow) ||
            !Guid.TryParse(currencyId, out var id) || !_invoicePaymentRates.TryGetValue(id, out var currency) ||
            !currency.IsActive || !currency.HasEffectiveExchangeRate || currency.EffectiveExchangeRate <= 0m) return null;
        var rate = currencyId == invoice.CurrencyId ? invoice.ExchangeRate : currency.EffectiveExchangeRate;
        return rate > 0m ? (rate, currencyId == invoice.CurrencyId ? invoice.CurrencyDecimalPlaces : currency.DecimalPlaces) : null;
    }

    private async Task SelectInvoiceDefaultCashAsync(UiCheckoutPaymentLineModel line)
    {
        if (!Guid.TryParse(line.CurrencyId, out var id)) return;
        try
        {
            if (_invoicePaymentRates.TryGetValue(id, out var selectedCurrency)) line.CurrencyDisplay = $"{selectedCurrency.Code} - {selectedCurrency.NameAr}";
            if (line.PaymentMethod != "Cash") return;
            var rows = await Sales.SearchCashAccountsAsync(id, null, 100);
            foreach (var row in rows) _cashAccounts[row.Id] = row;
            var selected = rows.FirstOrDefault(x => x.IsActive && x.IsDefault);
            if (selected is not null && line.CurrencyId == id.ToString() && string.IsNullOrEmpty(line.CashAccountId))
            { line.CashAccountId = selected.Id.ToString(); line.CashAccountDisplay = selected.Name; }
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
    }

    private decimal? InvoicePaymentBaseAmount(UiCheckoutPaymentLineModel line)
    {
        var rate = InvoicePaymentRate(line.CurrencyId);
        var baseCurrency = _invoicePaymentRates.Values.FirstOrDefault(x => x.IsBaseCurrency && x.IsActive && x.HasEffectiveExchangeRate);
        if (rate is null || baseCurrency is null) return null;
        return InvoicePaymentMath.BaseAmount(line.Amount, rate.Value.Rate, rate.Value.DecimalPlaces, baseCurrency.DecimalPlaces);
    }

    private decimal? InvoicePaymentEquivalent(UiCheckoutPaymentLineModel line)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel invoice || invoice.ExchangeRate <= 0m) return null;
        var amount = InvoicePaymentBaseAmount(line);
        return amount is null ? null : Math.Round(amount.Value / invoice.ExchangeRate, invoice.CurrencyDecimalPlaces, MidpointRounding.AwayFromZero);
    }

    private decimal? InvoicePaymentTotalEquivalent(IReadOnlyList<UiCheckoutPaymentLineModel> lines)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel invoice || invoice.ExchangeRate <= 0m) return null;
        var amounts = lines.Select(InvoicePaymentBaseAmount).ToArray();
        if (amounts.Any(x => !x.HasValue)) return null;
        return Math.Round(amounts.Sum(x => x!.Value) / invoice.ExchangeRate, invoice.CurrencyDecimalPlaces, MidpointRounding.AwayFromZero);
    }

    private string? InvoiceAllocationPlanError(IReadOnlyList<UiCheckoutPaymentLineModel> lines)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel invoice) return "تعذر تحديد الفاتورة.";
        if (invoice.PaymentPlan == "AccountCredit") return lines.Count == 0 ? null : "البيع الآجل لا يقبل دفعة أولية.";
        var amounts = lines.Select(InvoicePaymentBaseAmount).ToArray();
        var baseCurrency = _invoicePaymentRates.Values.FirstOrDefault(x => x.IsBaseCurrency && x.IsActive && x.HasEffectiveExchangeRate);
        if (baseCurrency is null || invoice.ExchangeRate <= 0m || amounts.Any(x => !x.HasValue)) return "تعذر الحصول على سعر صرف صالح للتحصيل.";
        if (lines.Count == 0 || lines.Any(x => x.Amount <= 0m)) return "أدخل مبلغًا موجبًا لكل دفعة.";
        var required = Math.Round(invoice.TotalAmount * invoice.ExchangeRate,
            invoice.Id.HasValue ? invoice.BaseCurrencyDecimalPlaces : baseCurrency.DecimalPlaces, MidpointRounding.AwayFromZero);
        var paid = amounts.Sum(x => x!.Value);
        const decimal tolerance = 0.0001m;
        return invoice.PaymentPlan switch
        {
            "FullNow" when Math.Abs(paid - required) > tolerance => "المبلغ المعادل لا يغطي قيمة الفاتورة بالضبط؛ راجع المبلغ أو عملة الدفع أو وزّع الدفعات.",
            "PartialNow" when paid <= tolerance || paid >= required - tolerance => "الدفع الجزئي يجب أن يكون أكبر من صفر وأقل من كامل قيمة الفاتورة.",
            _ => null
        };
    }
}
