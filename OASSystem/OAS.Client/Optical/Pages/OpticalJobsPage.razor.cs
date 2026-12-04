using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using OAS.Client.Common.Feedback.Services;
using OAS.Client.Features.Employees.Services;
using OAS.Client.Optical.Services;
using OAS.Client.Optical.State;
using OAS.Client.Sales.Mapping;
using OAS.Client.Sales.Services;
using OAS.Client.Services.Http;
using OAS.Contracts.Common.Pagination;
using OAS.Contracts.Sales.Enums;
using OAS.Contracts.Sales.OpticalJobs;
using OAS.UiLib.Core.Models;
using OAS.UiLib.Core.Models.Sales;
using OAS.UiLib.Services.Feedback;
using OAS.UiLib.Services.Dialogs;
using OAS.UiLib.Core.Enums;

namespace OAS.Client.Optical.Pages;

public partial class OpticalJobsPage : ComponentBase
{
    [Inject] private IOpticalJobsClientService Jobs { get; set; } = default!;
    [Inject] private IEmployeeClientService Employees { get; set; } = default!;
    [Inject] private ISalesClientService Sales { get; set; } = default!;
    [Inject] private OpticalJobsState State { get; set; } = default!;
    [Inject] private IUiDialogService Dialogs { get; set; } = default!;
    [Inject] private IUiSnackbarService Snackbar { get; set; } = default!;
    [Inject] private IApiFeedbackService ApiFeedback { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter, SupplyParameterFromQuery(Name = "jobId")] public Guid? JobId { get; set; }
    [Parameter] public Guid ProductionJobId { get; set; }
    private bool IsProductionRoute => Navigation.ToBaseRelativePath(Navigation.Uri).StartsWith("optical/jobs/production/", StringComparison.OrdinalIgnoreCase);
    private bool _wasProduction;
    private Guid? _materialIssueKey;
    private string? _materialIssueSignature;
    private string? _breakageSignature;
    private string? _breakageKey;
    private bool _mutationInProgress;

    private readonly UiOpticalJobFilterModel _filter = new();
    private IReadOnlyList<UiOpticalJobRowModel> _rows = [];
    private UiOpticalJobDetailsModel? _selected;
    private bool _initialLoaded;
    private Guid? _openedJobId;

    protected override async Task OnParametersSetAsync()
    {
        if (IsProductionRoute)
        {
            _wasProduction = true;
            if (ProductionJobId != Guid.Empty && _openedJobId != ProductionJobId)
                await OpenJobIdAsync(ProductionJobId);
            return;
        }
        if (JobId.HasValue && JobId.Value != Guid.Empty)
        {
            Navigation.NavigateTo($"/optical/jobs/production/{JobId.Value:D}", replace: true);
            return;
        }
        if (!_initialLoaded || _wasProduction)
        {
            _wasProduction = false;
            _initialLoaded = true;
            await LoadAsync(resetPage: true);
        }
    }

    private async Task LoadAsync(bool resetPage = false)
    {
        State.IsBusy = true;
        try
        {
            State.Query = BuildQuery(resetPage ? 1 : Math.Max(1, State.Query.PageNumber));
            State.Page = await Jobs.GetPageAsync(State.Query);
            State.Error = null;
            _rows = State.Page.Items.Select(SalesWorkflowUiMapper.ToUi).ToArray();
        }
        catch (ApiClientException ex) { State.Error = "تعذر تحديث قائمة المعمل. تأكد من الاتصال وحاول مجددًا."; ApiFeedback.Show(ex.Error); }
        catch { State.Error = "تعذر تحديث قائمة المعمل. تأكد من الاتصال وحاول مجددًا."; ApiFeedback.ShowUnexpected(); }
        finally { State.IsBusy = false; }
    }

    private OpticalJobWorkQueueRequest BuildQuery(int page) => new()
    {
        PageNumber = page, PageSize = State.Query.PageSize <= 0 ? 10 : State.Query.PageSize,
        Search = _filter.Search,
        OpenOnly = _filter.Status == "Open", BlockedOnly = _filter.Status == "Blocked", OverdueOnly = _filter.Status == "Overdue",
        Status = Enum.TryParse<OpticalJobStatus>(_filter.Status, out var status) ? status : null,
        TechnicianId = ParseGuid(_filter.TechnicianId), RequiredDate = _filter.RequiredDate,
        RequiredDateFrom = _filter.RequiredDateFrom, RequiredDateTo = _filter.RequiredDateTo,
        HasBreakage = _filter.HasBreakage, HasRemake = _filter.HasRemake,
        SortBy = "RequiredDate", SortDirection = SortDirection.Ascending
    };

