using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using OAS.Client.Sales.Common;
using OAS.Client.Common.Feedback.Services;
using OAS.Client.Accounting.Services;
using OAS.Client.Features.Employees.Services;
using OAS.Client.Sales.Mapping;
using OAS.Client.Sales.Checkout.Services;
using OAS.Client.Database.State;
using System.Text.Json;
using OAS.Client.Sales.Services;
using OAS.Client.Printing.Services;
using OAS.Client.Sales.Workspace;
using OAS.Client.Services.Http;
using OAS.Contracts.Common.Pagination;
using OAS.Contracts.Accounting.Enums;
using OAS.Contracts.Sales.Checkout;
using OAS.Contracts.Features.Employees;
using OAS.Contracts.Sales.CustomerOrders;
using OAS.Contracts.Sales.Enums;
using OAS.Contracts.Sales.Lookups;
using OAS.Contracts.Sales.Prescriptions;
using OAS.Contracts.Sales.PriceOverrides;
using OAS.Contracts.Sales.SalesInvoices;
using OAS.UiLib.Core.Enums;
using OAS.UiLib.Core.Models;
using OAS.UiLib.Core.Models.Sales;
using OAS.UiLib.Components.Sales.Invoices;
using OAS.UiLib.Services.Dialogs;
using OAS.UiLib.Services.Feedback;

namespace OAS.Client.Sales.Workspace;

