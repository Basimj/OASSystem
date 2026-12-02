using Microsoft.AspNetCore.Components;
using OAS.Client.Common.Feedback.Services;
using OAS.Client.Features.Employees.Services;
using OAS.Client.Sales.Mapping;
using OAS.Client.Sales.OrderTracking.Services;
using OAS.Client.Sales.OrderTracking.State;
using OAS.Client.Sales.Services;
using OAS.Client.Services.Http;
using OAS.Contracts.Common.Pagination;
using OAS.Contracts.Sales.Enums;
using OAS.Contracts.Sales.OrderOperations;
using OAS.UiLib.Core.Models;
using OAS.UiLib.Core.Models.Sales;
using OAS.UiLib.Services.Feedback;

namespace OAS.Client.Sales.OrderTracking.Pages;

public partial class CustomerOrderOperationsPage : ComponentBase
{
    [Inject] private ICustomerOrderOperationsClientService Operations { get; set; } = default!;
    [Inject] private ISalesClientService Sales { get; set; } = default!;
    [Inject] private IEmployeeClientService Employees { get; set; } = default!;
    [Inject] private CustomerOrderOperationsState State { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IUiSnackbarService Snackbar { get; set; } = default!;
    [Inject] private IApiFeedbackService ApiFeedback { get; set; } = default!;

    [Parameter, SupplyParameterFromQuery(Name = "orderId")] public Guid? OrderId { get; set; }

    private UiOrderOperationsFilterModel _filter => State.Filter;
    private IReadOnlyList<UiWorkflowMetric> _metrics = [];
    private IReadOnlyList<UiOrderOperationsRowModel> _rows = [];
    private UiOrderOperationsDetailsModel? _selected;
    private bool _initialLoaded;
    private Guid? _deliveryOrderId;
    private bool _detailsClosed;

    protected override async Task OnParametersSetAsync()
    {
        if (!_initialLoaded)
        {
            _initialLoaded = true;
            await LoadAsync(resetPage: false);
        }
        if (OrderId.HasValue && !_detailsClosed && (_selected?.OrderId != OrderId.Value))
            await OpenOrderIdAsync(OrderId.Value);
        else if (!OrderId.HasValue && !_detailsClosed && _selected is null && State.Selected is not null)
            _selected = SalesWorkflowUiMapper.ToUi(State.Selected);
    }

    private async Task LoadAsync(bool resetPage = false)
    {
        State.IsBusy = true; State.Error = null;
        try
        {
            State.Query = BuildQuery(resetPage ? 1 : Math.Max(1, State.Query.PageNumber));
            var pageTask = Operations.GetPageAsync(State.Query);
            var summaryTask = Operations.GetSummaryAsync(State.Query);
            await Task.WhenAll(pageTask, summaryTask);
            State.Page = pageTask.Result;
            State.Summary = summaryTask.Result;
            _rows = State.Page.Items.Select(SalesWorkflowUiMapper.ToUi).ToArray();
            _metrics = BuildMetrics(State.Summary);
            State.LastUpdatedAt = DateTimeOffset.Now;

            // Keep the selected order if it remains visible; otherwise show the
            // first result in the compact details panel. Deep links take priority.
            if (!OrderId.HasValue && !_detailsClosed)
            {
                if (_selected is null && State.Selected is not null)
                    _selected = SalesWorkflowUiMapper.ToUi(State.Selected);
                if (_selected is not null && State.Page.Items.Any(x => x.CustomerOrderId == _selected.OrderId))
                    await OpenOrderIdAsync(_selected.OrderId);
                else
                {
                    _selected = null;
                    State.Selected = null;
                    if (State.Page.Items.Count > 0)
                        await OpenOrderIdAsync(State.Page.Items[0].CustomerOrderId);
                }
            }
            else if (OrderId.HasValue && !_detailsClosed && _selected?.OrderId == OrderId.Value)
                await OpenOrderIdAsync(OrderId.Value);
        }
        catch (ApiClientException ex)
        {
            State.Error = "تعذر تحديث المتابعة. تُعرض آخر بيانات تم تحميلها؛ تحقق من الاتصال ثم حاول مرة أخرى.";
            ApiFeedback.Show(ex.Error);
        }
        catch
        {
            State.Error = "تعذر تحديث المتابعة. تُعرض آخر بيانات تم تحميلها؛ تحقق من الاتصال ثم حاول مرة أخرى.";
            Snackbar.Error("تعذر تحميل متابعة طلبات العملاء.");
        }
        finally { State.IsBusy = false; }
    }

    private CustomerOrderOperationsQueryRequest BuildQuery(int page) => new()
    {
        PageNumber = page,
        PageSize = State.Query.PageSize <= 0 ? 10 : State.Query.PageSize,
        Search = _filter.Search,
        OrderDateFrom = _filter.OrderDateFrom,
        OrderDateTo = _filter.OrderDateTo,
        Status = Enum.TryParse<CustomerOrderStatus>(_filter.Status, out var status) ? status : null,
        PaymentStatus = Enum.TryParse<CustomerOrderPaymentStatus>(_filter.PaymentStatus, out var paymentStatus) ? paymentStatus : null,
        ProductType = Enum.TryParse<SalesLineType>(_filter.ProductType, out var productType) ? productType : null,
        WarehouseId = ParseGuid(_filter.WarehouseId),
        RequiresProduction = bool.TryParse(_filter.RequiresProduction, out var production) ? production : null,
        Availability = Enum.TryParse<CustomerOrderLineAvailabilityState>(_filter.Availability, out var availability) ? availability : null,
        RequiredDate = _filter.RequiredDate,
        OverdueOnly = _filter.OverdueOnly,
        TechnicianId = ParseGuid(_filter.TechnicianId),
        SortBy = "LastUpdatedAt",
        SortDirection = SortDirection.Descending
    };

    private static IReadOnlyList<UiWorkflowMetric> BuildMetrics(CustomerOrderOperationsSummaryDto? s) => s is null ? [] :
    [
        new("all","كل الطلبات",s.Total,"fa-solid fa-layer-group"),
        new("today","طلبات اليوم",s.TodayOrders,"fa-solid fa-calendar-day"),
        new("AwaitingStock","بانتظار مخزون",s.AwaitingStock,"fa-solid fa-box-open","is-warning"),
        new("ReadyForProduction","جاهزة للمعمل",s.ReadyForProduction,"fa-solid fa-flask","is-info"),
        new("InProduction","قيد التجهيز",s.InProduction,"fa-solid fa-gears","is-info"),
        new("ReadyForDelivery","جاهزة للتسليم",s.ReadyForDelivery,"fa-solid fa-box","is-success"),
        new("overdue","متأخرة",s.Overdue,"fa-solid fa-triangle-exclamation","is-danger")
    ];

    private Task ApplyFiltersAsync() => LoadAsync(resetPage: true);
    private async Task ClearFiltersAsync(){_filter.ActiveMetric=null;_filter.Search=null;_filter.OrderDateFrom=null;_filter.OrderDateTo=null;_filter.Status="";_filter.PaymentStatus="";_filter.ProductType="";_filter.WarehouseId="";_filter.WarehouseDisplay=null;_filter.RequiresProduction="";_filter.Availability="";_filter.RequiredDate=null;_filter.TechnicianId="";_filter.TechnicianDisplay=null;_filter.OverdueOnly=false;await LoadAsync(true);}
    private async Task TabSelectedAsync(string key)
    {
        _filter.ActiveMetric = null;
        _filter.Status = key;
        _filter.OverdueOnly = false;
        _filter.OrderDateFrom = null;
        _filter.OrderDateTo = null;
        await LoadAsync(true);
    }
    private async Task MetricSelectedAsync(string key)
    {
        // Clicking a KPI replaces the previous KPI/date scope instead of
        // silently retaining "today" when the user chooses "overdue".
        _filter.ActiveMetric = key;
        _filter.OrderDateFrom = null;
        _filter.OrderDateTo = null;
        _filter.OverdueOnly = key == "overdue";
        _filter.Status = key is "all" or "today" or "overdue" ? "" : key;
        if (key == "all") _filter.Availability = "";
        if (key == "today")
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            _filter.OrderDateFrom = today;
            _filter.OrderDateTo = today;
        }
        await LoadAsync(true);
    }
    private async Task PageSizeChangedAsync(int pageSize)
    {
        if (pageSize is not (5 or 10 or 15 or 20)) return;
        if (State.Query.PageSize == pageSize) return;
        State.Query = State.Query with { PageSize = pageSize };
        await LoadAsync(resetPage: true);
    }