    private async Task ExportAsync()
    {
        if (State.IsBusy) return;
        State.IsBusy = true;
        try
        {
            // Export the applied filters across all pages, not merely the visible page.
            var query = State.Query with { PageNumber = 1, PageSize = PageRequest.MaximumPageSize };
            var rows = new List<UiOpticalJobRowModel>();
            PagedResult<OpticalJobWorkQueueDto> page;
            do
            {
                page = await Jobs.GetPageAsync(query);
                rows.AddRange(page.Items.Select(SalesWorkflowUiMapper.ToUi));
                query = query with { PageNumber = query.PageNumber + 1 };
            } while (page.HasNextPage && page.Items.Count > 0);
            var headers = new[] { "أمر المعمل", "طلب العميل", "العميل", "الإطار", "الفني", "موعد الإنجاز", "الحالة" };
            var data = rows.Select(r => new object?[] { r.JobCode, r.OrderCode, r.CustomerText, r.Frame, r.Technician, r.RequiredDate, r.StatusText });
            var bytes = OAS.Client.Accounting.Pages.CustomerDebtsWorkbook.Create("أوامر المعمل", headers, data, sheetName: "المعمل");
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/customer-debts-export.js");
            await module.InvokeVoidAsync("saveWorkbook", Convert.ToBase64String(bytes), "optical-jobs.xlsx");
        }
        catch { Snackbar.Error("تعذر تصدير أوامر المعمل."); }
        finally { State.IsBusy = false; }
    }

    private async Task PrintJobAsync()
    {
        if (_selected is not { } job) return;
        try
        {
            var headers = new[] { "م", "الصنف", "العين", "الكمية", "SPH", "CYL", "AXIS", "ADD", "PD", "PD أحادي", "ارتفاع التركيب", "المواصفات" };
            var rows = job.Lines.Select(l => new[] { l.LineNumber.ToString(), l.ProductText, l.EyeText ?? "—", l.Quantity.ToString(), l.Measurements?.SPH?.ToString() ?? "—", l.Measurements?.CYL?.ToString() ?? "—", l.Measurements?.Axis?.ToString() ?? "—", l.Measurements?.ADD?.ToString() ?? "—", l.Measurements?.PD?.ToString() ?? "—", l.Measurements?.MonocularPD?.ToString() ?? "—", l.Measurements?.FittingHeight?.ToString() ?? "—", l.OpticalSummary ?? "—" }).ToArray();
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/sales-report-print.js");
            await module.InvokeVoidAsync("printReport", "أمر المعمل", $"{job.JobCode} | {job.CustomerText} | {job.StatusText}", headers, rows, new[] { new[] { "الفني", job.Technician ?? "—" }, new[] { "ملاحظات", job.Notes ?? "—" } });
        }
        catch { Snackbar.Error("تعذرت طباعة أمر المعمل."); }
    }

    private Task ApplyFiltersAsync() => LoadAsync(resetPage: true);
    private async Task ClearFiltersAsync()
    {
        _filter.Search = null; _filter.Status = string.Empty; _filter.TechnicianId = string.Empty; _filter.TechnicianDisplay = null;
        _filter.RequiredDate = null; _filter.RequiredDateFrom = null; _filter.RequiredDateTo = null; _filter.HasBreakage = null; _filter.HasRemake = null;
        await LoadAsync(true);
    }
    private async Task TabSelectedAsync(string key) { _filter.Status = key; await LoadAsync(true); }
    private async Task PageSizeChangedAsync(int size) { State.Query = State.Query with { PageSize = size }; await LoadAsync(true); }
    private Task BackToListAsync() { Navigation.NavigateTo("/optical/jobs"); return Task.CompletedTask; }
    private Task OpenCustomerOrderAsync()
    {
        if (_selected is not null && _selected.CustomerOrderId != Guid.Empty)
            Navigation.NavigateTo($"/sales/customer-orders?orderId={_selected.CustomerOrderId:D}");
        return Task.CompletedTask;
    }
    private async Task PreviousAsync() { if (!State.Page.HasPreviousPage) return; State.Query = BuildQuery(State.Page.PageNumber - 1); await LoadAsync(); }
    private async Task NextAsync() { if (!State.Page.HasNextPage) return; State.Query = BuildQuery(State.Page.PageNumber + 1); await LoadAsync(); }
    private Task OpenAsync(UiOpticalJobRowModel row) { Navigation.NavigateTo($"/optical/jobs/production/{row.Id:D}"); return Task.CompletedTask; }

