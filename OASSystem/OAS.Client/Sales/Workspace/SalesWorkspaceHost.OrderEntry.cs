using Microsoft.AspNetCore.Components.Web;
using OAS.Client.Sales.Mapping;
using OAS.Client.Services.Http;
using OAS.Contracts.Sales.Checkout;
using OAS.Contracts.Sales.CustomerOrders;
using OAS.Contracts.Sales.Prescriptions;
using OAS.Contracts.Sales.SalesInvoices;
using OAS.UiLib.Core.Models.Sales;

namespace OAS.Client.Sales.Workspace;

public partial class SalesWorkspaceHost
{
    private Guid? _orderCheckoutId;
    private bool _confirmingOrder;
    private bool IsUnifiedSalesGrid => Section is SalesEntityType.SalesInvoices or SalesEntityType.CustomerOrders;
    private bool OrderBusy => _confirmingOrder || _orderCheckoutId.HasValue || ActiveTab?.IsSaving == true;
    private readonly Dictionary<Guid, SalesCheckoutContextDto> _orderPayments = [];
    private readonly Dictionary<UiCustomerOrderFormModel, CustomerPrescriptionContextDto?> _orderPrescriptions = [];
    private Guid? OrderInvoiceId(UiCustomerOrderFormModel order) => order.Id is Guid id && _orderPayments.TryGetValue(id, out var context) ? context.SalesInvoiceId : null;
    private bool OrderHasInvoice(UiCustomerOrderFormModel order) => OrderInvoiceId(order).HasValue;
    private decimal? OrderPaid(UiCustomerOrderFormModel order) => order.Id is Guid id && _orderPayments.TryGetValue(id, out var context) ? context.PaymentSummary.PaidAmount + context.PaymentSummary.AppliedAdvanceAmount + context.PaymentSummary.ExistingAdvanceBalance : order.Id.HasValue && order.Status != "Draft" ? null : 0m;
    private decimal? OrderOutstanding(UiCustomerOrderFormModel order) => order.Status != "Draft" && order.Id is Guid id && _orderPayments.TryGetValue(id, out var context) ? context.PaymentSummary.OutstandingAmount : null;
    private async Task RefreshOrderPaymentAsync(Guid id)
    {
        try { var context = await Checkout.GetCheckoutContextAsync(id); if (context is not null) _orderPayments[id] = context; }
        catch (ApiClientException) { _orderPayments.Remove(id); }
    }
    private async Task<bool> SaveOrderDiscountAsync(SalesWorkspaceTabState tab, decimal? amount)
    {
        if (amount is null || tab.Model is not UiCustomerOrderFormModel { Id: Guid id } order) return true;
        var request = new SetCustomerOrderHeaderDiscountRequest(amount == 0m ? OAS.Contracts.Sales.Enums.SalesDiscountType.None : OAS.Contracts.Sales.Enums.SalesDiscountType.FixedAmount,
            amount == 0m ? null : amount, amount == 0m ? null : "خصم عام من الطلب", order.RowVersion);
        var response = await InvoiceEntryApi.PostResultAsync<SetCustomerOrderHeaderDiscountRequest, CustomerOrderDto>($"api/sales/customer-orders/{id:D}/header-discount", request);
        if (!TryGetApiResult(response, out var dto) || dto is null)
        {
            order.HeaderDiscountInput = amount; tab.BeginEdit(); tab.IsDirty = true;
            Snackbar.Warning("حُفظ الطلب، لكن لم يُحفظ الخصم العام. راجع الصلاحية والقيمة."); return false;
        }
        CompleteSave(tab, dto.Id, dto.OrderCode, SalesUiMapper.ToUi(dto)); return true;
    }
    private async Task ConfirmOrderToolbarAsync(MouseEventArgs _)
    {
        if (OrderBusy || ActiveTab is not { IsEditMode: false, IsDirty: false, Model: UiCustomerOrderFormModel { Id: Guid id, Status: "Draft" } order } tab) return;
        _confirmingOrder = true;
        try
        {
            var call = await Sales.ConfirmCustomerOrderResultAsync(id, new ConfirmCustomerOrderRequest(order.RowVersion));
            if (!TryGetApiResult(call, out var dto) || dto is null) return;
            CompleteSave(tab, dto.Id, dto.OrderCode, SalesUiMapper.ToUi(dto));
            await RefreshOrderPaymentAsync(id);
            await RefreshOpenLinkedInvoiceTabsAsync(id);
            await LoadListAsync(SalesEntityType.CustomerOrders);
            Snackbar.Success("تم تأكيد الطلب.");
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
        finally { _confirmingOrder = false; }
    }
    private async Task CancelOrderToolbarAsync(MouseEventArgs args)
    {
        if (ActiveTab?.IsNew == true) await ReturnToSalesListAsync();
        else if (ActiveTab?.IsEditMode == true) await CancelEditAsync(args);
        else await CancelOrderAsync(args);
    }
    private void ToggleOrderExtraFields(MouseEventArgs _) => _activeCustomerOrderEditor?.ToggleExtraFields();
    private async Task CloseOrderCheckoutAsync()
    {
        var id = _orderCheckoutId; _orderCheckoutId = null;
        if (id.HasValue) await RefreshOrderPaymentAsync(id.Value);
    }
    private async Task OrderCheckoutCompletedAsync()
    {
        var id = _orderCheckoutId; _orderCheckoutId = null;
        if (!id.HasValue) return;
        await RefreshOpenLinkedOrderTabsAsync(id);
        await RefreshOrderPaymentAsync(id.Value);
        await LoadListAsync(SalesEntityType.CustomerOrders);
        Workspace.NotifyStateChanged();
    }
    private async Task OpenOrderInvoiceAsync(MouseEventArgs _)
    {
        if (ActiveTab?.Model is not UiCustomerOrderFormModel { Id: Guid id } order) return;
        await RefreshOrderPaymentAsync(id);
        if (OrderInvoiceId(order) is Guid invoiceId) Navigation.NavigateTo($"/sales/invoices?invoiceId={invoiceId:D}");
        else Snackbar.Info("لا توجد فاتورة مرتبطة بالطلب.");
    }
    private async Task OpenOrderAllocationAsync(MouseEventArgs args)
    {
        if (ActiveTab?.Model is not UiCustomerOrderFormModel { Id: Guid id } order) return;
        await RefreshOrderPaymentAsync(id);
        if (OrderInvoiceId(order) is Guid invoiceId) await LoadInvoiceAllocationsAsync(invoiceId);
        else Snackbar.Info("لا توجد فاتورة مرتبطة بالطلب.");
    }
    private async Task RefreshOrderPrescriptionAsync(UiCustomerOrderFormModel order)
    {
        order.CustomerDisplay = null; order.CustomerCode = string.Empty;
        order.PrescriptionRevisionId = string.Empty; order.PrescriptionCode = string.Empty; order.PrescriptionDisplay = null;
        _orderPrescriptions.Remove(order);
        foreach (var line in order.Lines.Where(x => x.LineType == "Lens")) ClearInvoiceEye(line);
        if (!Guid.TryParse(order.CustomerId, out var id)) return;
        if (_customers.TryGetValue(id, out var customer)) { order.CustomerCode = customer.CustomerCode; order.CustomerDisplay = $"{customer.CustomerCode} - {customer.NameAr}"; }
        try
        {
            var context = await Checkout.GetCustomerContextAsync(id);
            if (!Guid.TryParse(order.CustomerId, out var actual) || actual != id) return;
            _orderPrescriptions[order] = context;
            order.PrescriptionRevisionId = context?.LatestRevisionId?.ToString() ?? string.Empty;
            order.PrescriptionCode = context?.LatestPrescriptionCode ?? string.Empty;
            foreach (var line in order.Lines.Where(x => x.LineType == "Lens")) { ApplyOrderEye(order, line); await PreviewInvoiceLensAsync(line); }
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
    }
    private async Task ApplyOrderEyeAsync(UiSalesLineModel line)
    {
        if (ActiveTab?.Model is not UiCustomerOrderFormModel order) return;
        if (!_orderPrescriptions.ContainsKey(order) && Guid.TryParse(order.CustomerId, out var id))
        { try { _orderPrescriptions[order] = await Checkout.GetCustomerContextAsync(id); } catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); } }
        ClearInvoiceEye(line); ApplyOrderEye(order, line);
    }
    private void ApplyOrderEye(UiCustomerOrderFormModel order, UiSalesLineModel line)
    {
        _orderPrescriptions.TryGetValue(order, out var context);
        var eye = line.PrescriptionEye == "RightOD" ? context?.OD : line.PrescriptionEye == "LeftOS" ? context?.OS : null;
        line.OpticalMeasurementSource = "Manual"; line.PrescriptionRevisionId = string.Empty;
        if (eye is null) return;
        line.SPH = eye.SPH; line.CYL = eye.CYL; line.Axis = eye.Axis; line.PD = eye.PD ?? eye.MonocularPD;
        line.ADD = eye.ADD ?? line.LensADD; line.Prism = eye.Prism; line.PrismBase = eye.PrismBase?.ToString() ?? "None";
        line.MonocularPD = eye.MonocularPD; line.VA = eye.VA; line.FittingHeight = eye.FittingHeight;
    }
    private async Task<bool> ProvisionOrderLensesAsync(UiCustomerOrderFormModel order)
    {
        foreach (var line in order.Lines.Where(x => x.LineType == "Lens" && (x.PrescriptionRequired || !string.IsNullOrWhiteSpace(x.InvoiceProductId))))
        {
            var request = InvoiceLensRequest(line, true);
            if (request is null) { Snackbar.Error("راجع قياسات العدسة."); return false; }
            var result = await InvoiceEntryApi.PostAsync<InvoiceLensLookupRequest, InvoiceLensLookupResult>("api/sales/invoices/lens-variant/resolve", request);
            if (result?.VariantId is not Guid id) { Snackbar.Error("تعذر تحديد صنف العدسة."); return false; }
            line.ProductVariantId = id.ToString(); line.InvoiceResolvedVariantId = id.ToString();
            line.InvoiceLensStatus = result.AvailableQuantity >= line.Quantity ? "available" : "shortage";
        }
        return true;
    }
}