    private async Task PreviousAsync(){if(State.Page.HasPreviousPage){State.Query=BuildQuery(State.Page.PageNumber-1);await LoadAsync();}}
    private async Task NextAsync(){if(State.Page.HasNextPage){State.Query=BuildQuery(State.Page.PageNumber+1);await LoadAsync();}}
    private Task OpenAsync(UiOrderOperationsRowModel row){_detailsClosed=false;return OpenOrderIdAsync(row.Id);}
    private async Task OpenOrderIdAsync(Guid id)
    {
        State.IsBusy=true;
        try{State.Selected=await Operations.GetDetailsAsync(id);_selected=State.Selected is null?null:SalesWorkflowUiMapper.ToUi(State.Selected);}
        catch(ApiClientException ex){ApiFeedback.Show(ex.Error);}
        finally{State.IsBusy=false;}
    }
    private Task CloseDetailsAsync(){_detailsClosed=true;State.Selected=null;_selected=null;return Task.CompletedTask;}
    private Task OpenCustomerOrderAsync(Guid id)
    {
        Navigation.NavigateTo($"/sales/customer-orders?orderId={id:D}");
        return Task.CompletedTask;
    }

    private Task OpenSupplyAsync(Guid id){Navigation.NavigateTo($"/purchasing/customer-demand?orderId={id:D}");return Task.CompletedTask;}
    private Task OpenJobAsync(Guid id){Navigation.NavigateTo($"/optical/jobs?jobId={id:D}");return Task.CompletedTask;}