    private async Task OpenJobIdAsync(Guid id)
    {
        State.IsBusy = true;
        try
        {
            State.Selected = await Jobs.GetDetailsAsync(id);
            State.Error = null;
            _selected = State.Selected is null ? null : SalesWorkflowUiMapper.ToUi(State.Selected);
            _openedJobId = _selected?.Id;
        }
        catch (ApiClientException ex) { State.Error = "تعذر تحميل تفاصيل أمر المعمل."; _selected = null; _openedJobId = null; ApiFeedback.Show(ex.Error); }
        catch { State.Error = "تعذر تحميل تفاصيل أمر المعمل."; _selected = null; _openedJobId = null; ApiFeedback.ShowUnexpected(); }
        finally { State.IsBusy = false; }
    }

    private Task RefreshJobAsync() => _selected is null ? Task.CompletedTask : OpenJobIdAsync(_selected.Id);

    private Task CloseDetailsAsync() { State.Selected = null; _selected = null; _openedJobId = null; return Task.CompletedTask; }

    private Task AssignAsync() => MutateAsync(
        () => Jobs.AssignAsync(_selected!.Id, new AssignOpticalJobRequest(ParseGuid(_selected.TechnicianId), _selected.RowVersion)),
        "تم حفظ تعيين الفني.");

    private Task StartAsync()
    {
        if (_selected is not { } job || job.StatusKey is not ("MaterialsAvailable" or "MaterialsIssued") ||
            string.IsNullOrWhiteSpace(job.SavedTechnicianId) || job.Breakages.Count > 0 || job.Remakes.Any(x => x.Status == "AwaitingMaterials"))
        { Snackbar.Error("تحقق من توفر المواد وتعيين الفني قبل بدء العمل."); return Task.CompletedTask; }
        return MutateAsync(() => Jobs.StartAsync(job.Id, new OpticalJobActionRequest(job.RowVersion)), "تم بدء العمل وصرف المواد المحجوزة للطلب.", () => Jobs.CheckStartPostingAsync(job.Id));
    }

    private async Task IssueMaterialsAsync()
    {
        if (_selected is null || !Guid.TryParse(_selected.MaterialLineId, out var lineId)) { Snackbar.Error("اختر المادة المطلوب صرفها."); return; }
        var line = _selected.Lines.FirstOrDefault(x => x.Id == lineId);
        if (line?.ProductVariantId is null) { Snackbar.Error("السطر المختار لا يحتوي SKU صالحًا للصرف."); return; }
        if (!Guid.TryParse(_selected.MaterialWarehouseId, out var warehouseId)) { Snackbar.Error("اختر مخزن الصرف."); return; }
        if (_selected.StatusKey is not ("MaterialsAvailable" or "InProduction")) { Snackbar.Error("لا يمكن صرف مادة إضافية في المرحلة الحالية."); return; }
        if (_selected.MaterialQuantity <= 0m) { Snackbar.Error("كمية الصرف يجب أن تكون أكبر من صفر."); return; }
        var signature = $"{_selected.Id:D}:{warehouseId:D}:{line.ProductVariantId.Value:D}:{_selected.MaterialQuantity}";
        if (_materialIssueSignature != signature)
        {
            _materialIssueKey = Guid.NewGuid();
            _materialIssueSignature = signature;
        }
        var request = new IssueOpticalJobMaterialsRequest(warehouseId, [new IssueOpticalJobMaterialLineRequest(line.ProductVariantId.Value, _selected.MaterialQuantity)], _selected.RowVersion, _materialIssueKey);
        await MutateAsync(() => Jobs.IssueMaterialsAsync(_selected.Id, request), "تم صرف المواد الإضافية لأمر المعمل.");
    }