public partial class SalesWorkspaceHost : IDisposable
{
    [Parameter] public SalesEntityType Section { get; set; }
    [Parameter] public Guid? RequestedInvoiceId { get; set; }
    [Parameter] public Guid? RequestedOrderId { get; set; }
    [Parameter] public bool CreateNew { get; set; }
    [Parameter] public bool CollectPayment { get; set; }
    [Inject] private ISalesClientService Sales { get; set; } = default!;
    [Inject] private ISalesCheckoutClientService Checkout { get; set; } = default!;
    [Inject] private DatabaseProfileSelectionState DatabaseProfile { get; set; } = default!;
    [Inject] private IAccountingClientService Accounting { get; set; } = default!;
    [Inject] private IEmployeeClientService Employees { get; set; } = default!;
    [Inject] private ISalesWorkspaceState Workspace { get; set; } = default!;
    [Inject] private IUiDialogService Dialogs { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IPrintingClientService PrintingService { get; set; } = default!;
    [Inject] private IUiSnackbarService Snackbar { get; set; } = default!;
    [Inject] private IApiFeedbackService ApiFeedback { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    private readonly List<UiSalesDocumentListItem> _listItems = [];
    private readonly List<PrescriptionDto> _prescriptionRows = [];
    private readonly List<CustomerOrderDto> _customerOrderRows = [];
    private CustomerOrdersDashboardSummaryDto? _customerOrderSummary;
    private string? _orderStatusFilter;
    private DateOnly? _orderDateFrom;
    private DateOnly? _orderDateTo;
    private int _orderPageSize = 20;
    private readonly List<SalesInvoiceDto> _invoiceRows = [];
    private readonly HashSet<Guid> _invoiceValidationAttempted = [];
    private SalesInvoicesDashboardSummaryDto? _invoiceSummary;
    private int _invoicePageSize = 10;
    private string? _invoiceStatusFilter;
    private DateOnly? _invoiceDateFrom;
    private DateOnly? _invoiceDateTo;
    private readonly Dictionary<Guid, IReadOnlyList<PrescriptionRelatedDocumentDto>> _prescriptionRelated = [];
    private readonly HashSet<Guid> _unavailablePrescriptionRelated = [];
    private PrescriptionDashboardSummaryDto? _prescriptionSummary;
    private string? _prescriptionStatus;
    private bool _showPrescriptionFilters;
    private DateOnly? _prescriptionDateFrom;
    private DateOnly? _prescriptionDateTo;
    private int _prescriptionPageSize = 20;
    private readonly Dictionary<Guid, SalesCustomerLookupDto> _customers = [];
    private readonly Dictionary<Guid, EmployeeDto> _employees = [];
    private readonly Dictionary<Guid, SalesProductTypeLookupDto> _productTypes = [];
    private readonly Dictionary<Guid, SalesProductCategoryLookupDto> _categories = [];
    private readonly Dictionary<Guid, SalesProductVariantLookupDto> _products = [];
    private readonly Dictionary<Guid, SalesWarehouseLookupDto> _warehouses = [];
    private readonly Dictionary<Guid, SalesCurrencyLookupDto> _currencies = [];
    private readonly Dictionary<Guid, SalesCashAccountLookupDto> _cashAccounts = [];
    private readonly Dictionary<Guid, SalesBankAccountLookupDto> _bankAccounts = [];
    private readonly Dictionary<Guid, SalesPrescriptionRevisionLookupDto> _revisions = [];
    private string? _search;
    private bool _isLoading;
    private int _pageNumber = 1;
    private int _totalPages;
    private long _totalCount;
    private readonly Dictionary<Guid, UiPrescriptionRevisionModel> _revisionDrafts = [];
    private readonly HashSet<Guid> _dirtyRevisionDraftTabs = [];
    private bool _isSavingRevision;
    private OAS.UiLib.Components.Sales.Prescriptions.UiPrescriptionRevisionEditor? _activePrescriptionRevisionEditor;
    private OAS.UiLib.Components.Sales.Orders.UiCustomerOrderEditor? _activeCustomerOrderEditor;
    private OAS.UiLib.Components.Sales.Invoices.UiSalesInvoiceEditor? _activeSalesInvoiceEditor;
    private bool _isPrintingInvoice;
    private bool _isCollectingInvoicePayment;
    private SalesEntityType? _lastSection;
    private string? _lastRouteRequest;
    private bool _pendingCollectionDialog;
    private bool _showOrderDashboardFilters;

    private SalesWorkspaceTabState? ActiveTab => Workspace.ActiveTab;
    private UiPrescriptionRevisionModel? ActiveRevisionDraft =>
        ActiveTab is not null && _revisionDrafts.TryGetValue(ActiveTab.TabId, out var draft)
            ? draft
            : null;
    private SalesEntityType ActiveEntityType => ActiveTab?.EntityType ?? Section;
    private IReadOnlyList<UiSalesDocumentListItem> ListItems => _listItems;
    private bool RelatedUnavailable(Guid? prescriptionId) => prescriptionId.HasValue && _unavailablePrescriptionRelated.Contains(prescriptionId.Value);
    private IReadOnlyList<PrescriptionRelatedDocumentDto> RelatedFor(Guid? prescriptionId) =>
        prescriptionId.HasValue && _prescriptionRelated.TryGetValue(prescriptionId.Value, out var docs) ? docs : [];
    private string ListTitle => ActiveEntityType switch { SalesEntityType.Prescriptions => "الوصفات", SalesEntityType.CustomerOrders => "طلبات العملاء", _ => "فواتير المبيعات" };
    private string ListSubtitle => ActiveEntityType switch { SalesEntityType.Prescriptions => "إدارة الوصفات الطبية وإصدارات القياس", SalesEntityType.CustomerOrders => "طلبات العملاء وحالة توفر المخزون", _ => "الفواتير والتأكيد والترحيل المحاسبي والمخزني" };
    private string EmptyTitle => ActiveEntityType switch { SalesEntityType.Prescriptions => "لا توجد وصفات", SalesEntityType.CustomerOrders => "لا توجد طلبات عملاء", _ => "لا توجد فواتير مبيعات" };
    private string EmptyText => "اضغط «جديد» لإنشاء أول مستند.";
    private string ListIcon => ActiveEntityType switch { SalesEntityType.Prescriptions => "fa-solid fa-glasses", SalesEntityType.CustomerOrders => "fa-solid fa-clipboard-list", _ => "fa-solid fa-file-invoice-dollar" };
    private IReadOnlyList<UiApplicationTabItem> PrescriptionTabItems => Workspace.Tabs
        .Where(x => x.EntityType == SalesEntityType.Prescriptions)
        .OrderByDescending(x => x.IsListTab).Select(x => new UiApplicationTabItem(x.TabId, x.IsListTab ? "الوصفات" : x.Title, RouteFor(x.EntityType), x.IconCss(), x.TabId == Workspace.ActiveTabId, x.CanClose)).ToArray();
    private IReadOnlyList<UiApplicationTabItem> CustomerOrderTabItems => Workspace.Tabs
        .Where(x => x.EntityType == SalesEntityType.CustomerOrders)
        .OrderByDescending(x => x.IsListTab).Select(x => new UiApplicationTabItem(x.TabId, x.IsListTab ? "الطلبات" : x.Title, RouteFor(x.EntityType), x.IconCss(), x.TabId == Workspace.ActiveTabId, x.CanClose)).ToArray();
    private IReadOnlyList<UiApplicationTabItem> InvoiceTabItems => Workspace.Tabs
        .Where(x => x.EntityType == SalesEntityType.SalesInvoices && !x.IsListTab)
        .Select(x => new UiApplicationTabItem(x.TabId, x.IsListTab ? "الكل" : x.Title, RouteFor(x.EntityType), x.IconCss(), x.TabId == Workspace.ActiveTabId, x.CanClose)).ToArray();
    private IReadOnlyList<UiApplicationTabItem> TabItems => Workspace.Tabs.Select(x => new UiApplicationTabItem(x.TabId, x.Title, RouteFor(x.EntityType), x.IconCss(), x.TabId == Workspace.ActiveTabId, x.CanClose)).ToArray();

    protected override void OnInitialized() => Workspace.OnChange += WorkspaceChanged;

    protected override async Task OnParametersSetAsync()
    {
        if (_lastSection != Section)
        {
            _lastSection = Section;
            if (Workspace.ActiveTab?.EntityType != Section)
                Workspace.OpenOrActivateListTab(Section);
            _pageNumber = 1;
            _search = null;
            _showOrderDashboardFilters = false;
            _prescriptionStatus = null;
            _showPrescriptionFilters = false;
            _prescriptionDateFrom = null;
            _prescriptionDateTo = null;
            _orderStatusFilter = null;
            _orderDateFrom = null;
            _orderDateTo = null;
            _invoiceStatusFilter = null;
            _invoiceDateFrom = null;
            _invoiceDateTo = null;
            if (Section != SalesEntityType.SalesInvoices) await LoadListAsync(Section);
            if (Section is SalesEntityType.SalesInvoices or SalesEntityType.CustomerOrders or SalesEntityType.Prescriptions) await LoadQuickCustomerAccessAsync();
        }

        // Deep-link from the dashboard. Do not repeat tab creation if the component
        // rerenders with the same route parameters.
        var requestKey = $"{Section}:{RequestedInvoiceId}:{RequestedOrderId}:{CreateNew}:{CollectPayment}";
        if (_lastRouteRequest == requestKey) return;
        _lastRouteRequest = requestKey;
        if (RequestedInvoiceId.HasValue && Section == SalesEntityType.SalesInvoices)
        {
            await OpenEntityAsync(RequestedInvoiceId.Value);
            _pendingCollectionDialog = CollectPayment &&
                ActiveTab?.Model is UiSalesInvoiceFormModel;
        }
        else if (RequestedOrderId.HasValue && Section == SalesEntityType.CustomerOrders)
        {
            await OpenEntityAsync(RequestedOrderId.Value);
        }
        else if (CreateNew || (Section == SalesEntityType.SalesInvoices && ActiveTab?.IsListTab != false))
        {
            await NewAsync(default!);
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_pendingCollectionDialog)
        {
            _pendingCollectionDialog = false;
            await OpenReceiptForInvoiceAsync(default!);
        }
    }

    private void WorkspaceChanged() => _ = InvokeAsync(StateHasChanged);

    private async Task LoadListAsync(SalesEntityType type)
    {
        if (type == SalesEntityType.SalesInvoices && ActiveTab?.IsListTab == false) return;
        if (type == SalesEntityType.SalesInvoices && _invoiceDateFrom.HasValue &&
            _invoiceDateTo.HasValue && _invoiceDateFrom.Value > _invoiceDateTo.Value)
        {
            Snackbar.Error("تاريخ بداية الفترة أكبر من تاريخ النهاية؛ صحح الفترة قبل تحميل الفواتير.");
            return; // Keep the previously displayed rows instead of sending an invalid range.
        }
        if (type == SalesEntityType.Prescriptions && _prescriptionDateFrom is { } from && _prescriptionDateTo is { } to && from > to)
        {
            Snackbar.Error("تاريخ بداية الفترة أكبر من تاريخ النهاية.");
            return;
        }
        _isLoading = true; _listItems.Clear(); _prescriptionRows.Clear(); _customerOrderRows.Clear(); _invoiceRows.Clear();
        try
        {
            var request = new PageRequest { PageNumber = _pageNumber, PageSize = type == SalesEntityType.Prescriptions ? _prescriptionPageSize : type == SalesEntityType.CustomerOrders ? _orderPageSize : _invoicePageSize, Search = _search,
                Status = type == SalesEntityType.Prescriptions ? _prescriptionStatus : type == SalesEntityType.CustomerOrders ? _orderStatusFilter : _invoiceStatusFilter,
                DateFrom = type == SalesEntityType.CustomerOrders ? _orderDateFrom : type == SalesEntityType.SalesInvoices ? _invoiceDateFrom : _prescriptionDateFrom,
                DateTo = type == SalesEntityType.CustomerOrders ? _orderDateTo : type == SalesEntityType.SalesInvoices ? _invoiceDateTo : _prescriptionDateTo,
                SortBy = type == SalesEntityType.SalesInvoices ? "InvoiceDate" : null,
                SortDirection = SortDirection.Descending };
            switch (type)
            {
                case SalesEntityType.Prescriptions:
                {
                    var page = await Sales.GetPrescriptionsPageAsync(request);
                    _prescriptionRows.AddRange(page.Items);
                    _totalCount = page.TotalCount; _totalPages = page.TotalPages;
                    _listItems.AddRange(page.Items.Select(x => { var current = x.Revisions.FirstOrDefault(r => r.IsCurrent); return new UiSalesDocumentListItem(x.Id, x.PrescriptionCode, x.CustomerName ?? x.CustomerCode ?? "عميل", x.PrescribedBy, SalesArabicPresenter.PrescriptionStatusText(x.Status), SalesArabicPresenter.StatusCss(x.Status.ToString()), DateText: x.PrescriptionDate.ToString("yyyy-MM-dd"), MetaText: current is not null ? $"الإصدار {current.RevisionNumber}" : null); }));
                    break;
                }
                case SalesEntityType.CustomerOrders:
                {
                    var page = await Sales.GetCustomerOrdersPageAsync(request);
                    _totalCount = page.TotalCount; _totalPages = page.TotalPages;
                    _customerOrderRows.AddRange(page.Items);
                    _listItems.AddRange(page.Items.Select(x => new UiSalesDocumentListItem(x.Id, x.OrderCode, x.CustomerName ?? x.CustomerCode ?? "عميل", x.CustomerCode, SalesArabicPresenter.OrderStatusText(x.Status), SalesArabicPresenter.StatusCss(x.Status.ToString()), $"{x.TotalAmount:N2} {x.CurrencyCodeSnapshot}", x.OrderDate.ToString("yyyy-MM-dd"), x.RequiredDate.HasValue ? $"مطلوب: {x.RequiredDate.Value:yyyy-MM-dd}" : null)));
                    break;
                }
                default:
                {
                    var page = await Sales.GetSalesInvoicesPageAsync(request);
                    _totalCount = page.TotalCount; _totalPages = page.TotalPages;
                    _invoiceRows.AddRange(page.Items);
                    _listItems.AddRange(page.Items.Select(x => new UiSalesDocumentListItem(x.Id, x.InvoiceCode, x.CustomerName ?? x.CustomerCode ?? "عميل", x.CustomerCode, SalesArabicPresenter.InvoiceStatusText(x.Status), SalesArabicPresenter.StatusCss(x.Status.ToString()), $"{x.TotalAmount:N2} {x.CurrencyCodeSnapshot}", x.InvoiceDate.ToString("yyyy-MM-dd"), x.Status != OAS.Contracts.Sales.Enums.SalesInvoiceStatus.Posted ? "بانتظار الترحيل" :
                        x.PaymentSummary.ReturnedAmount > 0.0001m && x.PaymentSummary.ReturnedAmount >= x.TotalAmount - 0.0001m && x.PaymentSummary.PaidAmount <= 0.0001m ? "مرتجعة بالكامل" :
                        x.PaymentSummary.OutstandingAmount <= 0.0001m && x.PaymentSummary.ReturnedAmount > 0m ? "مسواة بالمرتجع والسداد" :
                        x.PaymentSummary.OutstandingAmount <= 0.0001m ? "مسواة بالكامل" : $"متبقي {x.PaymentSummary.OutstandingAmount:N2}")));
                    break;
                }
            }
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
        finally { _isLoading = false; await InvokeAsync(StateHasChanged); }
        if (type == SalesEntityType.Prescriptions)
            await LoadPrescriptionSummaryAsync();
        else if (type == SalesEntityType.CustomerOrders)
            await LoadCustomerOrderSummaryAsync();
        else if (type == SalesEntityType.SalesInvoices)
            await LoadInvoiceSummaryAsync();
    }

    private async Task LoadInvoiceSummaryAsync()
    {
        try { _invoiceSummary = await Sales.GetSalesInvoicesDashboardSummaryAsync(); }
        catch (ApiClientException ex) { _invoiceSummary = null; ApiFeedback.Show(ex.Error); }
    }

    private async Task GoToInvoicePageAsync(int page)
    {
        if (page < 1 || page > _totalPages || page == _pageNumber) return;
        _pageNumber = page;
        await LoadListAsync(SalesEntityType.SalesInvoices);
    }
    private async Task InvoicePageSizeChangedAsync(int size)
    {
        if (size is not (5 or 10 or 15 or 20)) return;
        _invoicePageSize = size;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.SalesInvoices);
    }
    private async Task InvoiceStatusChangedAsync(string? status)
    {
        _invoiceStatusFilter = string.IsNullOrWhiteSpace(status) ? null : status;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.SalesInvoices);
    }
    private async Task InvoiceDateFromChangedAsync(DateOnly? date)
    {
        _invoiceDateFrom = date; _pageNumber = 1;
        await LoadListAsync(SalesEntityType.SalesInvoices);
    }
    private async Task InvoiceDateToChangedAsync(DateOnly? date)
    {
        _invoiceDateTo = date; _pageNumber = 1;
        await LoadListAsync(SalesEntityType.SalesInvoices);
    }
    private async Task ResetInvoiceFiltersAsync()
    {
        _invoiceStatusFilter = null; _invoiceDateFrom = null; _invoiceDateTo = null;
        _search = null; _pageNumber = 1;
        await LoadListAsync(SalesEntityType.SalesInvoices);
    }
    private async Task NewInvoiceFromListAsync() => await NewAsync(default!);
    private async Task RefreshInvoiceListAsync() => await LoadListAsync(SalesEntityType.SalesInvoices);

    private async Task LoadCustomerOrderSummaryAsync()
    {
        try { _customerOrderSummary = await Sales.GetCustomerOrdersDashboardSummaryAsync(); }
        catch (ApiClientException ex) { _customerOrderSummary = null; ApiFeedback.Show(ex.Error); }
    }

    private async Task GoToOrderPageAsync(int number)
    {
        if (number < 1 || number > _totalPages || number == _pageNumber) return;
        _pageNumber = number;
        await LoadListAsync(SalesEntityType.CustomerOrders);
    }
    private async Task OrderPageSizeChangedAsync(int size)
    {
        if (size is not (10 or 20 or 50)) return;
        _orderPageSize = size;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.CustomerOrders);
    }
    private async Task OrderStatusChangedAsync(string? status)
    {
        _orderStatusFilter = status;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.CustomerOrders);
    }
    private async Task OrderDateFromChangedAsync(DateOnly? date)
    {
        _orderDateFrom = date;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.CustomerOrders);
    }
    private async Task OrderDateToChangedAsync(DateOnly? date)
    {
        _orderDateTo = date;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.CustomerOrders);
    }
    // Keep UI actions aligned with CustomerOrder.Cancel; the server performs all other cancellation checks.
    private static bool CanCancelOrder(string status) => status is not
        ("Cancelled" or "Completed" or "InProduction" or "ReadyForDelivery");

    private static string OrderNextStep(string status) => status switch
    {
        "Draft" => "الخطوة التالية: مراجعة البنود ثم إتمام البيع.",
        "AwaitingStock" or "PartiallyAvailable" => "يوجد نقص في التوفر؛ راجع متابعة الطلب والتوريد.",
        "ReadyForProduction" or "InProduction" => "الطلب في مسار المعمل؛ راجع مراحل التجهيز والجودة.",
        "ReadyForDelivery" => "الطلب جاهز لمراجعة التسوية والتسليم.",
        "Completed" => "اكتملت معالجة الطلب.",
        "Cancelled" => "هذا الطلب ملغى.",
        _ => "افتح متابعة الطلب لعرض التوفر والتجهيز والتسليم."
    };
    private void GoToOrderTracking()
    {
        if (ActiveTab?.Model is UiCustomerOrderFormModel order && order.Id.HasValue)
            Navigation.NavigateTo($"/sales/order-tracking?orderId={order.Id.Value:D}");
        else
            Navigation.NavigateTo("/sales/order-tracking");
    }
    private Task OpenOrderTrackingAsync(MouseEventArgs _) { GoToOrderTracking(); return Task.CompletedTask; }

    private async Task LoadPrescriptionSummaryAsync()
    {
        try { _prescriptionSummary = await Sales.GetPrescriptionDashboardSummaryAsync(); }
        catch (ApiClientException ex) { _prescriptionSummary = null; ApiFeedback.Show(ex.Error); }
    }

    private async Task LoadRelatedPrescriptionDocumentsAsync(Guid prescriptionId)
    {
        try
        {
            _prescriptionRelated[prescriptionId] = await Sales.GetPrescriptionRelatedDocumentsAsync(prescriptionId);
            _unavailablePrescriptionRelated.Remove(prescriptionId);
        }
        catch (ApiClientException ex)
        {
            _prescriptionRelated.Remove(prescriptionId);
            _unavailablePrescriptionRelated.Add(prescriptionId);
            // The prescription itself remains usable without permissions for orders/invoices.
            // The related-documents section displays its own unavailable state.
        }
    }

    private void OpenRelatedPrescriptionDocument(PrescriptionRelatedDocumentDto doc)
    {
        if (doc.DocumentType == "SalesInvoice")
            Navigation.NavigateTo($"/sales/invoices?invoiceId={doc.DocumentId:D}");
        else if (doc.DocumentType == "CustomerOrder")
            Navigation.NavigateTo($"/sales/customer-orders?orderId={doc.DocumentId:D}");
    }

    private async Task GoToPrescriptionPageAsync(int page)
    {
        if (page < 1 || page > _totalPages || page == _pageNumber) return;
        _pageNumber = page;
        await LoadListAsync(SalesEntityType.Prescriptions);
    }

    private async Task PrescriptionPageSizeChangedAsync(int size)
    {
        if (size is not (10 or 20 or 50)) return;
        _prescriptionPageSize = size;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.Prescriptions);
    }

    private Task TogglePrescriptionFiltersAsync()
    {
        _showPrescriptionFilters = !_showPrescriptionFilters;
        return Task.CompletedTask;
    }
    private async Task PrescriptionDateFromChangedAsync(DateOnly? value)
    {
        _prescriptionDateFrom = value;
        if (_prescriptionDateFrom is { } from && _prescriptionDateTo is { } to && from > to) return;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.Prescriptions);
    }
    private async Task PrescriptionDateToChangedAsync(DateOnly? value)
    {
        _prescriptionDateTo = value;
        if (_prescriptionDateFrom is { } from && _prescriptionDateTo is { } to && from > to) return;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.Prescriptions);
    }
    private async Task ResetPrescriptionFiltersAsync()
    {
        _prescriptionStatus = null;
        _prescriptionDateFrom = null;
        _prescriptionDateTo = null;
        _search = null;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.Prescriptions);
    }

    private async Task PrescriptionStatusChangedAsync(string? status)
    {
        _prescriptionStatus = string.IsNullOrWhiteSpace(status) ? null : status;
        _pageNumber = 1;
        await LoadListAsync(SalesEntityType.Prescriptions);
    }

    private async Task NewAsync(MouseEventArgs _)
    {
        if (InvoiceOperationBusy || OrderBusy) return;
        ClearMessages();
        var type = Section == SalesEntityType.SalesInvoices ? Section : ActiveEntityType;
        var tab = Workspace.OpenNewEntityTab(type);
        tab.IsLoading = true;
        try
        {
            switch (type)
            {
                case SalesEntityType.Prescriptions:
                    var rxCall = await Sales.ReservePrescriptionCodeResultAsync();
                    if (!TryGetApiResult(rxCall, out var rx) || rx is null) { Workspace.RemoveTab(tab.TabId); return; }
                    tab.Model = new UiPrescriptionFormModel
                    {
                        PrescriptionCode = rx.Code,
                        ReservedPrescriptionCode = rx.Code,
                        Status = PrescriptionStatus.Draft.ToString(),
                        StatusText = "جديدة - ستصبح مفعلة بعد الحفظ"
                    };
                    _revisionDrafts[tab.TabId] = CreateRevisionDraft(1);
                    break;
                case SalesEntityType.CustomerOrders:
                    var orderCodeCall = await Sales.ReserveCustomerOrderCodeResultAsync(DateOnly.FromDateTime(DateTime.Today));
                    if (!TryGetApiResult(orderCodeCall, out var orderCode) || orderCode is null) { Workspace.RemoveTab(tab.TabId); return; }
                    tab.Model = new UiCustomerOrderFormModel { OrderCode = orderCode.Code };
                    break;
                default:
                    var invoiceCodeCall = await Sales.ReserveSalesInvoiceCodeResultAsync(DateOnly.FromDateTime(DateTime.Today));
                    if (!TryGetApiResult(invoiceCodeCall, out var invoiceCode) || invoiceCode is null) { Workspace.RemoveTab(tab.TabId); return; }
                    var form = new UiSalesInvoiceFormModel { InvoiceCode = invoiceCode.Code };
                    var currencies = await Sales.SearchCurrenciesAsync(form.InvoiceDate!.Value, null, 100);
                    foreach (var currency in currencies) _currencies[currency.Id] = currency;
                    var baseCurrency = currencies.FirstOrDefault(x => x.IsBaseCurrency && x.IsActive && x.HasEffectiveExchangeRate);
                    if (baseCurrency is not null)
                    {
                        form.CurrencyId = baseCurrency.Id.ToString(); form.CurrencyCode = baseCurrency.Code;
                        form.CurrencyDisplay = $"{baseCurrency.Code} - {baseCurrency.NameAr}";
                        form.CurrencyDecimalPlaces = baseCurrency.DecimalPlaces; form.ExchangeRate = baseCurrency.EffectiveExchangeRate;
                    }
                    tab.Model = form; tab.Title = invoiceCode.Code;
                    break;
            }
            tab.IsInitialized = true;
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); Workspace.RemoveTab(tab.TabId); }
        finally { tab.IsLoading = false; Workspace.NotifyStateChanged(); }
    }

    private Task RefreshAsync(MouseEventArgs _) => ActiveTab?.IsListTab == true ? LoadListAsync(ActiveEntityType) : ReloadActiveEntityAsync();
    private Task SearchValueChanged(string? value) { _search = value; return Task.CompletedTask; }
    private async Task SearchAsync(string? value) { _search = value; _pageNumber = 1; await LoadListAsync(ActiveEntityType); }
    private async Task ResetOrderFiltersAsync()
    {
        _search = null; _orderStatusFilter = null; _orderDateFrom = null; _orderDateTo = null; _pageNumber = 1;
        await LoadListAsync(SalesEntityType.CustomerOrders);
    }
    private Task ToggleOrderDashboardFiltersAsync() { _showOrderDashboardFilters = !_showOrderDashboardFilters; return Task.CompletedTask; }
    private async Task PreviousPageAsync() { if (_pageNumber > 1) { _pageNumber--; await LoadListAsync(ActiveEntityType); } }
    private async Task NextPageAsync() { if (_pageNumber < _totalPages) { _pageNumber++; await LoadListAsync(ActiveEntityType); } }

    private async Task OpenEntityAsync(Guid id)
    {
        ClearMessages();
        var type = ActiveEntityType;
        var existing = Workspace.Tabs.FirstOrDefault(x => x.EntityType == type && x.EntityId == id);
        if (existing is not null && (existing.IsDirty || existing.IsEditMode))
        { Workspace.ActiveTabId = existing.TabId; Workspace.NotifyStateChanged(); return; }
        try
        {
            switch (type)
            {
                case SalesEntityType.Prescriptions:
                    var prescription = await Sales.GetPrescriptionByIdAsync(id); if (prescription is null) return;
                    var rxTab = Workspace.OpenOrActivateEntityTab(type, id, prescription.PrescriptionCode); rxTab.CompleteSave(prescription.Id, prescription.PrescriptionCode, SalesUiMapper.ToUi(prescription));
                    await LoadRelatedPrescriptionDocumentsAsync(prescription.Id);
                    break;
                case SalesEntityType.CustomerOrders:
                    var order = await Sales.GetCustomerOrderByIdAsync(id); if (order is null) return;
                    var orderTab = Workspace.OpenOrActivateEntityTab(type, id, order.OrderCode); orderTab.CompleteSave(order.Id, order.OrderCode, SalesUiMapper.ToUi(order));
                    await RefreshOrderPaymentAsync(order.Id);
                    break;
                default:
                    var invoice = await Sales.GetSalesInvoiceByIdAsync(id); if (invoice is null) return;
                    var invoiceTab = Workspace.OpenOrActivateEntityTab(type, id, invoice.InvoiceCode); invoiceTab.CompleteSave(invoice.Id, invoice.InvoiceCode, SalesUiMapper.ToUi(invoice));
                    break;
            }
            Workspace.NotifyStateChanged();
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
    }

    private async Task SaveAsync(MouseEventArgs _)
    {
        if (ActiveTab is null || ActiveTab.Model is null || ActiveTab.IsSaving) return;
        ClearMessages();
        if (ActiveTab.Model is UiCustomerOrderFormModel && _activeCustomerOrderEditor is { } orderEditor && !orderEditor.ValidateRequiredInputs())
        {
            Snackbar.Error("صحح الحقول المطلوبة والكميات والأسعار ونسب الخصم والضريبة المميزة بالأحمر قبل حفظ الطلب.");
            return;
        }
        if (ActiveTab.Model is UiSalesInvoiceFormModel && _activeSalesInvoiceEditor is { } invoiceEditor && !invoiceEditor.ValidateOpticalInputs())
        {
            _invoiceValidationAttempted.Add(ActiveTab.TabId);
            Snackbar.Error("صحح القياسات اليدوية المميزة بالأحمر قبل حفظ فاتورة المبيعات.");
            return;
        }
        ActiveTab.IsSaving = true;
        try
        {
            switch (ActiveTab.Model)
            {
                case UiPrescriptionFormModel model:
                {
                    if (model.IsCheckingPrescription || model.PrescriptionLookupFailed)
                    { Snackbar.Error("تحقق من وصفة العميل أولًا. أعد اختيار العميل عند تعذر البحث."); return; }
                    if (!RequireGuid(model.CustomerId, "يجب تحديد العميل.")) return;
                    if (_walkInCustomerId.HasValue && Guid.TryParse(model.CustomerId, out var rxCustomerId) && rxCustomerId == _walkInCustomerId.Value)
                    { Snackbar.Error("اختر العميل الفعلي وليس العميل العام."); return; }
                    if (!model.PrescriptionDate.HasValue)
                    {
                        Snackbar.Error("حدد تاريخ الوصفة قبل الحفظ.");
                        return;
                    }
                    if (model.PrescribedBy?.Length > 150 || model.ClinicName?.Length > 150 || model.Notes?.Length > 1000)
                    {
                        Snackbar.Error("راجع طول حقول الطبيب والعيادة والملاحظات قبل الحفظ.");
                        return;
                    }

                    PrescriptionDto? prescription;
                    if (model.Id.HasValue)
                    {
                        var call = await Sales.UpdatePrescriptionResultAsync(
                            model.Id.Value,
                            SalesUiMapper.ToUpdate(model));
                        if (!TryGetApiResult(call, out prescription)) return;
                    }
                    else
                    {
                        var initialRevision = ActiveRevisionDraft;
                        if (initialRevision is null)
                        {
                            Snackbar.Error("لا يمكن حفظ الوصفة بدون الإصدار الأول.");
                            return;
                        }

                        if (_activePrescriptionRevisionEditor?.HasInputErrors == true)
                        {
                            Snackbar.Error("صحح قياسات العين المميزة بالأحمر قبل الحفظ.");
                            return;
                        }
                        if (!ValidateRevisionDraft(initialRevision)) return;

                        if (model.ExistingPrescriptionId is Guid existingId)
                        {
                            initialRevision.PrescriptionDate = model.PrescriptionDate;
                            initialRevision.PrescribedBy = model.PrescribedBy;
                            initialRevision.ClinicName = model.ClinicName;
                            initialRevision.Notes = model.Notes;
                            var call = await Sales.CreatePrescriptionRevisionResultAsync(existingId,
                                SalesUiMapper.ToRevisionRequest(initialRevision, model.ExistingPrescriptionRowVersion ?? string.Empty));
                            if (!TryGetApiResult(call, out prescription)) return;
                        }
                        else
                        {
                            var call = await Sales.CreatePrescriptionResultAsync(SalesUiMapper.ToCreate(model, initialRevision));
                            if (!TryGetApiResult(call, out prescription)) return;
                        }
                    }

                    if (prescription is not null)
                    {
                        _revisionDrafts.Remove(ActiveTab.TabId);
                        _dirtyRevisionDraftTabs.Remove(ActiveTab.TabId);
                        CompleteSave(
                            ActiveTab,
                            prescription.Id,
                            prescription.PrescriptionCode,
                            SalesUiMapper.ToUi(prescription));
                        var savedTab = ActiveTab;
                        foreach (var duplicate in Workspace.Tabs.Where(x => x.TabId != savedTab.TabId &&
                            x.EntityType == SalesEntityType.Prescriptions && x.EntityId == prescription.Id &&
                            !x.IsDirty && !x.IsEditMode && !x.IsSaving && !_revisionDrafts.ContainsKey(x.TabId)).ToArray())
                            Workspace.RemoveTab(duplicate.TabId);
                        await LoadRelatedPrescriptionDocumentsAsync(prescription.Id);
                    }

                    break;
                }
                case UiCustomerOrderFormModel model:
                {
                    if (!RequireGuid(model.CustomerId, "يجب تحديد العميل.")) return;
                    if (!RequireGuid(model.CurrencyId, "يجب تحديد العملة.")) return;

                    if (!model.OrderDate.HasValue)
                    {
                        Snackbar.Error("يجب تحديد تاريخ الطلب.");
                        return;
                    }

                    if (model.RequiredDate.HasValue && model.RequiredDate.Value < model.OrderDate.Value)
                    {
                        Snackbar.Error("تاريخ التسليم المطلوب لا يمكن أن يكون قبل تاريخ الطلب.");
                        return;
                    }

                    if (model.Lines.Count == 0)
                    {
                        Snackbar.Error("يجب إضافة سطر واحد على الأقل.");
                        return;
                    }

                    if (!ValidatePrescriptionLines(model.Lines, model.PrescriptionRevisionId)) return;

                    // Validate the same LensDetails identity used by the server before issuing a
                    // create/update request. Missing SKU is shown on its exact line without
                    // triggering the normal ConflictException during order creation.
                    if (!await ProvisionOrderLensesAsync(model)) return;
                    var opticalRequest = SalesUiMapper.ToCreate(model);
                    var opticalCheck = await Sales.PrevalidateCustomerOrderOpticalAsync(
                        new CustomerOrderOpticalPrevalidationRequest(opticalRequest.PrescriptionRevisionId, opticalRequest.Lines));
                    if (!opticalCheck.Succeeded)
                    {
                        if (opticalCheck.Error is not null) ApiFeedback.Show(opticalCheck.Error);
                        else Snackbar.Error("تعذر التحقق من أصناف العدسات. لم يُحفظ الطلب؛ أعد المحاولة.");
                        return;
                    }
                    if (opticalCheck.Value is null)
                    {
                        Snackbar.Error("لم تصل نتيجة فحص العدسات. لم يُحفظ الطلب.");
                        return;
                    }
                    _activeCustomerOrderEditor?.ShowOpticalValidationIssues(
                        opticalCheck.Value.Issues.Select(issue => (issue.LineNumber, issue.Message)).ToArray());
                    if (!opticalCheck.Value.IsValid)
                    {
                        Snackbar.Error("بعض العدسات لا تطابق أصناف المخزون أو تنقصها قياسات أساسية. راجع التنبيه الأحمر تحت بند العدسة قبل الحفظ.");
                        return;
                    }

                    var orderCall = model.Id.HasValue
                        ? await Sales.UpdateCustomerOrderResultAsync(model.Id.Value, SalesUiMapper.ToUpdate(model))
                        : await Sales.CreateCustomerOrderResultAsync(SalesUiMapper.ToCreate(model));
                    if (!TryGetApiResult(orderCall, out var order)) return;

                    if (order is not null)
                    {
                        var discount = model.HeaderDiscountInput;
                        CompleteSave(ActiveTab, order.Id, order.OrderCode, SalesUiMapper.ToUi(order));
                        if (!await SaveOrderDiscountAsync(ActiveTab, discount)) return;
                        await RefreshOpenLinkedInvoiceTabsAsync(order.Id);
                        await RefreshOrderPaymentAsync(order.Id);
                    }
                    break;
                }
                case UiSalesInvoiceFormModel model:
                {
                    _invoiceValidationAttempted.Add(ActiveTab.TabId);
                    if (!model.Id.HasValue && !string.IsNullOrWhiteSpace(model.CustomerOrderId))
                    {
                        Snackbar.Error("طلبات العملاء تُفوتر من شاشة بيع جديد / Checkout. الفاتورة اليدوية مخصصة للبيع المباشر فقط.");
                        return;
                    }

                    if (!RequireGuid(model.CustomerId, "يجب تحديد العميل.")) return;
                    if (!RequireGuid(model.CurrencyId, "يجب تحديد العملة.")) return;
                    if (!model.InvoiceDate.HasValue || !model.PostingDate.HasValue)
                    {
                        Snackbar.Error("يجب تحديد تاريخ الفاتورة وتاريخ الترحيل قبل الحفظ.");
                        return;
                    }
                    if (model.Lines.Any(line => (line.LineType is not "Service" && !Guid.TryParse(line.ProductVariantId, out var parsedVariantId)) ||
                        (line.ProductIsStockItem == true && !Guid.TryParse(line.WarehouseId, out var parsedWarehouseId)) ||
                        line.Quantity <= 0m || line.ActualUnitPrice < 0m))
                    {
                        Snackbar.Error("راجع أصناف البنود والمخازن والكميات والأسعار قبل حفظ الفاتورة.");
                        return;
                    }

                    model.PaymentTermType = string.Equals(model.PaymentPlan, "AccountCredit", StringComparison.OrdinalIgnoreCase)
                        ? "Credit"
                        : "Immediate";

                    if (!ValidateCreditSale(model.CustomerId, model.PaymentTermType)) return;

                    if (model.Lines.Count == 0)
                    {
                        Snackbar.Error("يجب إضافة سطر واحد على الأقل.");
                        return;
                    }

                    if (!ValidatePrescriptionLines(model.Lines, model.PrescriptionRevisionId)) return;
                    if (_activeSalesInvoiceEditor is { } pricingEditor &&
                        !pricingEditor.ValidatePricingInputs())
                    {
                        Snackbar.Error("راجع الكمية والسعر والخصم والضريبة الموضحة باللون الأحمر قبل الحفظ.");
                        return;
                    }

                    if (model.RequiredDate.HasValue && model.InvoiceDate.HasValue &&
                        model.RequiredDate.Value < model.InvoiceDate.Value)
                    {
                        Snackbar.Error("موعد التسليم المطلوب لا يمكن أن يسبق تاريخ البيع.");
                        return;
                    }

                    if (!await ProvisionInvoiceLensesAsync(model)) return;
                    // Save a real invoice Draft linked to an operational order Draft.
                    // Payment and posting remain separate, explicit steps.
                    if (!model.Id.HasValue && model.Lines.Any(line => SalesUiMapper.RequiresOperationalOrder(line) || !string.Equals(line.LineType, "Service", StringComparison.OrdinalIgnoreCase)))
                    {
                        await SaveInvoiceFirstDraftAsync(model);
                        return;
                    }

                    var invoiceCall = model.Id.HasValue
                        ? await Sales.UpdateSalesInvoiceResultAsync(model.Id.Value, SalesUiMapper.ToUpdate(model))
                        : await Sales.CreateSalesInvoiceResultAsync(SalesUiMapper.ToCreate(model));
                    if (!TryGetApiResult(invoiceCall, out var invoice)) return;

                    if (invoice is not null)
                    {
                        _invoiceValidationAttempted.Remove(ActiveTab.TabId);
                        CompleteSave(ActiveTab, invoice.Id, invoice.InvoiceCode, SalesUiMapper.ToUi(invoice));
                        if (!await SaveEnteredInvoiceDiscountAsync(ActiveTab, model.HeaderDiscountInput)) return;
                        await RefreshOpenLinkedOrderTabsAsync(invoice.CustomerOrderId);
                    }
                    break;
                }
            }

            Snackbar.Success("تم حفظ البيانات بنجاح.");
            await LoadListAsync(ActiveTab.EntityType);
        }
        catch (FormatException)
        {
            Snackbar.Error("توجد قيمة مرجعية غير صالحة. أعد اختيار العميل/العملة/المخزن من قائمة البحث.");
        }
        catch (ApiClientException ex)
        {
            ApiFeedback.Show(ex.Error);
        }
        catch
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            ActiveTab.IsSaving = false;
            Workspace.NotifyStateChanged();
        }
    }

    private static string InvoiceSaveText(UiSalesInvoiceFormModel invoice) => "حفظ كمسودة";

    private string PendingInvoiceFirstKey =>
        SalesInvoicePendingCheckout.StorageKey(DatabaseProfile.SelectedProfileKey);

    private string PendingInvoiceFirstSessionKey => PendingInvoiceFirstKey + ":details";

    private async Task<SalesInvoicePendingCheckoutMarker?> ReadPendingInvoiceFirstMarkerAsync()
    {
        var json = await JS.InvokeAsync<string?>("localStorage.getItem", PendingInvoiceFirstKey);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<SalesInvoicePendingCheckoutMarker>(json); }
        catch (JsonException)
        {
            throw new InvalidOperationException("مرجع العملية المعلقة غير صالح. راجع السجلات قبل إنشاء عملية أخرى.");
        }
    }

    private async Task<SalesInvoicePendingCheckout?> ReadPendingInvoiceFirstAsync()
    {
        var marker = await ReadPendingInvoiceFirstMarkerAsync();
        if (marker is null) return null;
        var json = await JS.InvokeAsync<string?>("sessionStorage.getItem", PendingInvoiceFirstSessionKey);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var pending = JsonSerializer.Deserialize<SalesInvoicePendingCheckout>(json);
                if (pending?.IsValid() == true && pending.SourceInvoiceCode == marker.SourceInvoiceCode &&
                    pending.Order.OrderCode == marker.OrderCode && pending.Order.CustomerId == marker.CustomerId)
                    return pending;
            }
            catch (JsonException) { }
        }
        throw new InvalidOperationException("تعذر استعادة تفاصيل المحاولة بعد إغلاق التبويب؛ بقي مرجع الطلب محفوظًا لمنع التكرار.");
    }

    private async Task PersistPendingInvoiceFirstAsync(SalesInvoicePendingCheckout pending)
    {
        // Sensitive optical and settlement data stays in sessionStorage.
        // The durable lock contains only document identifiers.
        await JS.InvokeVoidAsync("sessionStorage.setItem", PendingInvoiceFirstSessionKey,
            JsonSerializer.Serialize(pending));
        await JS.InvokeVoidAsync("localStorage.setItem", PendingInvoiceFirstKey,
            JsonSerializer.Serialize(pending.ToMarker()));
    }

    private async Task ClearPendingInvoiceFirstAsync()
    {
        // Remove the sensitive per-tab payload first. Keep the persistent marker
        // until last: if cleanup fails, it still blocks accidental duplicate sales.
        await JS.InvokeVoidAsync("sessionStorage.removeItem", PendingInvoiceFirstSessionKey);
        await JS.InvokeVoidAsync("localStorage.removeItem", PendingInvoiceFirstKey);
    }

    private async Task SaveInvoiceFirstDraftAsync(UiSalesInvoiceFormModel model)
    {
        var pending = await ReadPendingInvoiceFirstAsync();
        if (pending is not null && !pending.DraftOnly)
        {
            Snackbar.Error("توجد عملية إتمام بيع سابقة غير محسومة. استخدم استعادة العملية المعلقة أولًا.");
            return;
        }
        if (pending is not null && pending.SourceInvoiceCode != model.InvoiceCode)
        {
            Snackbar.Error($"توجد مسودة معلقة للطلب {pending.Order.OrderCode}. استخدم استعادة المسودة أولًا.");
            return;
        }
        if (pending is null)
        {
            var reserved = await Sales.ReserveCustomerOrderCodeResultAsync(model.InvoiceDate!.Value);
            if (!TryGetApiResult(reserved, out var code) || code is null) return;
            var orderRequest = SalesUiMapper.ToOperationalOrder(model, code.Code);
            var opticalCheck = await Sales.PrevalidateCustomerOrderOpticalAsync(
                new CustomerOrderOpticalPrevalidationRequest(orderRequest.PrescriptionRevisionId, orderRequest.Lines));
            if (!opticalCheck.Succeeded)
            {
                if (opticalCheck.Error is not null) ApiFeedback.Show(opticalCheck.Error);
                else Snackbar.Error("تعذر فحص قياسات العدسات قبل حفظ المسودة.");
                return;
            }
            if (opticalCheck.Value is null)
            {
                Snackbar.Error("لم تصل نتيجة مطابقة العدسات. لم تُحفظ المسودة.");
                return;
            }
            _activeSalesInvoiceEditor?.ShowOpticalValidationIssues(
                opticalCheck.Value.Issues.Select(x => (x.LineNumber, x.Message)).ToArray());
            if (!opticalCheck.Value.IsValid)
            {
                Snackbar.Error("قياسات بعض العدسات لا تطابق الأصناف المختارة. صحح التنبيه تحت البند قبل الحفظ.");
                return;
            }
            pending = new SalesInvoicePendingCheckout(model.InvoiceCode,
                orderRequest, [], Guid.NewGuid().ToString("N"), DraftOnly: true,
                DraftPostingDate: model.PostingDate, DraftSalesEmployeeId: TryGuid(model.SalesEmployeeId));
            await PersistPendingInvoiceFirstAsync(pending);
        }
        else
        {
            var current = SalesUiMapper.ToOperationalOrder(model, pending.Order.OrderCode);
            if (JsonSerializer.Serialize(current) != JsonSerializer.Serialize(pending.Order) ||
                pending.DraftPostingDate != model.PostingDate ||
                pending.DraftSalesEmployeeId != TryGuid(model.SalesEmployeeId))
            {
                Snackbar.Error("تغيرت بيانات المسودة بعد بدء إنشائها. استخدم استعادة المسودة الأصلية قبل أي عملية جديدة.");
                return;
            }
        }
        await ResumeInvoiceFirstDraftAsync(pending);
    }

    private async Task ResumeInvoiceFirstDraftAsync(SalesInvoicePendingCheckout pending)
    {
        if (!pending.DraftOnly || !pending.IsValid())
        {
            Snackbar.Error("مرجع المسودة المعلقة غير صالح.");
            return;
        }
        var orderId = pending.OrderId;
        if (!orderId.HasValue)
        {
            var matches = await Sales.SearchCustomerOrdersAsync(pending.Order.CustomerId,
                pending.Order.OrderCode, 10);
            var existing = matches.FirstOrDefault(x =>
                string.Equals(x.OrderCode, pending.Order.OrderCode, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
                orderId = existing.Id;
            else
            {
                var created = await Sales.CreateCustomerOrderResultAsync(pending.Order);
                if (!TryGetApiResult(created, out var dto) || dto is null)
                {
                    Snackbar.Warning("نتيجة إنشاء الطلب غير محسومة. استخدم استعادة المسودة، ولا تبدأ بيعًا جديدًا.");
                    return;
                }
                orderId = dto.Id;
            }
            pending = pending.WithOrder(orderId.Value);
            await PersistPendingInvoiceFirstAsync(pending);
        }
        var order = await Sales.GetCustomerOrderByIdAsync(orderId.Value);
        if (order is null || !string.Equals(order.OrderCode, pending.Order.OrderCode,
            StringComparison.OrdinalIgnoreCase))
        {
            Snackbar.Error("تعذر التحقق من طلب العميل الأصلي. لم يُنشأ مستند آخر.");
            return;
        }
        var request = new CreateSalesInvoiceFromOrderRequest(
            pending.SourceInvoiceCode, pending.Order.OrderDate,
            pending.DraftPostingDate ?? pending.Order.OrderDate, pending.Order.Notes,
            order.RowVersion, pending.DraftSalesEmployeeId);
        // Replaying this command is safe: the server finds the invoice by CustomerOrderId.
        var result = await Sales.CreateSalesInvoiceFromOrderResultAsync(orderId.Value, request);
        if (!TryGetApiResult(result, out var invoice) || invoice is null)
        {
            Snackbar.Warning("تعذر تأكيد حفظ المسودة. استعد العملية نفسها قبل محاولة إنشاء مستند آخر.");
            return;
        }
        await ClearPendingInvoiceFirstAsync();
        if (ActiveTab is not null)
        {
            _invoiceValidationAttempted.Remove(ActiveTab.TabId);
            var pendingDiscount = (ActiveTab.Model as UiSalesInvoiceFormModel)?.HeaderDiscountInput;
            CompleteSave(ActiveTab, invoice.Id, invoice.InvoiceCode, SalesUiMapper.ToUi(invoice));
            if (!await SaveEnteredInvoiceDiscountAsync(ActiveTab, pendingDiscount)) return;
        }
        Snackbar.Success($"تم حفظ الفاتورة {invoice.InvoiceCode} كمسودة وربطها بطلب العميل {order.OrderCode}، دون تحصيل أو ترحيل.");
        Workspace.NotifyStateChanged();
        await LoadListAsync(SalesEntityType.SalesInvoices);
    }

    private async Task FinishInvoiceFirstSaleAsync(UiSalesInvoiceFormModel model)
    {
        // Never reinterpret a pending sale after an uncertain response.
        var pending = await ReadPendingInvoiceFirstAsync();
        if (pending is not null && pending.SourceInvoiceCode != model.InvoiceCode)
        {
            Snackbar.Error($"توجد عملية بيع سابقة غير محسومة برقم فاتورة مبدئي {pending.SourceInvoiceCode} وطلب {pending.Order.OrderCode}. يجب التحقق منها أولًا من زر استعادة العملية المعلقة.");
            return;
        }
        if (pending is null)
        {
            if (model.PaymentLines.Any(x => !x.IsConfirmed))
            {
                Snackbar.Error("أكد الدفعات أو احذف البنود غير المطلوبة قبل إتمام البيع.");
                return;
            }
            if (!TryBuildPaymentLines(model.PaymentLines, out var payments, out var paymentError) ||
                !ValidateDirectInvoicePaymentPlan(model, payments, out paymentError))
            {
                Snackbar.Error(paymentError ?? "راجع بيانات الدفعات.");
                return;
            }
            var reserved = await Sales.ReserveCustomerOrderCodeResultAsync(model.InvoiceDate!.Value);
            if (!TryGetApiResult(reserved, out var code) || code is null) return;
            var request = SalesUiMapper.ToOperationalOrder(model, code.Code);
            pending = new SalesInvoicePendingCheckout(model.InvoiceCode, request,
                payments, Guid.NewGuid().ToString("N"));
            // Fail closed when browser storage is unavailable.
            await PersistPendingInvoiceFirstAsync(pending);
        }
        else if (!pending.CheckoutSubmitted)
        {
            // No checkout HTTP request has been sent yet. Allow correcting ONLY
            // payment input for the same order; never silently change the order lines.
            var currentOrder = SalesUiMapper.ToOperationalOrder(model, pending.Order.OrderCode);
            if (JsonSerializer.Serialize(currentOrder) != JsonSerializer.Serialize(pending.Order))
            {
                Snackbar.Error("تم إنشاء طلب العميل بالفعل. لتعديل البنود أو خطة السداد افتح الطلب الأصلي بدل إعادة إنشائه من الفاتورة.");
                return;
            }
            if (model.PaymentLines.Any(x => !x.IsConfirmed) ||
                !TryBuildPaymentLines(model.PaymentLines, out var updatedPayments, out var paymentError) ||
                !ValidateDirectInvoicePaymentPlan(model, updatedPayments, out paymentError))
            {
                Snackbar.Error("راجع الدفعات وأكدها قبل إتمام البيع.");
                return;
            }
            pending = pending with { Payments = updatedPayments };
            await PersistPendingInvoiceFirstAsync(pending);
        }
        await ResumeInvoiceFirstSaleAsync(pending);
    }

    private async Task ResumeInvoiceFirstSaleAsync(SalesInvoicePendingCheckout pending)
    {
        if (!pending.IsValid())
        {
            Snackbar.Error("بيانات عملية البيع المعلقة غير صالحة.");
            return;
        }
        // Resolve the original order by its visible, unique SO code before creating it.
        // This also covers a committed create whose HTTP response was lost.
        var orderId = pending.OrderId;
        if (!orderId.HasValue)
        {
            var matches = await Sales.SearchCustomerOrdersAsync(pending.Order.CustomerId,
                pending.Order.OrderCode, 10);
            var existing = matches.FirstOrDefault(x => string.Equals(x.OrderCode,
                pending.Order.OrderCode, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
                orderId = existing.Id;
            else
            {
                var created = await Sales.CreateCustomerOrderResultAsync(pending.Order);
                if (!TryGetApiResult(created, out var dto) || dto is null)
                {
                    Snackbar.Warning("لم تتأكد نتيجة إنشاء طلب العميل. استخدم استعادة العملية المعلقة، ولا تُنشئ بيعًا جديدًا.");
                    return;
                }
                orderId = dto.Id;
            }
            pending = pending.WithOrder(orderId.Value);
            await PersistPendingInvoiceFirstAsync(pending);
        }

        var context = await Checkout.GetCheckoutContextAsync(orderId.Value);
        if (context is null)
        {
            Snackbar.Error("تعذر تحميل طلب العميل المرتبط بالبيع.");
            return;
        }
        if (!string.Equals(context.Order.OrderCode, pending.Order.OrderCode, StringComparison.OrdinalIgnoreCase))
        {
            Snackbar.Error("الطلب المستعاد لا يطابق رقم الطلب المحجوز. أُوقفت العملية حمايةً للبيانات.");
            return;
        }
        // The server is authoritative for amounts, exchange rates and outstanding balance.
        if (pending.Payments.Count > 0 && context.SalesInvoiceId is null &&
            context.Order.Status == CustomerOrderStatus.Draft)
        {
            var preview = await Checkout.PreviewPaymentsAsync(orderId.Value, pending.Payments);
            if (preview is null)
            {
                Snackbar.Error("تعذر التحقق من سعر الصرف للدفعات. يمكنك استعادة العملية بنفس البيانات.");
                return;
            }
            var amount = preview.PaidBaseAmount;
            var required = preview.RequiredBaseAmount;
            if (pending.Order.PaymentPlan == SalesPaymentPlan.FullNow && Math.Abs(amount - required) > 0.0001m ||
                pending.Order.PaymentPlan == SalesPaymentPlan.PartialNow && (amount <= 0m || amount >= required))
            {
                Snackbar.Error("المبلغ المدخل لا يطابق خطة السداد وفق سعر الصرف المعتمد. الطلب محفوظ ولم يُنفذ تحصيل؛ راجع العملية المعلقة.");
                return;
            }
        }

        // Commit the exact request snapshot before making a potentially irreversible
        // financial call. Subsequent retries must replay this unchanged payload.
        if (!pending.CheckoutSubmitted)
        {
            pending = pending with { CheckoutSubmitted = true };
            await PersistPendingInvoiceFirstAsync(pending);
        }
        var checkoutRequest = new CheckoutCustomerOrderRequest(orderId.Value,
            pending.Order.PaymentPlan, pending.Payments, [], context.Order.RowVersion,
            pending.CheckoutKey);
        var resultCall = await Checkout.CheckoutResultAsync(orderId.Value, checkoutRequest);
        if (!TryGetApiResult(resultCall, out var result) || result is null)
        {
            Snackbar.Warning("نتيجة إتمام البيع غير محسومة. لا تضغط بيع جديد؛ استخدم استعادة العملية المعلقة بنفس بيانات الطلب.");
            return;
        }
        await ClearPendingInvoiceFirstAsync();
        Snackbar.Success(string.IsNullOrWhiteSpace(result.InvoiceCode)
            ? $"تم تسجيل الطلب {result.OrderCode} للمتابعة؛ لم تُصدر فاتورة بعد لعدم اكتمال المتطلبات."
            : $"تم إتمام البيع وإنشاء الفاتورة {result.InvoiceCode} والطلب {result.OrderCode}.");
        if (result.SalesInvoiceId.HasValue)
            Navigation.NavigateTo($"/sales/invoices?invoiceId={result.SalesInvoiceId.Value:D}");
        else
            Navigation.NavigateTo($"/sales/order-tracking?orderId={orderId.Value:D}");
    }

    private async Task RecoverInvoiceFirstAsync(MouseEventArgs _)
    {
        if (ActiveTab?.IsSaving == true) return;
        try
        {
            var pending = await ReadPendingInvoiceFirstAsync();
            if (pending is null)
            {
                Snackbar.Warning("لا توجد عملية بيع معلقة في هذا المتصفح.");
                return;
            }
            ActiveTab!.IsSaving = true;
            if (pending.DraftOnly)
                await ResumeInvoiceFirstDraftAsync(pending);
            else
                await ResumeInvoiceFirstSaleAsync(pending); // legacy pending Checkout
        }
        catch (InvalidOperationException)
        {
            try { await ResolveLostInvoiceFirstSessionAsync(); }
            catch { Snackbar.Error("تعذر التحقق من عملية البيع المحفوظة. لا تنشئ عملية جديدة حتى مراجعة الطلب."); }
        }
        catch (Exception)
        {
            Snackbar.Error("تعذر التحقق من العملية المعلقة؛ تحقق من اتصال API وتخزين المتصفح ولا تنشئ طلبًا جديدًا.");
        }
        finally
        {
            if (ActiveTab is not null) ActiveTab.IsSaving = false;
            Workspace.NotifyStateChanged();
        }
    }

    private async Task ResolveLostInvoiceFirstSessionAsync()
    {
        var marker = await ReadPendingInvoiceFirstMarkerAsync();
        if (marker is null) return;
        var orders = await Sales.SearchCustomerOrdersAsync(marker.CustomerId, marker.OrderCode, 10);
        var existing = orders.FirstOrDefault(x => string.Equals(x.OrderCode, marker.OrderCode,
            StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            Snackbar.Error($"يوجد حجز سابق للطلب {marker.OrderCode}، لكن لم يثبت إنشاؤه. راجع الخادم قبل إنشاء طلب جديد.");
            return;
        }
        var context = await Checkout.GetCheckoutContextAsync(existing.Id);
        if (context?.SalesInvoiceId is Guid invoiceId)
        {
            await ClearPendingInvoiceFirstAsync();
            Snackbar.Success($"وجدنا الفاتورة المرتبطة بالطلب {marker.OrderCode}.");
            Navigation.NavigateTo($"/sales/invoices?invoiceId={invoiceId:D}");
        }
        else
        {
            Snackbar.Warning($"تم العثور على الطلب {marker.OrderCode}. افحص حالته قبل استكمال البيع؛ بيانات الدفع السابقة لم تعد متاحة في هذا التبويب.");
            Navigation.NavigateTo($"/sales/order-tracking?orderId={existing.Id:D}");
        }
    }

    private static void CompleteSave(SalesWorkspaceTabState tab, Guid id, string title, object model)
    {
        if (tab.Model is UiSalesInvoiceFormModel before && model is UiSalesInvoiceFormModel after && after.Status is "Draft" or "Confirmed")
            after.PaymentLines = before.PaymentLines;
        tab.CompleteSave(id, title, model);
    }

    private bool ValidatePrescriptionLines(
        IReadOnlyList<UiSalesLineModel> lines,
        string? headerPrescriptionRevisionId)
    {
        foreach (var line in lines.Where(x => x.PrescriptionRequired))
        {
            var item = string.IsNullOrWhiteSpace(line.ProductDisplay)
                ? $"السطر {line.LineNumber}"
                : $"السطر {line.LineNumber} - {line.ProductDisplay}";

            if (!Enum.TryParse<EyeSide>(line.PrescriptionEye, true, out _))
            {
                Snackbar.Error($"يجب تحديد العين (OD أو OS) لـ{item}.");
                return false;
            }

            var usesManualMeasurements = string.Equals(
                line.OpticalMeasurementSource,
                "Manual",
                StringComparison.OrdinalIgnoreCase);

            if (!usesManualMeasurements)
            {
                var hasRevision = Guid.TryParse(line.PrescriptionRevisionId, out var lineRevisionId) && lineRevisionId != Guid.Empty
                    || Guid.TryParse(headerPrescriptionRevisionId, out var headerRevisionId) && headerRevisionId != Guid.Empty;

                if (!hasRevision)
                {
                    Snackbar.Error($"اختر وصفة محفوظة لـ{item} أو غيّر مصدر القياسات إلى إدخال يدوي.");
                    return false;
                }
            }
        }

        return true;
    }

    private bool RequireGuid(string value, string message)
    {
        if (Guid.TryParse(value, out var id) && id != Guid.Empty) return true;
        Snackbar.Error(message);
        return false;
    }

    private Task MarkDirtyAsync() { if (ActiveTab is not null) { ActiveTab.IsDirty = true; Workspace.NotifyStateChanged(); } return Task.CompletedTask; }
    private Task BeginEditAsync(MouseEventArgs _) { ActiveTab?.BeginEdit(); ClearMessages(); Workspace.NotifyStateChanged(); return Task.CompletedTask; }

    private async Task CancelEditAsync(MouseEventArgs _)
    {
        if (ActiveTab is null) return;
        if (ActiveTab.IsDirty && !await Dialogs.ConfirmAsync("إلغاء التعديلات", "ستفقد التعديلات غير المحفوظة. هل تريد المتابعة؟", AlertTone.Warning, "متابعة", "رجوع")) return;
        await ReloadActiveEntityAsync();
    }

    private async Task ReloadActiveEntityAsync()
    {
        if (ActiveTab is null || !ActiveTab.EntityId.HasValue) return;
        var id = ActiveTab.EntityId.Value;
        try
        {
            switch (ActiveTab.EntityType)
            {
                case SalesEntityType.Prescriptions: var p = await Sales.GetPrescriptionByIdAsync(id); if (p is not null) ActiveTab.Model = SalesUiMapper.ToUi(p); break;
                case SalesEntityType.CustomerOrders: var o = await Sales.GetCustomerOrderByIdAsync(id); if (o is not null) ActiveTab.Model = SalesUiMapper.ToUi(o); break;
                case SalesEntityType.SalesInvoices: var i = await Sales.GetSalesInvoiceByIdAsync(id); if (i is not null) ActiveTab.Model = SalesUiMapper.ToUi(i); break;
            }
            ActiveTab.CancelEdit(); ActiveTab.IsInitialized = true; ClearMessages(); Workspace.NotifyStateChanged();
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
    }

    private Task OpenCheckoutAsync(MouseEventArgs _)
    {
        if (ActiveTab?.Model is not UiCustomerOrderFormModel order || !order.Id.HasValue)
            return Task.CompletedTask;
        if (OrderBusy || order.Status is "Draft" or "Cancelled" or "Completed" || !EnsureSaved(ActiveTab))
            return Task.CompletedTask;

        _orderCheckoutId = order.Id;
        return Task.CompletedTask;
    }

    private async Task CancelOrderAsync(MouseEventArgs _)
    {
        if (ActiveTab?.Model is not UiCustomerOrderFormModel m || !m.Id.HasValue) return;
        if (!CanCancelOrder(m.Status))
        {
            Snackbar.Warning("لا يمكن إلغاء الطلب في حالته الحالية. راجع متابعة الطلب.");
            return;
        }
        if (!await Dialogs.ConfirmAsync("إلغاء الطلب", "قبل الإلغاء، يتحقق النظام من عدم وجود فاتورة غير ملغاة أو عربون فعّال أو أمر معمل نشط أو توريد ملتزم به. إذا وُجد أي منها سيُرفض الإلغاء. عند السماح، تُحرر الحجوزات النشطة. هل تريد المتابعة؟", AlertTone.Warning, "إلغاء الطلب", "رجوع")) return;
        var call = await Sales.CancelCustomerOrderResultAsync(m.Id.Value, new CancelCustomerOrderRequest(m.RowVersion));
        if (!TryGetApiResult(call, out var dto)) return;
        if (dto is not null) ActiveTab.Model = SalesUiMapper.ToUi(dto);
        Snackbar.Success("تم إلغاء الطلب.");
        Workspace.NotifyStateChanged();
        await LoadListAsync(SalesEntityType.CustomerOrders);
    }

    private async Task ConfirmInvoiceAsync(MouseEventArgs _)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel m || !m.Id.HasValue || !EnsureSaved(ActiveTab))
            return;

        ClearMessages();
        try
        {
            // Expected credit-limit failures are checked without throwing a business exception.
            // The POST confirm request is sent only when the invoice is currently eligible.
            var validation = await Sales.PreValidateSalesInvoiceConfirmationAsync(m.Id.Value);
            if (validation is null)
            {
                Snackbar.Error("تعذر فحص جاهزية تأكيد الفاتورة.");
                Workspace.NotifyStateChanged();
                return;
            }

            if (!validation.CanConfirm)
            {
                var issue = validation.Issues.FirstOrDefault();
                var message = issue is null
                    ? "الفاتورة غير جاهزة للتأكيد."
                    : SalesApiErrorPresenter.GetMessage(
                        new OAS.Contracts.Common.Errors.ApiError
                        {
                            Code = issue.Code,
                            Message = issue.Message,
                            Status = 409
                        },
                        issue.Message);
                Snackbar.Error(message);
                Workspace.NotifyStateChanged();
                return;
            }

            var confirmCall = await Sales.ConfirmSalesInvoiceResultAsync(
                m.Id.Value,
                new ConfirmSalesInvoiceRequest(m.RowVersion));
            if (!TryGetApiResult(confirmCall, out var dto)) return;

            if (dto is not null)
                CompleteSave(ActiveTab, dto.Id, dto.InvoiceCode, SalesUiMapper.ToUi(dto));

            if (dto?.Status.ToString() == "Draft")
                Snackbar.Warning("الفاتورة ما زالت مسودة؛ راجع حالة التأكيد.");
            else
                Snackbar.Success("تم تأكيد الفاتورة. أصبحت الحقول المالية الحرجة للقراءة فقط.");
            Workspace.NotifyStateChanged();
            await LoadListAsync(SalesEntityType.SalesInvoices);
        }
        catch (ApiClientException ex)
        {
            // Backend validation remains the final guard for concurrency and external API callers.
            ApiFeedback.Show(ex.Error);
            Workspace.NotifyStateChanged();
        }
    }

    private async Task CancelInvoiceAsync(MouseEventArgs _)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel m || !m.Id.HasValue) return;
        if (!await Dialogs.ConfirmAsync("إلغاء الفاتورة", "سيتم إلغاء الفاتورة قبل الترحيل وتحرير الحجوزات النشطة. هل تريد المتابعة؟", AlertTone.Warning, "إلغاء الفاتورة", "رجوع")) return;
        var call = await Sales.CancelSalesInvoiceResultAsync(m.Id.Value, new CancelSalesInvoiceRequest(m.RowVersion));
        if (!TryGetApiResult(call, out var dto)) return;
        if (dto is not null) ActiveTab.Model = SalesUiMapper.ToUi(dto);
        Snackbar.Success("تم إلغاء الفاتورة.");
        Workspace.NotifyStateChanged();
        await LoadListAsync(SalesEntityType.SalesInvoices);
    }

    private async Task PostInvoiceAsync(MouseEventArgs _)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel m || !m.Id.HasValue || !EnsureSaved(ActiveTab)) return;
        ClearMessages();
        _postingInvoice = true;
        try
        {
            var validation = await Sales.PreValidateSalesInvoicePostingAsync(m.Id.Value);
            if (validation is null)
            {
                Snackbar.Error("تعذر فحص جاهزية الترحيل.");
                return;
            }

            m.PostingIssues = validation.Issues.Select(x => SalesApiErrorPresenter.GetMessage(new OAS.Contracts.Common.Errors.ApiError { Code = x.Code, Message = x.Message, Status = 409 }, x.Message)).ToList();
            if (!validation.CanPost)
            {
                Snackbar.Error(m.PostingIssues.FirstOrDefault() ?? "الفاتورة غير جاهزة للترحيل.");
                Workspace.NotifyStateChanged();
                return;
            }

            if (m.PaymentLines.Count > 0)
            {
                await RefreshInvoicePaymentRatesAsync();
                var allocationError = InvoiceAllocationPlanError(m.PaymentLines);
                if (allocationError is not null)
                {
                    Snackbar.Error(allocationError);
                    return;
                }
            }

            if (!TryBuildDirectInvoicePayments(m, out var paymentLines, out var paymentError))
            {
                Snackbar.Error(paymentError!);
                return;
            }

            if (!ValidateDirectInvoicePaymentPlan(m, paymentLines, out var planError))
            {
                Snackbar.Error(planError!);
                return;
            }
            var confirmationText = paymentLines.Count > 0
                ? "سيتم ترحيل الفاتورة وإنشاء سند قبض مستقل للدفعة. إذا لم تتوفر المواد، يؤجل الصرف المخزني حتى اكتمال التوريد. هل تريد المتابعة؟"
                : "سيتم ترحيل الفاتورة دون تحصيل الآن. يؤجل الصرف المخزني عند نقص المواد. هل تريد المتابعة؟";

            if (!await Dialogs.ConfirmAsync("ترحيل فاتورة المبيعات", confirmationText, AlertTone.Warning, "ترحيل", "رجوع")) return;
            var postCall = await Sales.PostSalesInvoiceResultAsync(
                m.Id.Value,
                new PostSalesInvoiceRequest(m.RowVersion) { PaymentLines = paymentLines });
            if (!TryGetApiResult(postCall, out var postingResult)) return;
            var dto = await Sales.GetSalesInvoiceByIdAsync(m.Id.Value);
            if (dto is not null) ActiveTab.Model = SalesUiMapper.ToUi(dto);
            Snackbar.Success(!string.IsNullOrWhiteSpace(postingResult?.ReceiptVoucherNumber)
                ? $"تم ترحيل الفاتورة وإنشاء سند القبض {postingResult.ReceiptVoucherNumber} وتخصيص الدفعات."
                : "تم ترحيل الفاتورة بنجاح.");
            Workspace.NotifyStateChanged();
            await LoadListAsync(SalesEntityType.SalesInvoices);
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
        catch { ApiFeedback.ShowUnexpected(); }
        finally { _postingInvoice = false; Workspace.NotifyStateChanged(); }
    }

    private static bool TryBuildDirectInvoicePayments(
        UiSalesInvoiceFormModel invoice,
        out IReadOnlyList<CheckoutPaymentLineRequest> payments,
        out string? error)
        => TryBuildPaymentLines(invoice.PaymentLines, out payments, out error);

    private static bool TryBuildPaymentLines(
        IEnumerable<UiCheckoutPaymentLineModel> paymentLines,
        out IReadOnlyList<CheckoutPaymentLineRequest> payments,
        out string? error)
    {
        var result = new List<CheckoutPaymentLineRequest>();
        foreach (var line in paymentLines.Where(x => x.Amount > 0m))
        {
            if (!Enum.TryParse<PaymentMethod>(line.PaymentMethod, true, out var method))
            {
                payments = [];
                error = "طريقة دفع غير صحيحة.";
                return false;
            }

            if (!Guid.TryParse(line.CurrencyId, out var currencyId))
            {
                payments = [];
                error = "يجب تحديد عملة كل دفعة.";
                return false;
            }

            if (method == PaymentMethod.Cash && !TryGuid(line.CashAccountId).HasValue)
            {
                payments = [];
                error = "يجب اختيار الصندوق للدفع النقدي.";
                return false;
            }

            if ((method is PaymentMethod.Card or PaymentMethod.BankTransfer or PaymentMethod.Cheque) && !TryGuid(line.BankAccountId).HasValue)
            {
                payments = [];
                error = "يجب اختيار الحساب البنكي لطريقة الدفع المحددة.";
                return false;
            }

            if (method == PaymentMethod.Cheque && string.IsNullOrWhiteSpace(line.ReferenceNumber))
            {
                payments = [];
                error = "رقم الشيك مطلوب.";
                return false;
            }

            if (method == PaymentMethod.Other && !TryGuid(line.SettlementAccountId).HasValue)
            {
                payments = [];
                error = "يجب تحديد حساب التسوية لطريقة الدفع الأخرى.";
                return false;
            }

            result.Add(new CheckoutPaymentLineRequest(
                method, currencyId, line.Amount, TryGuid(line.CashAccountId), TryGuid(line.BankAccountId),
                line.ReferenceNumber, line.ReferenceDate, line.Description)
            { SettlementAccountId = TryGuid(line.SettlementAccountId) });
        }

        payments = result;
        error = null;
        return true;
    }

    private async Task<UiSalesInvoiceCollectionDialog.CollectionPreviewModel> PreviewInvoiceCollectionDialogAsync(
        IReadOnlyList<UiCheckoutPaymentLineModel> lines, CancellationToken ct)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel invoice || !invoice.Id.HasValue)
            return new(false, 0m, 0m, 0m, "", "لم تُحدّد فاتورة للتحصيل.");
        if (!TryBuildPaymentLines(lines, out var payments, out var error))
            return new(false, 0m, 0m, 0m, "", error ?? "راجع بيانات الدفعات.");
        var result = await Sales.PreviewSalesInvoiceCollectionAsync(invoice.Id.Value,
            new CollectSalesInvoicePaymentRequest(payments), ct);
        return result is null
            ? new(false, 0m, 0m, 0m, "", "تعذر استلام نتيجة معاينة التحصيل.")
            : new(result.CanCollect, result.RequestedBaseAmount, result.OutstandingBaseAmount,
                result.ExpectedRemainingBaseAmount, result.BaseCurrencyCode, result.Message);
    }

    private async Task CollectInvoicePaymentAsync(MouseEventArgs _)
    {
        if (_isCollectingInvoicePayment || ActiveTab?.Model is not UiSalesInvoiceFormModel invoice || !invoice.Id.HasValue)
            return;

        var pending = await ReadPendingInvoiceCollectionAsync(invoice.Id.Value);
        if (pending is not null)
        {
            await RecoverPendingInvoiceCollectionAsync(invoice, pending);
            return;
        }

        if (!string.Equals(invoice.Status, "Posted", StringComparison.OrdinalIgnoreCase))
        {
            Snackbar.Info("يجب ترحيل الفاتورة قبل تحصيل دفعات لاحقة.");
            return;
        }

        if (invoice.OutstandingAmount <= 0.0001m)
        {
            Snackbar.Info(invoice.ReturnedAmount > 0.0001m
                ? "هذه الفاتورة مسواة بمرتجع مبيعات ولا يوجد رصيد متبقٍ للتحصيل."
                : "لا يوجد مبلغ متبقٍ للتحصيل على الفاتورة.");
            return;
        }

        var dialogResult = await Dialogs.ShowAsync<UiSalesInvoiceCollectionDialog>(
            $"تحصيل دفعة - {invoice.InvoiceCode}",
            new Dictionary<string, object>
            {
                [nameof(UiSalesInvoiceCollectionDialog.InvoiceCode)] = invoice.InvoiceCode,
                [nameof(UiSalesInvoiceCollectionDialog.PreviewCollectionAsync)] =
                    new Func<IReadOnlyList<UiCheckoutPaymentLineModel>, CancellationToken, Task<UiSalesInvoiceCollectionDialog.CollectionPreviewModel>>(PreviewInvoiceCollectionDialogAsync),
                [nameof(UiSalesInvoiceCollectionDialog.CurrencyId)] = invoice.CurrencyId,
                [nameof(UiSalesInvoiceCollectionDialog.CurrencyCode)] = invoice.CurrencyCode,
                [nameof(UiSalesInvoiceCollectionDialog.InvoiceTotal)] = invoice.TotalAmount,
                [nameof(UiSalesInvoiceCollectionDialog.PaidAmount)] = invoice.PaidAmount,
                [nameof(UiSalesInvoiceCollectionDialog.ReturnedAmount)] = invoice.ReturnedAmount,
                [nameof(UiSalesInvoiceCollectionDialog.OutstandingAmount)] = invoice.OutstandingAmount,
                [nameof(UiSalesInvoiceCollectionDialog.SearchCurrenciesAsync)] = new Func<string, CancellationToken, Task<IReadOnlyList<UiLookupItem>>>(SearchCollectionCurrencyItemsAsync),
                [nameof(UiSalesInvoiceCollectionDialog.SearchCashAccountsAsync)] = new Func<UiCheckoutPaymentLineModel, string, CancellationToken, Task<IReadOnlyList<UiLookupItem>>>(SearchPaymentCashAccountItemsAsync),
                [nameof(UiSalesInvoiceCollectionDialog.SearchBankAccountsAsync)] = new Func<UiCheckoutPaymentLineModel, string, CancellationToken, Task<IReadOnlyList<UiLookupItem>>>(SearchPaymentBankAccountItemsAsync),
                [nameof(UiSalesInvoiceCollectionDialog.SearchSettlementAccountsAsync)] = new Func<string, CancellationToken, Task<IReadOnlyList<UiLookupItem>>>(SearchSettlementAccountItemsAsync)
            });

        if (dialogResult.Cancelled || dialogResult.Value is not UiSalesInvoiceCollectionDialog.CollectionRequestModel collection)
            return;

        if (!TryBuildPaymentLines(collection.PaymentLines, out var paymentLines, out var error))
        {
            Snackbar.Error(error ?? "بيانات التحصيل غير مكتملة.");
            return;
        }

        if (paymentLines.Count == 0)
        {
            Snackbar.Error("أدخل مبلغ تحصيل أكبر من صفر.");
            return;
        }

        // Save the exact request before network submission. Its OperationId is reused
        // after a browser refresh, including when the old response was lost after commit.
        var submission = new SalesInvoicePendingCollection(invoice.Id.Value,
            new CollectSalesInvoicePaymentRequest(paymentLines, Guid.NewGuid()));
        if (!await PersistPendingInvoiceCollectionAsync(submission)) return;
        await SubmitInvoiceCollectionAsync(invoice, submission);
    }

    private async Task RecoverInvoiceCollectionAsync(MouseEventArgs _)
    {
        if (_isCollectingInvoicePayment || ActiveTab?.Model is not UiSalesInvoiceFormModel invoice || !invoice.Id.HasValue)
            return;
        var pending = await ReadPendingInvoiceCollectionAsync(invoice.Id.Value);
        if (pending is null)
        {
            Snackbar.Info("لا توجد عملية تحصيل محفوظة بانتظار التحقق في هذا المتصفح.");
            return;
        }
        await RecoverPendingInvoiceCollectionAsync(invoice, pending);
    }

    private async Task RecoverPendingInvoiceCollectionAsync(
        UiSalesInvoiceFormModel invoice, SalesInvoicePendingCollection pending)
    {
        if (!pending.IsValidFor(invoice.Id!.Value))
        {
            Snackbar.Error("بيانات محاولة التحصيل المعلقة غير صالحة. لا تُنفذ تحصيلًا جديدًا قبل مراجعة سندات هذه الفاتورة.");
            return;
        }
        if (!await Dialogs.ConfirmAsync("التحقق من تحصيل سابق",
                "توجد محاولة تحصيل لم تصل نتيجتها. ستُعاد بالمعرّف والمبالغ نفسهما، ولن ينشئ الخادم سندًا ثانيًا إذا كانت العملية قد تمت. هل تريد التحقق الآن؟",
                AlertTone.Warning, "التحقق بنفس العملية", "رجوع"))
            return;
        await SubmitInvoiceCollectionAsync(invoice, pending);
    }

    private async Task<SalesInvoicePendingCollection?> ReadPendingInvoiceCollectionAsync(Guid invoiceId)
    {
        try
        {
            var raw = await JS.InvokeAsync<string?>("localStorage.getItem",
                SalesInvoicePendingCollection.StorageKey(invoiceId));
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var pending = System.Text.Json.JsonSerializer.Deserialize<SalesInvoicePendingCollection>(raw);
            if (pending is null || !pending.IsValidFor(invoiceId))
            {
                Snackbar.Error("توجد بيانات تحصيل معلقة تالفة. راجع سندات القبض قبل المحاولة من جديد.");
                // Deliberately do not remove uncertain operation data.
                return new SalesInvoicePendingCollection(invoiceId,
                    new CollectSalesInvoicePaymentRequest([], Guid.Empty));
            }
            return pending;
        }
        catch
        {
            Snackbar.Error("تعذر قراءة حالة التحصيل المعلقة من المتصفح. لا تُكرر القبض قبل التحقق من السندات.");
            return new SalesInvoicePendingCollection(invoiceId,
                new CollectSalesInvoicePaymentRequest([], Guid.Empty));
        }
    }

    private async Task<bool> PersistPendingInvoiceCollectionAsync(SalesInvoicePendingCollection pending)
    {
        try
        {
            await JS.InvokeVoidAsync("localStorage.setItem",
                SalesInvoicePendingCollection.StorageKey(pending.InvoiceId),
                System.Text.Json.JsonSerializer.Serialize(pending));
            return true;
        }
        catch
        {
            Snackbar.Error("تعذر حفظ بيانات محاولة التحصيل بشكل آمن في المتصفح. لم يُرسل طلب التحصيل.");
            return false;
        }
    }

    private async Task SubmitInvoiceCollectionAsync(UiSalesInvoiceFormModel invoice,
        SalesInvoicePendingCollection pending)
    {
        if (_isCollectingInvoicePayment || !pending.IsValidFor(invoice.Id!.Value)) return;
        ClearMessages();
        _isCollectingInvoicePayment = true;
        Workspace.NotifyStateChanged();
        try
        {
            var call = await Sales.CollectSalesInvoicePaymentResultAsync(invoice.Id.Value, pending.Request);
            if (!TryGetApiResult(call, out var result) || result is null)
                return; // Preserve exact pending request for future reconciliation/replay.

            var dto = await Sales.GetSalesInvoiceByIdAsync(invoice.Id.Value);
            if (dto is not null && ActiveTab?.Model is UiSalesInvoiceFormModel current && current.Id == invoice.Id)
                ActiveTab.Model = SalesUiMapper.ToUi(dto);
            else
            {
                invoice.PaidAmount = result.PaymentSummary.PaidAmount;
                invoice.ReturnedAmount = result.PaymentSummary.ReturnedAmount;
                invoice.OutstandingAmount = result.PaymentSummary.OutstandingAmount;
            }

            // Clearing after confirmed response is safe; replay with the same key is safe too.
            await JS.InvokeVoidAsync("localStorage.removeItem", SalesInvoicePendingCollection.StorageKey(invoice.Id.Value));
            Snackbar.Success($"تم التحقق من سند القبض {result.ReceiptVoucherNumber} وتخصيصه على الفاتورة.");
            await LoadListAsync(SalesEntityType.SalesInvoices);
        }
        catch (ApiClientException ex)
        {
            ApiFeedback.Show(ex.Error);
        }
        catch
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            _isCollectingInvoicePayment = false;
            Workspace.NotifyStateChanged();
        }
    }

    private static bool ValidateDirectInvoicePaymentPlan(
        UiSalesInvoiceFormModel invoice,
        IReadOnlyList<CheckoutPaymentLineRequest> payments,
        out string? error)
    {
        const decimal tolerance = 0.0001m;
        if (!Enum.TryParse<SalesPaymentPlan>(invoice.PaymentPlan, true, out var plan))
        {
            error = "خطة السداد غير صحيحة.";
            return false;
        }

        var invoiceCurrencyId = TryGuid(invoice.CurrencyId);
        var comparable = invoiceCurrencyId.HasValue && payments.All(x => x.CurrencyId == invoiceCurrencyId.Value);
        var paid = payments.Sum(x => x.Amount);
        var required = invoice.TotalAmount;

        switch (plan)
        {
            case SalesPaymentPlan.FullNow:
                if (payments.Count == 0)
                {
                    error = "خطة الدفع الكامل تتطلب إدخال دفعة تغطي كامل قيمة الفاتورة.";
                    return false;
                }
                if (comparable && Math.Abs(paid - required) > tolerance)
                {
                    error = paid > required + tolerance
                        ? "مبلغ الدفعة يتجاوز كامل قيمة الفاتورة."
                        : "خطة الدفع الكامل تتطلب دفعات تغطي كامل قيمة الفاتورة.";
                    return false;
                }
                break;
            case SalesPaymentPlan.PartialNow:
                if (payments.Count == 0 || paid <= tolerance)
                {
                    error = "أدخل مبلغ الدفع الجزئي أولًا.";
                    return false;
                }
                if (comparable && paid >= required - tolerance)
                {
                    error = paid > required + tolerance
                        ? "مبلغ الدفعة يتجاوز كامل قيمة الفاتورة."
                        : "المبلغ المدخل يغطي كامل قيمة الفاتورة. اختر الدفع الكامل.";
                    return false;
                }
                break;
            case SalesPaymentPlan.AccountCredit:
                if (payments.Count != 0)
                {
                    error = "البيع الآجل لا يقبل دفعات عند الترحيل الأولي.";
                    return false;
                }
                break;
            default:
                error = "خطة السداد غير صحيحة.";
                return false;
        }

        error = null;
        return true;
    }

    private async Task CancelStoredRevisionAsync(UiPrescriptionRevisionModel revision)
    {
        if (!revision.IsCurrent || !revision.IsActive) return;
        var dialog = await Dialogs.ShowAsync<PrescriptionRevisionCancelDialog>("إلغاء الإصدار");
        if (dialog.Cancelled || dialog.Value is not string reason) return;
        await ChangeStoredRevisionAsync(revision, reason);
    }

    private async Task ChangeStoredRevisionAsync(UiPrescriptionRevisionModel revision, string reason)
    {
        if (ActiveTab?.Model is not UiPrescriptionFormModel model || !model.Id.HasValue || !revision.Id.HasValue || !EnsureSaved(ActiveTab)) return;
        var tab = ActiveTab;
        try
        {
            var call = await Sales.SetPrescriptionStatusResultAsync(model.Id.Value,
                new SetPrescriptionStatusRequest(PrescriptionStatus.Cancelled, model.RowVersion)
                { RevisionId = revision.Id, RevisionRowVersion = revision.RowVersion, CancellationReason = reason });
            if (!TryGetApiResult(call, out var dto)) return;
            if (dto is not null) tab.Model = SalesUiMapper.ToUi(dto);
            Workspace.NotifyStateChanged();
            await LoadListAsync(SalesEntityType.Prescriptions);
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
    }

    private Task BeginRevisionAsync(MouseEventArgs _)
    {
        if (ActiveTab?.Model is not UiPrescriptionFormModel model ||
            !model.Id.HasValue)
        {
            return Task.CompletedTask;
        }

        ClearMessages();

        var nextRevisionNumber = model.Revisions.Count == 0
            ? 1
            : model.Revisions.Max(x => x.RevisionNumber) + 1;

        _revisionDrafts[ActiveTab.TabId] = CreateRevisionDraft(nextRevisionNumber);
        _dirtyRevisionDraftTabs.Remove(ActiveTab.TabId);
        Workspace.NotifyStateChanged();
        return Task.CompletedTask;
    }

    private async Task CancelRevisionAsync(MouseEventArgs _)
    {
        if (ActiveTab is null)
            return;

        if (_dirtyRevisionDraftTabs.Contains(ActiveTab.TabId))
        {
            var confirmed = await Dialogs.ConfirmAsync(
                "إلغاء الإصدار الجديد",
                "توجد قياسات غير محفوظة في الإصدار الجديد. هل تريد إلغاءها؟",
                AlertTone.Warning,
                "إلغاء الإصدار",
                "رجوع");

            if (!confirmed)
                return;
        }

        _revisionDrafts.Remove(ActiveTab.TabId);
        _dirtyRevisionDraftTabs.Remove(ActiveTab.TabId);
        ClearMessages();
        Workspace.NotifyStateChanged();
    }

    private Task RevisionDraftChangedAsync()
    {
        if (ActiveTab is null)
            return Task.CompletedTask;

        // في الوصفة الجديدة الإصدار الأول جزء من عملية إنشاء الوصفة نفسها.
        if (ActiveTab.IsNew)
            return MarkDirtyAsync();

        // في الوصفة الموجودة نحفظ الإصدار بعملية مستقلة، فلا نوسّخ بيانات الوصفة الرئيسية.
        _dirtyRevisionDraftTabs.Add(ActiveTab.TabId);
        Workspace.NotifyStateChanged();
        return Task.CompletedTask;
    }

    private async Task SaveRevisionAsync(MouseEventArgs _)
    {
        if (_isSavingRevision ||
            ActiveTab?.Model is not UiPrescriptionFormModel prescription ||
            !prescription.Id.HasValue ||
            ActiveRevisionDraft is not { } revisionDraft)
        {
            return;
        }

        ClearMessages();
        _isSavingRevision = true;
        Workspace.NotifyStateChanged();

        try
        {
            if (_activePrescriptionRevisionEditor?.HasInputErrors == true)
            {
                Snackbar.Error("صحح قياسات العين المميزة بالأحمر قبل حفظ الإصدار.");
                return;
            }
            if (!ValidateRevisionDraft(revisionDraft)) return;
            if (!revisionDraft.PrescriptionDate.HasValue || revisionDraft.PrescribedBy?.Length > 150 || revisionDraft.ClinicName?.Length > 150 || revisionDraft.Notes?.Length > 1000)
            { Snackbar.Error("راجع تاريخ الفحص والطبيب والعيادة والملاحظات."); return; }

            var call = await Sales.CreatePrescriptionRevisionResultAsync(
                prescription.Id.Value,
                SalesUiMapper.ToRevisionRequest(
                    revisionDraft,
                    prescription.RowVersion));
            if (!TryGetApiResult(call, out var dto)) return;

            if (dto is not null)
            {
                ActiveTab.Model = SalesUiMapper.ToUi(dto);
                await LoadRelatedPrescriptionDocumentsAsync(dto.Id);
            }

            _revisionDrafts.Remove(ActiveTab.TabId);
            _dirtyRevisionDraftTabs.Remove(ActiveTab.TabId);
            Snackbar.Success("تم حفظ الإصدار الجديد وأصبح هو الإصدار الحالي للوصفة.");
            Workspace.NotifyStateChanged();
            await LoadListAsync(SalesEntityType.Prescriptions);
        }
        catch (ApiClientException ex)
        {
            ApiFeedback.Show(ex.Error);
        }
        catch
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            _isSavingRevision = false;
            Workspace.NotifyStateChanged();
        }
    }

    private static UiPrescriptionRevisionModel CreateRevisionDraft(int revisionNumber) => new()
    {
        RevisionNumber = revisionNumber,
        EffectiveDate = DateOnly.FromDateTime(DateTime.Today),
        Eyes =
        [
            new UiPrescriptionEyeModel
            {
                Eye = EyeSide.RightOD.ToString(),
                EyeText = SalesArabicPresenter.EyeText(EyeSide.RightOD)
            },
            new UiPrescriptionEyeModel
            {
                Eye = EyeSide.LeftOS.ToString(),
                EyeText = SalesArabicPresenter.EyeText(EyeSide.LeftOS)
            }
        ]
    };

    private bool ValidateRevisionDraft(UiPrescriptionRevisionModel revision)
    {
        if (!revision.EffectiveDate.HasValue)
        {
            Snackbar.Error("يجب تحديد تاريخ سريان الإصدار.");
            return false;
        }

        if (revision.Eyes.Count == 0)
        {
            Snackbar.Error("يجب إضافة بيانات عين واحدة على الأقل.");
            return false;
        }

        if (revision.Eyes
            .GroupBy(x => x.Eye, StringComparer.OrdinalIgnoreCase)
            .Any(group => group.Count() > 1))
        {
            Snackbar.Error("لا يمكن تكرار نفس العين داخل الإصدار.");
            return false;
        }

        if (revision.Eyes.Any(x => x.Axis is < 0 or > 180))
        {
            Snackbar.Error("قيمة Axis يجب أن تكون بين 0 و180.");
            return false;
        }

        if (revision.Eyes.Any(x => x.ADD < 0 || x.Prism < 0))
        {
            Snackbar.Error("قيم ADD وPrism لا يمكن أن تكون سالبة.");
            return false;
        }

        if (revision.Eyes.Any(x => x.PD is <= 0 || x.MonocularPD is <= 0 || x.FittingHeight is <= 0))
        {
            Snackbar.Error("قيم PD وMono PD وFitting Height يجب أن تكون أكبر من صفر عند إدخالها.");
            return false;
        }

        return true;
    }

    private bool EnsureSaved(SalesWorkspaceTabState tab)
    {
        if (!tab.IsDirty) return true;
        Snackbar.Info("توجد تعديلات غير محفوظة. احفظ المستند قبل تنفيذ الإجراء.");
        return false;
    }

    private async Task SelectTabAsync(Guid tabId)
    {
        if (InvoiceOperationBusy || OrderBusy) return;
        var tab = Workspace.FindTab(tabId); if (tab is null) return;
        Workspace.ActiveTabId = tabId; Workspace.NotifyStateChanged();
        if (tab.EntityType != Section) Navigation.NavigateTo(RouteFor(tab.EntityType));
        else if (tab.EntityType == SalesEntityType.CustomerOrders && tab.EntityId is Guid orderId) await RefreshOrderPaymentAsync(orderId);
    }

    private async Task CloseTabAsync(Guid tabId)
    {
        if (InvoiceOperationBusy || OrderBusy) return;
        var tab = Workspace.FindTab(tabId); if (tab is null || !tab.CanClose) return;
        var hasUnsavedRevision = _dirtyRevisionDraftTabs.Contains(tabId);
        if ((tab.IsDirty || hasUnsavedRevision) &&
            !await Dialogs.ConfirmAsync(
                "إغلاق التبويب",
                hasUnsavedRevision
                    ? "يوجد إصدار جديد غير محفوظ في هذا التبويب. هل تريد إغلاقه؟"
                    : "يوجد تغييرات غير محفوظة في هذا التبويب. هل تريد إغلاقه؟",
                AlertTone.Warning,
                "إغلاق",
                "رجوع"))
        {
            return;
        }

        _revisionDrafts.Remove(tabId);
        _dirtyRevisionDraftTabs.Remove(tabId);
        Workspace.RemoveTab(tabId);
        if (Section == SalesEntityType.SalesInvoices && (ActiveTab?.IsListTab != false || ActiveTab.EntityType != Section))
        {
            var remaining = Workspace.Tabs.LastOrDefault(x => x.EntityType == Section && !x.IsListTab);
            if (remaining is not null) { Workspace.ActiveTabId = remaining.TabId; Workspace.NotifyStateChanged(); }
            else if (!_closingInvoiceTabs) await NewAsync(default!);
        }
        else if (Section == SalesEntityType.CustomerOrders && ActiveTab?.EntityType != Section) Workspace.OpenOrActivateListTab(Section);
    }

    private async Task CloseOtherTabsAsync(Guid keepId)
    {
        foreach (var tab in Workspace.Tabs.Where(x => x.TabId != keepId && x.CanClose && (Section != SalesEntityType.SalesInvoices || x.EntityType == Section)).ToArray()) await CloseTabAsync(tab.TabId);
    }
    private async Task CloseAllTabsAsync()
    {
        _closingInvoiceTabs = Section == SalesEntityType.SalesInvoices;
        try { foreach (var tab in Workspace.Tabs.Where(x => x.CanClose && (Section != SalesEntityType.SalesInvoices || x.EntityType == Section)).ToArray()) await CloseTabAsync(tab.TabId); }
        finally { _closingInvoiceTabs = false; }
        if (Section == SalesEntityType.SalesInvoices && ActiveTab?.IsListTab != false) await NewAsync(default!);
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchCustomerItemsAsync(string q, CancellationToken ct)
    {
        var rows = await Sales.SearchCustomersAsync(q, 20, ct); foreach (var x in rows) _customers[x.Id] = x;
        return rows.Select(x => new UiLookupItem(x.Id.ToString(), $"{x.CustomerCode} - {x.NameAr}", string.Join(" • ", new[] { x.AccountCode, x.Mobile }.Where(s => !string.IsNullOrWhiteSpace(s))), "fa-regular fa-user", !x.IsActive)).ToArray();
    }
    private async Task<IReadOnlyList<UiLookupItem>> SearchEmployeeItemsAsync(string q, CancellationToken ct)
    {
        var page = await Employees.GetPageAsync(new PageRequest { PageNumber = 1, PageSize = 50, Search = q }, ct);
        foreach (var employee in page.Items) _employees[employee.Id] = employee;
        return page.Items.Select(employee => new UiLookupItem(
            employee.Id.ToString(),
            $"{employee.EmployeeCode} - {employee.DisplayName}",
            string.Join(" • ", new[] { employee.JobTitleName, employee.IsCommissionEligible ? "مؤهل للعمولة" : null }.Where(value => !string.IsNullOrWhiteSpace(value))),
            "fa-solid fa-user-tie",
            !employee.IsActive)).ToArray();
    }
    private async Task<IReadOnlyList<UiLookupItem>> SearchPrescriptionRevisionItemsAsync(string q, CancellationToken ct)
    {
        Guid? customerId = ActiveTab?.Model switch
        {
            UiCustomerOrderFormModel o => TryGuid(o.CustomerId),
            UiSalesInvoiceFormModel i => TryGuid(i.CustomerId),
            _ => null
        };
        var rows = await Sales.SearchPrescriptionsAsync(customerId, q, 20, ct);
        var result = new List<UiLookupItem>();
        foreach (var x in rows.Where(x => x.CurrentRevisionId.HasValue))
        {
            var rev = new SalesPrescriptionRevisionLookupDto(x.CurrentRevisionId!.Value, x.Id, x.PrescriptionCode, x.CurrentRevisionNumber ?? 0, x.PrescriptionDate, true, x.IsActive);
            _revisions[rev.Id] = rev; result.Add(new UiLookupItem(rev.Id.ToString(), $"{x.PrescriptionCode} / إصدار {rev.RevisionNumber}", x.PrescriptionDate.ToString("yyyy-MM-dd"), "fa-solid fa-glasses", !x.IsActive));
        }
        return result;
    }
    private Task<IReadOnlyList<UiLookupItem>> SearchLinePrescriptionItemsAsync(UiSalesLineModel _, string q, CancellationToken ct) => SearchPrescriptionRevisionItemsAsync(q, ct);
    private async Task<IReadOnlyList<UiLookupItem>> SearchCurrencyItemsAsync(
        string q,
        CancellationToken ct)
    {
        var date = ActiveTab?.Model switch
        {
            UiCustomerOrderFormModel order => order.OrderDate,
            UiSalesInvoiceFormModel invoice => invoice.InvoiceDate,
            _ => null
        } ?? DateOnly.FromDateTime(DateTime.Today);

        var rows = await Sales.SearchCurrenciesAsync(date, q, 20, ct);

        foreach (var currency in rows)
            _currencies[currency.Id] = currency;

        return rows.Select(currency =>
        {
            var disabled =
                !currency.IsActive ||
                !currency.HasEffectiveExchangeRate;

            string secondaryText;

            if (!currency.IsActive)
            {
                secondaryText = "العملة غير نشطة";
            }
            else if (!currency.HasEffectiveExchangeRate)
            {
                secondaryText =
                    currency.AvailabilityMessage
                    ?? $"لا يوجد سعر صرف فعال حتى {date:yyyy-MM-dd}";
            }
            else if (currency.IsBaseCurrency)
            {
                secondaryText =
                    string.IsNullOrWhiteSpace(currency.Symbol)
                        ? "العملة الأساسية • سعر الصرف: 1"
                        : $"{currency.Symbol} • العملة الأساسية • سعر الصرف: 1";
            }
            else
            {
                secondaryText =
                    string.IsNullOrWhiteSpace(currency.Symbol)
                        ? $"السعر: {currency.EffectiveExchangeRate:N4} • تاريخ السعر: {currency.EffectiveRateDate:yyyy-MM-dd}"
                        : $"{currency.Symbol} • السعر: {currency.EffectiveExchangeRate:N4} • تاريخ السعر: {currency.EffectiveRateDate:yyyy-MM-dd}";
            }

            return new UiLookupItem(
                currency.Id.ToString(),
                $"{currency.Code} - {currency.NameAr}",
                secondaryText,
                currency.HasEffectiveExchangeRate
                    ? "fa-solid fa-coins"
                    : "fa-solid fa-triangle-exclamation",
                disabled);
        }).ToArray();
    }
    private async Task<IReadOnlyList<UiLookupItem>> SearchCollectionCurrencyItemsAsync(string q, CancellationToken ct)
    {
        var date = DateOnly.FromDateTime(DateTime.Today);
        var rows = await Sales.SearchCurrenciesAsync(date, q, 20, ct);
        foreach (var currency in rows)
            _currencies[currency.Id] = currency;

        return rows.Select(currency => new UiLookupItem(
            currency.Id.ToString("D"),
            $"{currency.Code} - {currency.NameAr}",
            currency.IsBaseCurrency
                ? "العملة الأساسية"
                : currency.HasEffectiveExchangeRate
                    ? $"سعر التحصيل الحالي: {currency.EffectiveExchangeRate:N4}"
                    : currency.AvailabilityMessage,
            currency.HasEffectiveExchangeRate ? "fa-solid fa-coins" : "fa-solid fa-triangle-exclamation",
            !currency.IsActive || !currency.HasEffectiveExchangeRate)).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchProductTypeItemsAsync(string q, CancellationToken ct)
    {
        var rows = await Sales.SearchProductTypesAsync(q, 30, ct);
        foreach (var x in rows)
            _productTypes[x.Id] = x;

        return rows.Select(x => new UiLookupItem(
            x.Id.ToString(),
            IsUnifiedSalesGrid ? x.Name : $"{x.Code} - {x.Name}",
            IsUnifiedSalesGrid ? null : ProductTypeHint(x),
            ProductTypeIcon(x.SalesLineType),
            !x.IsActive)).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchCategoryItemsAsync(UiSalesLineModel line, string q, CancellationToken ct)
    {
        var productTypeId = TryGuid(line.ProductTypeId);
        if (!productTypeId.HasValue)
            return [];

        var rows = await Sales.SearchProductCategoriesAsync(productTypeId, q, 50, ct);
        foreach (var x in rows)
            _categories[x.Id] = x;

        return rows.Select(x => new UiLookupItem(
            x.Id.ToString(),
            $"{x.Code} - {x.Name}",
            null,
            "fa-solid fa-layer-group",
            !x.IsActive)).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchCashAccountItemsAsync(string q, CancellationToken ct)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel invoice || !Guid.TryParse(invoice.CurrencyId, out var currencyId))
            return [];
        var rows = await Sales.SearchCashAccountsAsync(currencyId, q, 20, ct);
        foreach (var x in rows) _cashAccounts[x.Id] = x;
        return rows.Select(x => new UiLookupItem(x.Id.ToString(), $"{x.Code} - {x.Name}", x.IsDefault ? "الصندوق الافتراضي" : null, "fa-solid fa-cash-register", !x.IsActive)).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchBankAccountItemsAsync(string q, CancellationToken ct)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel invoice || !Guid.TryParse(invoice.CurrencyId, out var currencyId))
            return [];
        var rows = await Sales.SearchBankAccountsAsync(currencyId, q, 20, ct);
        foreach (var x in rows) _bankAccounts[x.Id] = x;
        return rows.Select(x => new UiLookupItem(x.Id.ToString(), $"{x.Code} - {x.BankName} - {x.AccountName}", x.AccountNumber, "fa-solid fa-building-columns", !x.IsActive)).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchPaymentCashAccountItemsAsync(UiCheckoutPaymentLineModel line, string q, CancellationToken ct)
    {
        if (!Guid.TryParse(line.CurrencyId, out var currencyId))
            return [];

        var rows = await Sales.SearchCashAccountsAsync(currencyId, q, 20, ct);
        foreach (var x in rows)
            _cashAccounts[x.Id] = x;

        return rows
            .Where(x => x.IsActive)
            .Select(x => new UiLookupItem(
                x.Id.ToString("D"),
                x.Name,
                x.Code,
                "fa-solid fa-vault"))
            .ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchPaymentBankAccountItemsAsync(UiCheckoutPaymentLineModel line, string q, CancellationToken ct)
    {
        if (!Guid.TryParse(line.CurrencyId, out var currencyId))
            return [];

        var rows = await Sales.SearchBankAccountsAsync(currencyId, q, 20, ct);
        foreach (var x in rows)
            _bankAccounts[x.Id] = x;

        return rows
            .Where(x => x.IsActive)
            .Select(x => new UiLookupItem(
                x.Id.ToString("D"),
                $"{x.BankName} - {x.AccountName}",
                x.AccountNumber,
                "fa-solid fa-building-columns"))
            .ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchSettlementAccountItemsAsync(string q, CancellationToken ct)
    {
        var page = await Accounting.GetAccountsPageAsync(new PageRequest
        {
            PageNumber = 1,
            PageSize = 20,
            Search = string.IsNullOrWhiteSpace(q) ? null : q
        }, ct);

        return page.Items
            .Where(x => x.IsActive && x.IsPostingAccount)
            .Select(x => new UiLookupItem(
                x.Id.ToString("D"),
                $"{x.Code} - {x.NameAr}",
                null,
                "fa-solid fa-book"))
            .ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchProductItemsAsync(UiSalesLineModel line, string q, CancellationToken ct)
    {
        var productTypeId = TryGuid(line.ProductTypeId);
        var categoryId = TryGuid(line.ProductCategoryId);
        if (!productTypeId.HasValue || (!categoryId.HasValue && !IsUnifiedSalesGrid))
            return [];

        if (IsUnifiedSalesGrid && line.LineType == "Lens")
        {
            var url = $"api/sales/lookups/product-variants?productsOnly=true&productTypeId={productTypeId:D}&take=20&search={Uri.EscapeDataString(q ?? string.Empty)}";
            var productRows = await InvoiceEntryApi.GetAsync<IReadOnlyList<SalesProductVariantLookupDto>>(url, ct) ?? [];
            foreach (var row in productRows) { _products[row.Id] = row; _invoiceLensProducts[row.ProductId] = row; }
            return productRows.Select(x => new UiLookupItem(x.ProductId.ToString(), x.ProductName)).ToArray();
        }
        var rows = await Sales.SearchProductVariantsAsync(productTypeId, categoryId, q, 20, ct);
        foreach (var x in rows)
            _products[x.Id] = x;

        return rows.Select(x => new UiLookupItem(
            x.Id.ToString(),
            IsUnifiedSalesGrid ? (string.IsNullOrWhiteSpace(x.VariantName) ? x.ProductName : $"{x.ProductName} - {x.VariantName}") : $"{x.ProductCode} - {x.ProductName}",
            BuildProductLookupHint(x),
            ProductTypeIcon(x.SalesLineType),
            !x.IsActive)).ToArray();
    }
    private async Task<IReadOnlyList<UiLookupItem>> SearchWarehouseItemsAsync(UiSalesLineModel line, string q, CancellationToken ct)
    {
        Guid? variant = IsUnifiedSalesGrid && line.LineType == "Lens"
            ? TryGuid(line.InvoiceResolvedVariantId)
            : TryGuid(line.ProductVariantId);
        var rows = await Sales.SearchWarehousesAsync(variant, q, 20, false, ct); foreach (var x in rows) _warehouses[x.Id] = x;
        return rows.Select(x => new UiLookupItem(x.Id.ToString(), IsUnifiedSalesGrid ? x.Name : $"{x.Code} - {x.Name}", x.AvailableQuantity.HasValue ? $"المتاح: {x.AvailableQuantity:N2}" : null, "fa-solid fa-warehouse", !x.IsActive)).ToArray();
    }
    private async Task PrescriptionCustomerChangedAsync(string? value)
    {
        if (ActiveTab?.Model is not UiPrescriptionFormModel prescription || prescription.Id.HasValue) return;
        var tab = ActiveTab;
        prescription.IsCheckingPrescription = false;
        prescription.PrescriptionLookupFailed = false;
        prescription.ExistingPrescriptionId = null;
        prescription.ExistingPrescriptionRowVersion = null;
        prescription.PrescriptionCode = prescription.ReservedPrescriptionCode ?? prescription.PrescriptionCode;
        if (_revisionDrafts.TryGetValue(tab.TabId, out var draft)) draft.RevisionNumber = 1;
        prescription.CustomerDisplay = Guid.TryParse(value, out var customerId) && _customers.TryGetValue(customerId, out var customer)
            ? $"{customer.CustomerCode} - {customer.NameAr}" : null;
        if (customerId == Guid.Empty) return;
        if (_walkInCustomerId == customerId)
        { Snackbar.Error("لا يمكن إنشاء وصفة لعميل عام. اختر العميل الفعلي."); prescription.CustomerId = string.Empty; prescription.CustomerDisplay = null; return; }
        prescription.IsCheckingPrescription = true;
        Workspace.NotifyStateChanged();
        try
        {
            var existing = await QuickCustomerApi.GetAsync<PrescriptionDto>($"api/sales/prescriptions/by-customer/{customerId:D}");
            if (!ReferenceEquals(tab.Model, prescription) || prescription.CustomerId != value) return;
            if (existing is not null)
            {
                var id = existing.Id;
                prescription.ExistingPrescriptionId = id;
                prescription.ExistingPrescriptionRowVersion = existing.RowVersion;
                prescription.PrescriptionCode = existing.PrescriptionCode;
                if (_revisionDrafts.TryGetValue(tab.TabId, out draft)) draft.RevisionNumber = existing.Revisions.Count == 0 ? 1 : existing.Revisions.Max(x => x.RevisionNumber) + 1;
                Snackbar.Info("للعميل وصفة موجودة. سيتم حفظ الفحص كإصدار جديد بنفس الكود.");
            }
        }
        catch (ApiClientException ex)
        {
            if (prescription.CustomerId == value) { prescription.PrescriptionLookupFailed = true; ApiFeedback.Show(ex.Error); }
        }
        catch
        {
            if (prescription.CustomerId == value) { prescription.PrescriptionLookupFailed = true; ApiFeedback.ShowUnexpected(); }
        }
        finally
        {
            if (prescription.CustomerId == value) { prescription.IsCheckingPrescription = false; Workspace.NotifyStateChanged(); }
        }
    }

    private async Task SelectionChangedAsync(UiSalesSelectionChange change)
    {
        if (ActiveTab?.Model is UiCustomerOrderFormModel order)
        {
            if (change.Field == "Customer" && Guid.TryParse(change.Value, out var cid) && _customers.TryGetValue(cid, out var c))
            {
                order.CustomerCode = c.CustomerCode;
                order.CustomerDisplay = $"{c.CustomerCode} - {c.NameAr}";
            }

            if (change.Field == "Customer") await RefreshOrderPrescriptionAsync(order);

            if (change.Field == "Currency" && Guid.TryParse(change.Value, out var curId) && _currencies.TryGetValue(curId, out var cur))
            {
                var previousRate = order.ExchangeRate;
                RepriceUiForCurrencyChange(
                    order.Lines,
                    previousRate,
                    cur.EffectiveExchangeRate,
                    cur.DecimalPlaces);
                order.Subtotal = ConvertUiCurrency(order.Subtotal, previousRate, cur.EffectiveExchangeRate, cur.DecimalPlaces);
                order.DiscountAmount = ConvertUiCurrency(order.DiscountAmount, previousRate, cur.EffectiveExchangeRate, cur.DecimalPlaces);
                order.TaxAmount = ConvertUiCurrency(order.TaxAmount, previousRate, cur.EffectiveExchangeRate, cur.DecimalPlaces);
                order.TotalAmount = ConvertUiCurrency(order.TotalAmount, previousRate, cur.EffectiveExchangeRate, cur.DecimalPlaces);
                order.CurrencyDisplay = $"{cur.Code} - {cur.NameAr}";
                order.CurrencyCode = cur.Code;
                order.CurrencyDecimalPlaces = cur.DecimalPlaces;
                order.ExchangeRate = cur.EffectiveExchangeRate;
            }

            if (change.Field == "PrescriptionRevision")
            {
                if (Guid.TryParse(change.Value, out var rid) && _revisions.TryGetValue(rid, out var rev))
                {
                    order.PrescriptionCode = rev.PrescriptionCode;
                    order.PrescriptionDisplay = $"{rev.PrescriptionCode} / إصدار {rev.RevisionNumber}";
                }
                else
                {
                    order.PrescriptionCode = string.Empty;
                    order.PrescriptionDisplay = null;
                }

                // عند تغيير وصفة رأس الطلب لا نحتفظ بمرجع Revision قديم داخل أسطر العدسات.
                // الـApplication سيربط Revision الرأس فقط بالأسطر التي تحتاج وصفة فعليًا.
                foreach (var line in order.Lines.Where(x => x.PrescriptionRequired &&
                    !string.Equals(x.OpticalMeasurementSource, "Manual", StringComparison.OrdinalIgnoreCase)))
                {
                    line.PrescriptionRevisionId = string.Empty;
                    line.PrescriptionRevisionDisplay = null;
                }
            }
        }
        else if (ActiveTab?.Model is UiSalesInvoiceFormModel invoice)
        {
            if (change.Field == "Customer" && !Guid.TryParse(change.Value, out _))
            {
                invoice.CustomerCode = string.Empty; invoice.CustomerDisplay = null; invoice.PrescriptionRevisionId = string.Empty; invoice.PrescriptionCode = string.Empty;
                _invoicePrescriptions[invoice] = null;
                foreach (var line in invoice.Lines.Where(x => x.LineType == "Lens")) ClearInvoiceEye(line);
            }
            if (change.Field == "Customer" && Guid.TryParse(change.Value, out var cid) && _customers.TryGetValue(cid, out var c))
            {
                invoice.CustomerCode = c.CustomerCode;
                invoice.CustomerDisplay = $"{c.CustomerCode} - {c.NameAr}";
                await RefreshInvoicePrescriptionAsync(invoice);
                if (invoice.PaymentPlan == "AccountCredit" && !ValidateCreditSale(invoice.CustomerId, "Credit"))
                {
                    invoice.PaymentPlan = "FullNow";
                    invoice.PaymentTermType = "Immediate";
                }
            }

            if (change.Field == "SalesEmployee")
            {
                if (Guid.TryParse(change.Value, out var employeeId) && _employees.TryGetValue(employeeId, out var employee))
                    invoice.SalesEmployeeDisplay = $"{employee.EmployeeCode} - {employee.DisplayName}";
                else
                    invoice.SalesEmployeeDisplay = null;
            }

            if (change.Field == "PaymentPlan")
            {
                invoice.PaymentTermType = invoice.PaymentPlan == "AccountCredit" ? "Credit" : "Immediate";
                if (invoice.PaymentPlan == "AccountCredit" && !ValidateCreditSale(invoice.CustomerId, "Credit"))
                {
                    invoice.PaymentPlan = "FullNow";
                    invoice.PaymentTermType = "Immediate";
                }
            }

            if (change.Field == "Currency" && Guid.TryParse(change.Value, out var curId) && _currencies.TryGetValue(curId, out var cur))
            {
                var previousRate = invoice.ExchangeRate;
                RepriceUiForCurrencyChange(
                    invoice.Lines,
                    previousRate,
                    cur.EffectiveExchangeRate,
                    cur.DecimalPlaces);
                invoice.Subtotal = ConvertUiCurrency(invoice.Subtotal, previousRate, cur.EffectiveExchangeRate, cur.DecimalPlaces);
                invoice.DiscountAmount = ConvertUiCurrency(invoice.DiscountAmount, previousRate, cur.EffectiveExchangeRate, cur.DecimalPlaces);
                invoice.TaxAmount = ConvertUiCurrency(invoice.TaxAmount, previousRate, cur.EffectiveExchangeRate, cur.DecimalPlaces);
                invoice.TotalAmount = ConvertUiCurrency(invoice.TotalAmount, previousRate, cur.EffectiveExchangeRate, cur.DecimalPlaces);
                invoice.PaidAmount = ConvertUiCurrency(invoice.PaidAmount, previousRate, cur.EffectiveExchangeRate, cur.DecimalPlaces);
                invoice.OutstandingAmount = ConvertUiCurrency(invoice.OutstandingAmount, previousRate, cur.EffectiveExchangeRate, cur.DecimalPlaces);
                invoice.CurrencyDisplay = $"{cur.Code} - {cur.NameAr}";
                invoice.CurrencyCode = cur.Code;
                invoice.CurrencyDecimalPlaces = cur.DecimalPlaces;
                invoice.ExchangeRate = cur.EffectiveExchangeRate;
                invoice.PaymentLines.Clear();
            }

            if (change.Field == "PrescriptionRevision")
            {
                if (Guid.TryParse(change.Value, out var rid) && _revisions.TryGetValue(rid, out var rev))
                {
                    invoice.PrescriptionCode = rev.PrescriptionCode;
                    invoice.PrescriptionDisplay = $"{rev.PrescriptionCode} / إصدار {rev.RevisionNumber}";
                }
                else
                {
                    invoice.PrescriptionCode = string.Empty;
                    invoice.PrescriptionDisplay = null;
                }

                foreach (var line in invoice.Lines.Where(x => x.PrescriptionRequired &&
                    !string.Equals(x.OpticalMeasurementSource, "Manual", StringComparison.OrdinalIgnoreCase)))
                {
                    line.PrescriptionRevisionId = string.Empty;
                    line.PrescriptionRevisionDisplay = null;
                }
            }
        }

        await MarkDirtyAsync();
    }

    private bool ValidateCreditSale(string? customerIdValue, string? paymentTermType)
    {
        if (!string.Equals(paymentTermType, "Credit", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!Guid.TryParse(customerIdValue, out var customerId) ||
            !_customers.TryGetValue(customerId, out var customer))
        {
            // يبقى التحقق النهائي في الـApplication إذا لم تكن بيانات العميل محملة في الـClient.
            return true;
        }

        if (customer.IsCreditAllowed)
            return true;

        Snackbar.Error("البيع الآجل غير مسموح لهذا العميل. اختر السداد الفوري.");
        Workspace.NotifyStateChanged();
        return false;
    }

    private Task ProductTypeSelectedAsync(UiSalesLineSelectionChange change)
    {
        if (Guid.TryParse(change.Value, out var id) && _productTypes.TryGetValue(id, out var productType))
        {
            change.Line.ProductTypeDisplay = IsUnifiedSalesGrid ? productType.Name : $"{productType.Code} - {productType.Name}";
            change.Line.ProductTypeSystemKey = productType.SystemKey;
            change.Line.LineType = productType.SalesLineType.ToString();
        }
        else
        {
            change.Line.ProductTypeDisplay = null;
            change.Line.ProductTypeSystemKey = null;
            change.Line.LineType = SalesLineType.Other.ToString();
        }

        return Task.CompletedTask;
    }

    private Task CategorySelectedAsync(UiSalesLineSelectionChange change)
    {
        if (Guid.TryParse(change.Value, out var id) && _categories.TryGetValue(id, out var category))
            change.Line.ProductCategoryDisplay = $"{category.Code} - {category.Name}";
        else
            change.Line.ProductCategoryDisplay = null;

        return Task.CompletedTask;
    }

    private readonly Dictionary<Guid, SalesProductVariantLookupDto> _invoiceLensProducts = [];

    private Task ProductSelectedAsync(UiSalesLineSelectionChange change)
    {
        var selectedValue = change.Value;
        if (IsUnifiedSalesGrid && change.Line.LineType == "Lens")
        {
            change.Line.InvoiceProductId = selectedValue ?? string.Empty;
            change.Line.ProductVariantId = string.Empty;
            if (Guid.TryParse(selectedValue, out var productId) && _invoiceLensProducts.TryGetValue(productId, out var reference))
            {
                selectedValue = reference.Id.ToString();
                change.Line.ProductVariantId = selectedValue;
            }
        }
        if (Guid.TryParse(selectedValue, out var id) && _products.TryGetValue(id, out var product))
        {
            change.Line.ProductTypeId = product.ProductTypeId.ToString();
            change.Line.ProductTypeDisplay = IsUnifiedSalesGrid ? product.ProductTypeName : $"{product.ProductTypeCode} - {product.ProductTypeName}";
            change.Line.ProductTypeSystemKey = product.ProductTypeSystemKey;
            change.Line.LineType = product.SalesLineType.ToString();
            change.Line.ProductIsStockItem = product.IsStockItem;
            change.Line.ProductIsPrescriptionLens = product.IsPrescriptionLens;

            change.Line.ProductCategoryId = product.CategoryId.ToString();
            if (_categories.TryGetValue(product.CategoryId, out var category))
                change.Line.ProductCategoryDisplay = $"{category.Code} - {category.Name}";

            change.Line.ProductDisplay = (IsUnifiedSalesGrid && change.Line.LineType == "Lens") || string.IsNullOrWhiteSpace(product.VariantName)
                ? product.ProductName
                : $"{product.ProductName} - {product.VariantName}";

            change.Line.ProductCodeSnapshot = product.ProductCode;
            change.Line.ProductNameSnapshot = change.Line.ProductDisplay;
            change.Line.UnitSnapshot = product.UnitName;
            change.Line.Description = change.Line.ProductDisplay;
            var (exchangeRate, currencyDecimals) = ActiveCurrencyContext();
            var transactionPrice = ConvertFromBaseForUi(
                product.SellingPrice,
                exchangeRate,
                currencyDecimals);
            change.Line.BaseUnitPrice = transactionPrice;
            change.Line.ActualUnitPrice = transactionPrice;
            change.Line.PrescriptionRequired = product.IsPrescriptionLens;
            change.Line.LensTypeSnapshot = product.LensType;
            change.Line.LensMaterialSnapshot = product.LensMaterial;
            change.Line.LensCoatingSnapshot = product.LensCoating;
            change.Line.LensRefractiveIndexSnapshot = product.LensRefractiveIndex;
            change.Line.LensSPH = product.SPH;
            change.Line.LensCYL = product.CYL;
            change.Line.LensADD = product.ADD;

            if (change.Line.LineType == SalesLineType.Lens.ToString())
            {
                change.Line.RequiresProduction = product.IsPrescriptionLens || !product.IsStockItem || change.Line.GroupId.HasValue;
                if (string.IsNullOrWhiteSpace(change.Line.OpticalMeasurementSource))
                    change.Line.OpticalMeasurementSource = "StoredPrescription";
                if (product.IsPrescriptionLens && ActiveTab?.Model is UiCustomerOrderFormModel)
                {
                    // في طلب العميل نستخدم وصفة الرأس، ويحدد المستخدم العين على مستوى البند.
                    change.Line.PrescriptionRevisionId = string.Empty;
                    change.Line.PrescriptionRevisionDisplay = null;
                }
                else if (!product.IsPrescriptionLens)
                {
                    change.Line.PrescriptionRevisionId = string.Empty;
                    change.Line.PrescriptionRevisionDisplay = null;
                    change.Line.PrescriptionEye = string.Empty;
                }
            }
            else
            {
                change.Line.PrescriptionRequired = false;
                change.Line.ProductIsPrescriptionLens = false;
                change.Line.PrescriptionRevisionId = string.Empty;
                change.Line.PrescriptionRevisionDisplay = null;
                change.Line.PrescriptionEye = string.Empty;
                change.Line.OpticalMeasurementSource = "StoredPrescription";
                change.Line.SPH = null;
                change.Line.CYL = null;
                change.Line.Axis = null;
                change.Line.ADD = null;
                change.Line.Prism = null;
                change.Line.PrismBase = "None";
                change.Line.PD = null;
                change.Line.MonocularPD = null;
                change.Line.VA = null;
                change.Line.FittingHeight = null;
                change.Line.LensTypeSnapshot = null;
                change.Line.LensMaterialSnapshot = null;
                change.Line.LensCoatingSnapshot = null;
                change.Line.LensRefractiveIndexSnapshot = null;
                change.Line.LensSPH = null;
                change.Line.LensCYL = null;
                change.Line.LensADD = null;
                if (change.Line.LineType == SalesLineType.Frame.ToString() && change.Line.GroupId.HasValue)
                    change.Line.RequiresProduction = true;
            }
        }
        else
        {
            change.Line.ProductDisplay = null;
            change.Line.ProductCodeSnapshot = null;
            change.Line.ProductNameSnapshot = null;
            change.Line.UnitSnapshot = null;
            change.Line.ProductIsStockItem = null;
            change.Line.ProductIsPrescriptionLens = null;
            change.Line.PrescriptionRequired = false;
            change.Line.LensSPH = null;
            change.Line.LensCYL = null;
            change.Line.LensADD = null;
        }

        return Task.CompletedTask;
    }

    private static string BuildProductLookupHint(SalesProductVariantLookupDto product)
    {
        var parts = new List<string>();
        foreach (var value in new[] { product.SKU, product.Barcode, product.VariantName })
        {
            if (!string.IsNullOrWhiteSpace(value))
                parts.Add(value);
        }

        if (product.IsPrescriptionLens)
        {
            if (product.SPH.HasValue) parts.Add($"SPH {product.SPH.Value:+0.##;-0.##;0}");
            if (product.CYL.HasValue) parts.Add($"CYL {product.CYL.Value:+0.##;-0.##;0}");
            if (product.ADD.HasValue) parts.Add($"ADD {product.ADD.Value:+0.##;-0.##;0}");
        }

        return string.Join(" • ", parts);
    }

    private static string ProductTypeHint(SalesProductTypeLookupDto productType) => productType.SalesLineType switch
    {
        SalesLineType.Frame when string.Equals(productType.SystemKey, "SUNGLASSES", StringComparison.OrdinalIgnoreCase) => "نظارة شمسية • تعامل كسطر إطار",
        SalesLineType.Frame => "إطار",
        SalesLineType.Lens => "عدسة",
        SalesLineType.Accessory => "إكسسوار",
        SalesLineType.Service => "خدمة / غير مخزني عادةً",
        _ => "نوع آخر"
    };

    private static string ProductTypeIcon(SalesLineType lineType) => lineType switch
    {
        SalesLineType.Frame => "fa-solid fa-glasses",
        SalesLineType.Lens => "fa-solid fa-circle-dot",
        SalesLineType.Accessory => "fa-solid fa-box-open",
        SalesLineType.Service => "fa-solid fa-screwdriver-wrench",
        _ => "fa-solid fa-box"
    };

    private (decimal ExchangeRate, byte DecimalPlaces) ActiveCurrencyContext() =>
        ActiveTab?.Model switch
        {
            UiCustomerOrderFormModel order => (NormalizeRate(order.ExchangeRate), order.CurrencyDecimalPlaces),
            UiSalesInvoiceFormModel invoice => (NormalizeRate(invoice.ExchangeRate), invoice.CurrencyDecimalPlaces),
            _ => (1m, 2)
        };

    private static decimal NormalizeRate(decimal rate) => rate > 0m ? rate : 1m;

    private static decimal ConvertFromBaseForUi(decimal baseAmount, decimal exchangeRate, byte decimalPlaces)
    {
        var rate = NormalizeRate(exchangeRate);
        return Math.Round(baseAmount / rate, decimalPlaces, MidpointRounding.AwayFromZero);
    }

    private static decimal ConvertUiCurrency(
        decimal amount,
        decimal fromExchangeRate,
        decimal toExchangeRate,
        byte decimalPlaces)
    {
        var fromRate = NormalizeRate(fromExchangeRate);
        var toRate = NormalizeRate(toExchangeRate);
        return Math.Round(amount * fromRate / toRate, decimalPlaces, MidpointRounding.AwayFromZero);
    }

    private static void RepriceUiForCurrencyChange(
        IEnumerable<UiSalesLineModel> lines,
        decimal fromExchangeRate,
        decimal toExchangeRate,
        byte decimalPlaces)
    {
        foreach (var line in lines)
        {
            line.BaseUnitPrice = ConvertUiCurrency(line.BaseUnitPrice, fromExchangeRate, toExchangeRate, decimalPlaces);
            line.ActualUnitPrice = ConvertUiCurrency(line.ActualUnitPrice, fromExchangeRate, toExchangeRate, decimalPlaces);

            if (string.Equals(line.DiscountType, "FixedAmount", StringComparison.OrdinalIgnoreCase) &&
                line.DiscountValue.HasValue)
            {
                line.DiscountValue = ConvertUiCurrency(
                    line.DiscountValue.Value,
                    fromExchangeRate,
                    toExchangeRate,
                    decimalPlaces);
            }

            line.DiscountAmount = ConvertUiCurrency(line.DiscountAmount, fromExchangeRate, toExchangeRate, decimalPlaces);
            line.TaxAmount = ConvertUiCurrency(line.TaxAmount, fromExchangeRate, toExchangeRate, decimalPlaces);
            line.NetAmount = ConvertUiCurrency(line.NetAmount, fromExchangeRate, toExchangeRate, decimalPlaces);
            line.FinalAmount = ConvertUiCurrency(line.FinalAmount, fromExchangeRate, toExchangeRate, decimalPlaces);
        }
    }

    private Task WarehouseSelectedAsync(UiSalesLineSelectionChange change) { if (Guid.TryParse(change.Value, out var id) && _warehouses.TryGetValue(id, out var w)) change.Line.WarehouseDisplay = IsUnifiedSalesGrid ? w.Name : $"{w.Code} - {w.Name}"; return Task.CompletedTask; }

    private async Task RequestPriceOverrideAsync(UiSalesLineModel line)
    {
        if (ActiveTab?.Model is not UiSalesInvoiceFormModel invoice || !invoice.Id.HasValue || !line.Id.HasValue) return;
        var result = await Dialogs.ShowAsync<UiSalesPriceOverrideDialog>(
            "طلب اعتماد تغيير السعر",
            new Dictionary<string, object>
            {
                [nameof(UiSalesPriceOverrideDialog.OriginalPrice)] = line.BaseUnitPrice,
                [nameof(UiSalesPriceOverrideDialog.OverridePrice)] = line.ActualUnitPrice
            });
        if (result.Cancelled || result.Value is not UiSalesPriceOverrideRequestModel request) return;
        try
        {
            var call = await Sales.RequestPriceOverrideResultAsync(
                invoice.Id.Value,
                new RequestSalesPriceOverrideRequest(line.Id.Value, request.OverridePrice, request.Reason, invoice.RowVersion));
            if (!TryGetApiResult(call, out var created)) return;
            if (created is not null) Snackbar.Success("تم إرسال طلب اعتماد السعر بنجاح.");
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
        Workspace.NotifyStateChanged();
    }

    private async Task PrintInvoiceAsync(MouseEventArgs _)
    {
        if (_isPrintingInvoice || ActiveTab?.Model is not UiSalesInvoiceFormModel invoice || !invoice.Id.HasValue)
            return;

        if (!string.Equals(invoice.Status, "Posted", StringComparison.OrdinalIgnoreCase))
        {
            Snackbar.Info("يمكن طباعة فاتورة المبيعات بعد الترحيل فقط.");
            Workspace.NotifyStateChanged();
            return;
        }

        ClearMessages();
        _isPrintingInvoice = true;
        Workspace.NotifyStateChanged();
        try
        {
            var result = await PrintingService.PrintSalesInvoiceAsync(invoice.Id.Value);
            Snackbar.Success(result is null
                ? "تم إرسال فاتورة المبيعات إلى OAS Print."
                : "تم إرسال فاتورة المبيعات إلى OAS Print للطباعة.");
        }
        catch (ApiClientException ex)
        {
            ApiFeedback.Show(ex.Error);
        }
        finally
        {
            _isPrintingInvoice = false;
            Workspace.NotifyStateChanged();
        }
    }

    private Task ViewJournalAsync(MouseEventArgs _) { Navigation.NavigateTo("/accounting/journals"); return Task.CompletedTask; }
    private Task ViewInventoryAsync(MouseEventArgs _) { Navigation.NavigateTo("/inventory/transactions"); return Task.CompletedTask; }
    private bool InvoiceReadOnly(UiSalesInvoiceFormModel invoice) => !ActiveTab!.IsEditMode || invoice.Status != "Draft";
    private static Guid? TryGuid(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;
    private static string StatusCss(string status) => SalesArabicPresenter.StatusCss(status);
    private static string RouteFor(SalesEntityType type) => type switch { SalesEntityType.Prescriptions => "/sales/prescriptions", SalesEntityType.CustomerOrders => "/sales/customer-orders", _ => "/sales/invoices" };
    private bool TryGetApiResult<T>(ApiCallResult<T> result, out T? value)
    {
        value = result.Value;
        if (result.Succeeded) return true;
        if (result.Error is not null) ApiFeedback.Show(result.Error); else ApiFeedback.ShowUnexpected();
        return false;
    }

    private static void ClearMessages() { }
    public void Dispose() { Workspace.OnChange -= WorkspaceChanged; GC.SuppressFinalize(this); }
}