    private Task OpenDeliveryAsync(Guid orderId)
    {
        if (_selected?.OrderId == orderId && _selected.StatusKey == "ReadyForDelivery")
            _deliveryOrderId = orderId;
        return Task.CompletedTask;
    }

    private Task CloseDeliveryAsync()
    {
        _deliveryOrderId = null;
        return Task.CompletedTask;
    }

    private async Task DeliveryCompletedAsync()
    {
        _deliveryOrderId = null;
        await LoadAsync();
    }

    private static Guid? ParseGuid(string? v) => Guid.TryParse(v, out var id) ? id : null;

    private async Task<IReadOnlyList<UiLookupItem>> SearchWarehousesAsync(string search,CancellationToken ct)
    {
        var rows=await Sales.SearchWarehousesAsync(null,string.IsNullOrWhiteSpace(search)?null:search,20,false,ct);
        return rows.Where(x=>x.IsActive).Select(x=>new UiLookupItem(x.Id.ToString("D"),$"{x.Code} - {x.Name}",null,"fa-solid fa-warehouse")).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchTechniciansAsync(string search,CancellationToken ct)
    {
        var page=await Employees.GetPageAsync(new PageRequest{PageNumber=1,PageSize=30,Search=string.IsNullOrWhiteSpace(search)?null:search,SortBy="EmployeeCode"},ct);
        return page.Items.Where(x=>x.IsActive&&x.IsTechnician).Select(x=>new UiLookupItem(x.Id.ToString("D"),$"{x.EmployeeCode} - {x.DisplayName}",x.JobTitleName,"fa-solid fa-user-gear")).ToArray();
    }

}