    private Task SendToQualityControlAsync()
    {
        if (_selected is not { StatusKey: "InProduction" } job || job.Remakes.Any(x => x.Status is not ("InProduction" or "AwaitingQC")) ||
            job.Breakages.Any(b => b.Status is not ("ReplacementAvailable" or "ReplacementReceived") || !job.Remakes.Any(r => r.SourceBreakageId == b.Id)))
        { Snackbar.Error("استكمل المعالجات والبدائل قبل فحص الجودة."); return Task.CompletedTask; }
        return MutateAsync(() => Jobs.SendToQualityControlAsync(job.Id, new OpticalJobActionRequest(job.RowVersion)), "تم إنشاء محاولة فحص الجودة.");
    }

    private async Task CompleteQualityControlAsync()
    {
        if (_selected?.LatestQualityCheck is null) return;
        var qc = _selected.LatestQualityCheck;
        var items = qc.Items.Select(x => new OpticalQualityCheckItemRequest(
            x.CheckCode,
            Enum.TryParse<OpticalQualityCheckItemResult>(x.Result, out var result) ? result : OpticalQualityCheckItemResult.NotChecked,
            x.Notes)).ToArray();
        if (items.Any(x => x.Result == OpticalQualityCheckItemResult.NotChecked))
        {
            Snackbar.Error("أكمل تقييم جميع بنود فحص الجودة قبل اعتماد النتيجة.");
            return;
        }
        var hasFailure = items.Any(x => x.Result == OpticalQualityCheckItemResult.Fail);
        var hasLens = _selected.Lines.Any(l => l.TypeText is "عدسة" or "عدسة لاصقة");
        var hasFrame = _selected.Lines.Any(l => l.TypeText == "إطار");
        if (items.Any(x => x.Result == OpticalQualityCheckItemResult.NotApplicable && (x.CheckCode switch
            { "POWER" => hasLens, "FRAME" => hasFrame, "ALIGNMENT" => hasFrame, "COSMETIC_CONDITION" => hasLens || hasFrame, _ => false })))
        { Snackbar.Error("لا يمكن استثناء الفحوص الإلزامية لهذا الأمر."); return; }
        if (!hasFailure && !items.Any(x => x.Result == OpticalQualityCheckItemResult.Pass))
        { Snackbar.Error("يجب أن ينجح فحص واحد على الأقل."); return; }
        if (_selected.Remakes.Any(x => x.Status != "AwaitingQC") || _selected.Breakages.Any(b =>
            b.Status is not ("ReplacementAvailable" or "ReplacementReceived") || !_selected.Remakes.Any(r => r.SourceBreakageId == b.Id)))
        { Snackbar.Error("توجد معالجات معلقة. افتح تبويب المعالجات واستكملها قبل اعتماد الفحص."); return; }
        var acceptWithRemarks = hasFailure && _selected.QcAcceptWithRemarks;
        if (acceptWithRemarks && (items.Any(x => x.Result == OpticalQualityCheckItemResult.Fail && x.CheckCode != "COSMETIC_CONDITION") || string.IsNullOrWhiteSpace(_selected.QcAcceptanceReason)))
        { Snackbar.Error("القبول بتحفظ للملاحظات الشكلية فقط، مع توثيق السبب."); return; }
        var drafts = _selected.QcTreatments.ToList();
        if (hasFailure && !acceptWithRemarks && (!string.IsNullOrWhiteSpace(_selected.QcRemakeLineId) || drafts.Count == 0))
        {
            if (ParseGuid(_selected.QcRemakeLineId) is not Guid lineId || string.IsNullOrWhiteSpace(_selected.QcFailureReason))
            { Snackbar.Error("حدد البند وسبب فشل فحص الجودة."); return; }
            drafts.Add(new(lineId, _selected.QcFailureAction, _selected.QcRemakeQuantity, _selected.QcFailureReason, ParseGuid(_selected.QcWarehouseId), _selected.QcWarehouseDisplay));
        }
        var treatments = new List<OpticalQualityTreatmentRequest>();
        if (hasFailure && !acceptWithRemarks)
        {
            if (drafts.Select(x => x.LineId).Distinct().Count() != drafts.Count) { Snackbar.Error("لا تكرر معالجة البند نفسه في محاولة واحدة."); return; }
            foreach (var draft in drafts)
            {
                var line = _selected.Lines.FirstOrDefault(x => x.Id == draft.LineId);
                if (!Enum.TryParse<OpticalQcFailureAction>(draft.Action, out var action) || line is null || draft.Quantity <= 0 || draft.Quantity > line.Quantity || string.IsNullOrWhiteSpace(draft.Reason) || draft.Reason.Length > 1000 || HasPendingTreatment(_selected, line.Id))
                { Snackbar.Error("تحقق من بيانات جميع المعالجات المطلوبة."); return; }
                if (action == OpticalQcFailureAction.Remake && line.ProductVariantId.HasValue && !draft.WarehouseId.HasValue) { Snackbar.Error("اختر مخزن البديل."); return; }
                treatments.Add(new(line.Id, action, draft.Quantity, draft.Reason, draft.WarehouseId));
            }
        }
        var request = new CompleteOpticalQualityCheckRequest(_selected.RowVersion, items, Notes: qc.GeneralNotes, QualityCheckRowVersion: qc.RowVersion, Treatments: treatments,
            AcceptWithRemarks: acceptWithRemarks, AcceptanceReason: acceptWithRemarks ? _selected.QcAcceptanceReason : null);
        await MutateAsync(() => Jobs.CompleteQualityControlAsync(_selected.Id, qc.Id, request),
            acceptWithRemarks ? "تم اعتماد الجاهزية بتحفظ. التسليم من طلبات العملاء." : hasFailure ? "تم تسجيل فشل الجودة وفتح مسار المعالجة." : "تم اجتياز فحص الجودة واعتماد الجاهزية للتسليم.");
    }

    private Task ReadyAsync()
    {
        if (_selected is not { StatusKey: "QCPassed" } job || job.Remakes.Count > 0 || job.Breakages.Count > 0 || job.LatestQualityCheck?.Result != "Passed")
        { Snackbar.Error("يجب اجتياز آخر فحص وإغلاق المعالجات قبل اعتماد الجاهزية."); return Task.CompletedTask; }
        return MutateAsync(() => Jobs.ReadyAsync(job.Id, new OpticalJobActionRequest(job.RowVersion)), "تم اعتماد جاهزية الطلب للتسليم من طلبات العملاء.");
    }
    private Task OpenPurchaseRequestAsync(Guid id)
    {
        Navigation.NavigateTo($"/purchases/requests?openId={id:D}");
        return Task.CompletedTask;
    }
    private async Task CancelAsync()
    {
        if (_selected is null || _selected.StatusKey is "Delivered" or "Cancelled") return;
        if (_selected.Remakes.Count > 0 || _selected.Breakages.Count > 0) { Snackbar.Error("توجد معالجات مفتوحة يجب استكمالها قبل الإلغاء."); return; }
        if (!await ConfirmAsync("إلغاء أمر المعمل سيوقف سير العمل. هل تؤكد الإلغاء؟")) return;
        await MutateAsync(() => Jobs.CancelAsync(_selected.Id, new OpticalJobActionRequest(_selected.RowVersion)), "تم إلغاء أمر المعمل.");
    }

    private async Task RecordBreakageAsync()
    {
        if (_selected is null || !Guid.TryParse(_selected.BreakageLineId, out var lineId)) { Snackbar.Error("اختر سطر العدسة/الإطار المتضرر."); return; }
        var line = _selected.Lines.FirstOrDefault(x => x.Id == lineId);
        if (line?.ProductVariantId is null) { Snackbar.Error("السطر المختار لا يحتوي SKU صالحًا لتسجيل الكسر."); return; }
        Guid? warehouseId = null;
        if (_selected.BreakageRequiresReplacement)
        {
            if (!Guid.TryParse(_selected.BreakageWarehouseId, out var parsedWarehouse)) { Snackbar.Error("اختر مخزن البديل."); return; }
            warehouseId = parsedWarehouse;
        }
        if (_selected.StatusKey is not ("InProduction" or "AwaitingQC")) { Snackbar.Error("لا يمكن تسجيل كسر إلا أثناء التصنيع أو الجودة."); return; }
        if (string.IsNullOrWhiteSpace(_selected.BreakageReasonText)) { Snackbar.Error("اكتب سبب الكسر."); return; }
        if (_selected.BreakageQuantity <= 0m || _selected.BreakageQuantity > line.Quantity) { Snackbar.Error("كمية الكسر غير صالحة."); return; }
        var eye = line.EyeText == "OD" ? EyeSide.RightOD : line.EyeText == "OS" ? EyeSide.LeftOS : (EyeSide?)null;
        var breakageSignature = $"{_selected.Id:D}:{line.Id:D}:{_selected.BreakageQuantity}:{_selected.BreakageRequiresReplacement}:{warehouseId}:{_selected.BreakageReasonCode}:{_selected.BreakageReasonText}";
        if (_breakageSignature != breakageSignature)
        {
            _breakageSignature = breakageSignature;
            _breakageKey = $"LAB-{_selected.Id:N}-{Guid.NewGuid():N}";
        }
        var request = new RecordOpticalJobBreakageRequest(line.Id, line.ProductVariantId.Value, eye,
            _selected.BreakageQuantity, _selected.BreakageReasonCode, _selected.BreakageReasonText,
            ParseGuid(_selected.TechnicianId), _selected.BreakageRequiresReplacement, warehouseId, _selected.RowVersion,
            _breakageKey);
        var jobId = _selected.Id;
        await MutateAsync(() => Jobs.RecordBreakageAsync(jobId, request), "تم تسجيل الكسر ومعالجة البديل حسب التوفر.",
            () => Jobs.CheckBreakagePostingAsync(jobId, request));
    }

    private async Task CreateRemakeAsync()
    {
        if (_selected is not { } job || job.StatusKey != "InProduction") { Snackbar.Error("إضافة معالجة متاحة أثناء التصنيع فقط."); return; }
        if (!Guid.TryParse(job.RemakeLineId, out var lineId)) { Snackbar.Error("اختر البند المطلوب معالجته."); return; }
        var line = job.Lines.FirstOrDefault(x => x.Id == lineId);
        if (line is null || job.RemakeQuantity <= 0m || job.RemakeQuantity > line.Quantity) { Snackbar.Error("كمية المعالجة غير صالحة."); return; }
        if (string.IsNullOrWhiteSpace(job.RemakeReason) || job.RemakeReason.Length > 1000) { Snackbar.Error("حدد سبب المعالجة (حتى 1000 حرف)."); return; }
        if (HasPendingTreatment(job, lineId)) { Snackbar.Error("توجد معالجة لهذا البند لم تستكمل."); return; }
        var warehouse = job.TreatmentIsRework ? null : ParseGuid(job.RemakeWarehouseId);
        if (!job.TreatmentIsRework && line.ProductVariantId.HasValue && !warehouse.HasValue) { Snackbar.Error("اختر مخزن البديل."); return; }
        var request = new CreateOpticalJobRemakeRequest(lineId, null, null, job.TreatmentIsRework ? null : line.ProductVariantId,
            job.RemakeQuantity, job.RemakeReason!, warehouse, job.RowVersion, job.TreatmentIsRework);
        await MutateAsync(() => Jobs.CreateRemakeAsync(job.Id, request), "تم حفظ المعالجة.");
    }

    private static bool HasPendingTreatment(UiOpticalJobDetailsModel job, Guid lineId) => job.Remakes.Any(r =>
        r.OpticalJobLineId == lineId && r.Status is ("Open" or "Ready" or "AwaitingMaterials" or "InProduction"));

    private Task StartRemakeAsync(Guid remakeId)
    {
        var remake = _selected?.Remakes.FirstOrDefault(x => x.Id == remakeId);
        if (_selected is null || remake is null) return Task.CompletedTask;
        if (_selected.StatusKey is not ("InProduction" or "AwaitingQC" or "QCPassed")) { Snackbar.Error("لا يمكن بدء المعالجة في هذه المرحلة."); return Task.CompletedTask; }
        var warehouseId = remake.WarehouseId ?? ParseGuid(_selected.RemakeWarehouseId);
        var reopenOnly = _selected.StatusKey == "QCPassed" && remake.Status is ("InProduction" or "AwaitingQC") || _selected.StatusKey == "AwaitingQC" && remake.Status == "InProduction";
        if (!reopenOnly && !remake.IsRework && remake.ProductVariantId.HasValue && !remake.ReplacementIssued && !warehouseId.HasValue)
        {
            Snackbar.Error("اختر مخزن البديل قبل بدء إعادة التصنيع.");
            return Task.CompletedTask;
        }
        var jobId = _selected.Id;
        var request = new OpticalJobRemakeActionRequest(_selected.RowVersion, remake.RowVersion, warehouseId);
        return MutateAsync(
            () => Jobs.StartRemakeAsync(jobId, remakeId, request),
            "تم تحديث إعادة التصنيع حسب توفر البديل.",
            () => Jobs.CheckRemakePostingAsync(jobId, remakeId, warehouseId));
    }

    private Task CancelTreatmentAsync((Guid Id, string Reason) value)
    {
        var job = _selected;
        var remake = job?.Remakes.FirstOrDefault(x => x.Id == value.Id);
        if (job is null || remake is null || string.IsNullOrWhiteSpace(value.Reason)) { Snackbar.Error("حدد سبب إلغاء المعالجة."); return Task.CompletedTask; }
        var reason = value.Reason.Trim();
        if (reason.Length > 500) { Snackbar.Error("سبب الإلغاء يجب ألا يتجاوز 500 حرف."); return Task.CompletedTask; }
        var request = new OpticalJobRemakeActionRequest(job.RowVersion, remake.RowVersion, CancellationReason: reason);
        return MutateAsync(() => Jobs.StartRemakeAsync(job.Id, remake.Id, request), "تم إلغاء المعالجة وفك حجز البديل.",
            () => Jobs.CheckRemakePostingAsync(job.Id, remake.Id, null, cancelTreatment: true));
    }

    private Task RefreshReplacementAsync(Guid remakeId)
    {
        var job = _selected;
        var remake = job?.Remakes.FirstOrDefault(x => x.Id == remakeId);
        if (job is null || remake?.WarehouseId is not Guid warehouse) return Task.CompletedTask;
        var request = new OpticalJobRemakeActionRequest(job.RowVersion, remake.RowVersion, warehouse, ChangeWarehouseOnly: true);
        return MutateAsync(() => Jobs.StartRemakeAsync(job.Id, remake.Id, request), "تم تحديث توفر البديل وحجزه.",
            () => Jobs.CheckRemakePostingAsync(job.Id, remake.Id, warehouse, changeWarehouseOnly: true));
    }

    private Task ChangeWarehouseAsync(Guid remakeId)
    {
        var job = _selected;
        var remake = job?.Remakes.FirstOrDefault(x => x.Id == remakeId);
        if (job is null || remake is null || job.StatusKey is not ("InProduction" or "AwaitingQC" or "QCPassed") ||
            remake.Status != "AwaitingMaterials" || remake.IsRework || remake.ReplacementIssued || !remake.ProductVariantId.HasValue)
        { Snackbar.Error("تغيير المخزن متاح فقط قبل صرف البديل وللمعالجات المنتظرة للمواد."); return Task.CompletedTask; }
        var warehouseId = ParseGuid(job.RemakeWarehouseId);
        if (!warehouseId.HasValue) { Snackbar.Error("اختر مخزن البديل."); return Task.CompletedTask; }
        var request = new OpticalJobRemakeActionRequest(job.RowVersion, remake.RowVersion, warehouseId, ChangeWarehouseOnly: true);
        return MutateAsync(() => Jobs.StartRemakeAsync(job.Id, remakeId, request),
            "تم اعتماد المخزن البديل. يمكنك بدء المعالجة؛ راجع سجل الحالة بشأن طلب التوريد السابق.",
            () => Jobs.CheckRemakePostingAsync(job.Id, remakeId, warehouseId, changeWarehouseOnly: true));
    }

    private Task SendRemakeToQcAsync(Guid remakeId)
    {
        var remake = _selected?.Remakes.FirstOrDefault(x => x.Id == remakeId);
        if (_selected is null || remake is null) return Task.CompletedTask;
        return MutateAsync(
            () => Jobs.SendRemakeToQualityControlAsync(_selected.Id, remakeId, new OpticalJobRemakeActionRequest(_selected.RowVersion, remake.RowVersion)),
            "تم إرسال إعادة التصنيع إلى فحص الجودة.");
    }

    private async Task MutateAsync(Func<Task<ApiCallResult<OpticalJobDetailsDto>>> action, string success,
        Func<Task<ApiCallResult<OpticalPostingReadinessDto>>>? preflight = null)
    {
        if (_selected is null || _mutationInProgress) return;
        _mutationInProgress = true;
        State.IsBusy = true;
        try
        {
            if (preflight is not null)
            {
                var check = await preflight();
                if (!check.Succeeded)
                {
                    if (check.Error is not null) ApiFeedback.Show(check.Error); else ApiFeedback.ShowUnexpected();
                    return;
                }
                if (check.Value is null || !check.Value.IsReady)
                {
                    Snackbar.Error(check.Value?.Message ?? "تعذر التحقق من جاهزية ترحيل المعمل.");
                    return;
                }
            }
            var result = await action();
            if (!result.Succeeded) { if (result.Error is not null) ApiFeedback.Show(result.Error); else ApiFeedback.ShowUnexpected(); return; }
            if (result.Value is not null) ApplyDetails(result.Value);
            _materialIssueSignature = null;
            _materialIssueKey = null;
            _breakageSignature = null;
            _breakageKey = null;
            Snackbar.Success(success);
            if (!IsProductionRoute) await LoadAsync();
        }
        catch (ApiClientException ex) { ApiFeedback.Show(ex.Error); }
        catch { ApiFeedback.ShowUnexpected(); }
        finally { State.IsBusy = false; _mutationInProgress = false; }
    }

    private Task<bool> ConfirmAsync(string message) => Dialogs.ConfirmAsync("تأكيد العملية", message, AlertTone.Warning, "تأكيد", "رجوع");

    private void ApplyDetails(OpticalJobDetailsDto dto)
    {
        State.Selected = dto; _selected = SalesWorkflowUiMapper.ToUi(dto); _openedJobId = dto.Id;
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchTechniciansAsync(string search, CancellationToken ct)
    {
        var page = await Employees.GetPageAsync(new PageRequest { PageNumber = 1, PageSize = 30, Search = string.IsNullOrWhiteSpace(search) ? null : search, SortBy = "EmployeeCode" }, ct);
        return page.Items.Where(x => x.IsActive && x.IsTechnician).Select(x => new UiLookupItem(x.Id.ToString("D"), $"{x.EmployeeCode} - {x.DisplayName}", x.JobTitleName, "fa-solid fa-user-gear")).ToArray();
    }

    private Task<IReadOnlyList<UiLookupItem>> SearchBreakageWarehousesAsync(string search, CancellationToken ct) => SearchWarehousesAsync(ParseGuid(_selected?.BreakageLineId), search, ct);
    private Task<IReadOnlyList<UiLookupItem>> SearchMaterialWarehousesAsync(string search, CancellationToken ct) => SearchWarehousesAsync(ParseGuid(_selected?.MaterialLineId), search, ct);
    private Task<IReadOnlyList<UiLookupItem>> SearchRemakeWarehousesAsync(string search, CancellationToken ct) => SearchWarehousesAsync(ParseGuid(_selected?.RemakeLineId), search, ct);
    private Task<IReadOnlyList<UiLookupItem>> SearchQcWarehousesAsync(string search, CancellationToken ct) => SearchWarehousesAsync(ParseGuid(_selected?.QcRemakeLineId), search, ct);

    private async Task<IReadOnlyList<UiLookupItem>> SearchAlternativeWarehousesAsync(string search, CancellationToken ct)
    {
        var job = _selected;
        var lineId = ParseGuid(job?.RemakeLineId);
        var variantId = job?.Lines.FirstOrDefault(x => x.Id == lineId)?.ProductVariantId;
        if (job is null || !variantId.HasValue) return [];
        var required = job.RemakeQuantity;
        var rows = await Sales.SearchWarehousesAsync(variantId, search, 30, false, ct, allowsSalesAllocation: true);
        return rows.Where(x => x.IsActive && x.AllowsSalesAllocation).Select(x => new UiLookupItem(x.Id.ToString("D"), $"{x.Code} - {x.Name}",
            $"الكمية المتاحة: {x.AvailableQuantity.GetValueOrDefault():0.###}", "fa-solid fa-warehouse", x.AvailableQuantity.GetValueOrDefault() < required)).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchWarehousesAsync(Guid? lineId, string search, CancellationToken ct)
    {
        var variantId = lineId.HasValue ? _selected?.Lines.FirstOrDefault(x => x.Id == lineId.Value)?.ProductVariantId : null;
        if (!variantId.HasValue) return [];
        var rows = await Sales.SearchWarehousesAsync(variantId, search, 30, false, ct, allowsSalesAllocation: true);
        return rows.Where(x => x.IsActive && x.AllowsSalesAllocation).Select(x => new UiLookupItem(x.Id.ToString("D"), $"{x.Code} - {x.Name}", $"الكمية المتاحة: {x.AvailableQuantity.GetValueOrDefault():0.###}", "fa-solid fa-warehouse")).ToArray();
    }

    private static Guid? ParseGuid(string? value) => Guid.TryParse(value, out var id) ? id : null;
}
