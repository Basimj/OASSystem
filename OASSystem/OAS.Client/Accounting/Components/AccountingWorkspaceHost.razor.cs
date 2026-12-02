using System.Text.Json;
using Microsoft.AspNetCore.Components;
using OAS.Client.Accounting.Common;
using OAS.Client.Accounting.Services;
using OAS.Client.Accounting.Workspace;
using OAS.Client.Common.Feedback.Services;
using OAS.Client.Printing.Services;
using OAS.Client.Purchasing.Services;
using OAS.Client.Sales.Services;
using OAS.Contracts.Purchasing.Enums;
using OAS.UiLib.Core.Models.Purchasing;
using OAS.Client.Services.Http;
using OAS.Contracts.Accounting.Accounts;
using OAS.Contracts.Accounting.BankAccounts;
using OAS.Contracts.Accounting.CashAccounts;
using OAS.Contracts.Accounting.CashShifts;
using OAS.Contracts.Accounting.CostCenters;
using OAS.Contracts.Accounting.Currencies;
using OAS.Contracts.Accounting.EmployeeAccounts;
using OAS.Contracts.Accounting.Customers;
using OAS.Contracts.Accounting.Enums;
using OAS.Contracts.Accounting.Expenses;
using OAS.Contracts.Accounting.FiscalPeriods;
using OAS.Contracts.Accounting.FiscalYears;
using OAS.Contracts.Accounting.Journals;
using OAS.Contracts.Accounting.PaymentAllocations;
using OAS.Contracts.Accounting.PaymentVouchers;
using OAS.Contracts.Accounting.PostingProfiles;
using OAS.Contracts.Accounting.ReceiptVouchers;
using OAS.Contracts.Accounting.Reports;
using OAS.Contracts.Accounting.Suppliers;
using OAS.Contracts.Common.Pagination;
using OAS.UiLib.Components.Accounting.Accounts;
using OAS.UiLib.Components.Accounting.Journals;
using OAS.UiLib.Components.Accounting.PostingProfiles;
using OAS.UiLib.Components.Accounting.Vouchers;
using OAS.UiLib.Components.Accounting.Workspace;
using OAS.UiLib.Core.Enums;
using OAS.UiLib.Core.Models;
using OAS.UiLib.Services.Dialogs;
using OAS.UiLib.Services.Feedback;
using AccountingRecordItem = OAS.UiLib.Components.Accounting.Workspace.UiAccountingRecordList.RecordItem;
using AccountingDetailItem = OAS.UiLib.Components.Accounting.Workspace.UiAccountingRecordList.DetailItem;
using UiSettlementPartyKind = OAS.UiLib.Components.Accounting.Vouchers.UiVoucherSettlementLinesEditor.SettlementPartyKind;
using UiPaymentMethodKind = OAS.UiLib.Components.Accounting.Vouchers.UiVoucherSettlementLinesEditor.PaymentMethodKind;
using UiExchangeRateSourceKind = OAS.UiLib.Components.Accounting.Vouchers.UiVoucherSettlementLinesEditor.ExchangeRateSourceKind;

namespace OAS.Client.Accounting.Components;

public partial class AccountingWorkspaceHost : IDisposable
{
    [Inject] private IAccountingWorkspaceState Workspace { get; set; } = default!;
    [Inject] private ISalesClientService SalesService { get; set; } = default!;
    [Inject] private IPurchasingClientService PurchasingService { get; set; } = default!;
    [Inject] private IAccountingClientService AccountingService { get; set; } = default!;
    [Inject] private OasApiClient VoucherFundsApi { get; set; } = default!;
    [Inject] private IUiSnackbarService Snackbar { get; set; } = default!;
    [Inject] private IUiDialogService Dialog { get; set; } = default!;
    [Inject] private IApiFeedbackService ApiFeedback { get; set; } = default!;
    [Inject] private IPrintingClientService PrintingService { get; set; } = default!;

    [Parameter] public AccountingEntityType? Section { get; set; }
    [Parameter] public Guid? InitialRecordId { get; set; }
    [Parameter] public string? InitialJournalStatus { get; set; }
    [Parameter] public Guid? InitialPurchaseInvoiceId { get; set; }
    private Guid? _openedFromPurchaseInvoiceId;
    [Parameter] public Guid? InitialSalesInvoiceId { get; set; }
    private Guid? _openedFromSalesInvoiceId;

    private const int PageSize = 25;
    private bool _isLoading;
    private bool _isPrinting;
    private bool _initialized;
    private AccountingEntityType? _loadedSection;
    private Guid? _loadedInitialRecordId;
    private string? _loadedInitialJournalStatus;

    private string _accountTreeSearch = string.Empty;
    private int _accountTreeExpandAllKey;
    private int _accountTreeCollapseAllKey;
    private bool _accountTreeExpanded;
    // The tree toolbar toggles between expanding and collapsing all branches.
    private string AccountTreeToggleText => _accountTreeExpanded ? "طي الكل" : "توسيع الكل";
    private string AccountTreeToggleIcon => _accountTreeExpanded
        ? "fa-solid fa-square-minus"
        : "fa-solid fa-square-plus";
    private bool _accountOverviewLoading;
    private Guid? _accountOverviewAccountId;
    private AccountOverviewMetrics _accountOverview = AccountOverviewMetrics.Empty;
    private (DateOnly From, DateOnly To, string Caption)? _currentAccountingPeriod;
    private string? _baseCurrencyText;

    private readonly Dictionary<AccountingEntityType, string> _searchByEntity = [];
    private readonly Dictionary<AccountingEntityType, int> _pageByEntity = [];

    private readonly Dictionary<Guid, UiLookupItem> _accountLookups = [];
    private readonly Dictionary<Guid, AccountDto> _accountDtos = [];
    private readonly Dictionary<Guid, UiLookupItem> _costCenterLookups = [];
    private readonly Dictionary<Guid, UiLookupItem> _fiscalYearLookups = [];
    private readonly Dictionary<Guid, FiscalYearDto> _fiscalYearDtos = [];
    private readonly Dictionary<Guid, UiLookupItem> _fiscalPeriodLookups = [];
    private readonly Dictionary<Guid, UiLookupItem> _cashAccountLookups = [];
    private readonly Dictionary<Guid, CashAccountDto> _cashAccountDtos = [];
    private readonly Dictionary<Guid, CurrencyDto> _currencyDtos = [];
    private readonly Dictionary<Guid, UiLookupItem> _bankAccountLookups = [];
    private readonly Dictionary<Guid, BankAccountDto> _bankAccountDtos = [];
    private readonly Dictionary<Guid, UiLookupItem> _expenseTypeLookups = [];
    private readonly Dictionary<Guid, UiLookupItem> _paymentSourceLookups = [];
    private readonly Dictionary<Guid, UiLookupItem> _customerLookups = [];
    private readonly Dictionary<Guid, UiLookupItem> _supplierLookups = [];
    private readonly Dictionary<Guid, UiLookupItem> _currencyLookups = [];
    private readonly Dictionary<Guid, UiLookupItem> _employeeAccountLookups = [];

    private PagedResult<AccountDto> _accountsPage = new();
    private PagedResult<JournalEntryDto> _journalsPage = new();
    private PagedResult<ReceiptVoucherDto> _receiptsPage = new();
    private PagedResult<PaymentVoucherDto> _paymentsPage = new();
    private PagedResult<CashAccountDto> _cashAccountsPage = new();
    private IReadOnlyList<IGrouping<Guid, CashAccountDto>> _cashBoxGroups = [];
    private PagedResult<BankAccountDto> _bankAccountsPage = new();
    private PagedResult<CashShiftDto> _cashShiftsPage = new();
    private PagedResult<ExpenseDto> _expensesPage = new();
    private PagedResult<ExpenseTypeDto> _expenseTypesPage = new();
    private PagedResult<FiscalYearDto> _fiscalYearsPage = new();
    private PagedResult<FiscalPeriodDto> _fiscalPeriodsPage = new();
    private PagedResult<CostCenterDto> _costCentersPage = new();

    // Years are browsed as master records; periods remain server-paged inside the chosen year.
    private Guid? _selectedFiscalYearId;
    private bool _fiscalActionBusy;
    private string _costCenterStatusFilter = string.Empty;
    private IReadOnlyList<CostCenterDto> _allCostCenters = [];
    private readonly HashSet<Guid> _expandedCostCenterIds = [];
    private sealed record CostCenterTreeRow(CostCenterDto Center, int Depth, bool HasChildren, bool IsExpanded);

    private PagedResult<PostingProfileDto> _postingProfilesPage = new();
    private string _postingProfileModuleFilter = string.Empty;
    private string _postingProfileDocumentFilter = string.Empty;
    private string _postingProfileStatusFilter = string.Empty;
    private bool _postingProfileActionBusy;
    private long? _postingProfileActiveCount;
    private long? _postingProfileInactiveCount;
    private long? _postingProfileTotalCount => _postingProfileActiveCount.HasValue && _postingProfileInactiveCount.HasValue
        ? _postingProfileActiveCount.Value + _postingProfileInactiveCount.Value : null;

    private async Task RefreshPostingProfileCountsAsync()
    {
        try
        {
            // Always global counts, independent of search/filter/pagination.
            var active = await AccountingService.GetPostingProfilesPageAsync(new PageRequest { PageNumber = 1, PageSize = 1, Status = "active" });
            var inactive = await AccountingService.GetPostingProfilesPageAsync(new PageRequest { PageNumber = 1, PageSize = 1, Status = "inactive" });
            _postingProfileActiveCount = active.TotalCount;
            _postingProfileInactiveCount = inactive.TotalCount;
        }
        catch
        {
            _postingProfileActiveCount = null;
            _postingProfileInactiveCount = null;
        }
    }

    private async Task OnPostingModuleFilterChanged(ChangeEventArgs e)
    {
        _postingProfileModuleFilter = e.Value?.ToString() ?? string.Empty;
        _postingProfileDocumentFilter = string.Empty;
        await RefreshPostingProfilesAsync();
    }
    private async Task OnPostingDocumentFilterChanged(ChangeEventArgs e)
    {
        _postingProfileDocumentFilter = e.Value?.ToString() ?? string.Empty;
        await RefreshPostingProfilesAsync();
    }
    private async Task OnPostingStatusFilterChanged(ChangeEventArgs e)
    {
        _postingProfileStatusFilter = e.Value?.ToString() ?? string.Empty;
        await RefreshPostingProfilesAsync();
    }
    private async Task RefreshPostingProfilesAsync()
    {
        _pageByEntity[AccountingEntityType.PostingProfiles] = 1;
        try { await LoadEntityListAsync(AccountingEntityType.PostingProfiles); }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
    }

    private bool CanChangePostingProfileStatus =>
        !_postingProfileActionBusy &&
        Workspace.ActiveTab is { IsNew: false, IsEditMode: false, IsDirty: false,
            IsSaving: false, EntityType: AccountingEntityType.PostingProfiles,
            EntityId: Guid, Model: PostingProfileEditor.FormModel };

    private async Task ChangePostingProfileStatusAsync(bool active)
    {
        if (!CanChangePostingProfileStatus ||
            Workspace.ActiveTab is not { EntityId: Guid id,
                Model: PostingProfileEditor.FormModel model } tab ||
            model.IsActive == active) return;

        _postingProfileActionBusy = true;
        try
        {
            // Show the affected active profile before switching; the server remains
            // responsible for enforcing single-active-profile and concurrency.
            string predecessor = "لا يوجد ملف نشط آخر في هذا النطاق.";
            if (active)
            {
                var matches = await AccountingService.GetPostingProfilesPageAsync(new PageRequest
                {
                    PageSize = PageRequest.MaximumPageSize,
                    PostingModule = model.Module,
                    PostingDocumentType = model.DocumentType,
                    Status = "active"
                });
                var competing = matches.Items.Where(x => x.Id != id).ToArray();
                if (competing.Length > 0)
                    predecessor = "سيتعطل الملف الحالي: " + string.Join("، ", competing.Select(x => $"{x.Code} — {x.Name}"));
            }
            var action = active ? "تفعيل" : "تعطيل";
            if (!await Dialog.ConfirmAsync($"تأكيد {action} ملف الترحيل",
                $"الملف: {model.Code} — {model.Name}\nالوحدة: {PostingProfileUiCatalog.ModuleText(model.Module)}\n" +
                $"نوع المستند: {PostingProfileUiCatalog.DocumentText(model.DocumentType)}\n" +
                (active ? predecessor : "لن يُستخدم الملف بعد تعطيله لترحيل مستندات جديدة.") +
                "\nتأكد من سلامة الأدوار والحسابات قبل المتابعة.",
                active ? AlertTone.Warning : AlertTone.Danger,
                confirmText: action, cancelText: "رجوع")) return;

            await AccountingService.SetPostingProfileStatusAsync(id,
                new SetPostingProfileStatusRequest(active, model.RowVersion));
            await LoadExistingRecordAsync(tab, id);
            await LoadEntityListAsync(AccountingEntityType.PostingProfiles);
            Snackbar.Success(active ? "تم تفعيل ملف الترحيل." : "تم تعطيل ملف الترحيل.");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
        finally { _postingProfileActionBusy = false; }
    }

    private PagedResult<PaymentAllocationDto> _allocationsPage = new();

    // Each accounting page owns its own visible tab strip: one permanent list tab
    // plus the new/open records that belong to that page. Tabs from other accounting
    // pages remain in state but are never mixed into the current page strip.
    private IReadOnlyList<UiApplicationTabItem> WorkspaceTabs
    {
        get
        {
            if (!Section.HasValue) return [];

            var section = Section.Value;
            var allowedEditors = GetEditorEntityTypesForSection(section);

            return Workspace.Tabs
                .Where(t =>
                    (t.IsListTab && t.EntityType == section) ||
                    (!t.IsListTab && allowedEditors.Contains(t.EntityType)))
                .Select(t => new UiApplicationTabItem(
                    t.TabId,
                    section == AccountingEntityType.ReceiptVouchers && t.IsListTab ? "السندات" : t.Title,
                    GetSectionRoute(section),
                    t.GetIconCss(),
                    Workspace.ActiveTabId == t.TabId,
                    CanClose: !t.IsListTab && t.CanClose))
                .ToArray();
        }
    }

    private AccountingEntityType CurrentListEntity => Section ?? AccountingEntityType.Accounts;

    private string CurrentTabsAriaLabel => Section.HasValue
        ? $"تبويبات {Workspace.Tabs.FirstOrDefault(t => t.IsListTab && t.EntityType == Section.Value)?.Title ?? "المحاسبة"}"
        : "تبويبات المحاسبة";

    private AccountingEntityType CurrentSearchEntity => Section == AccountingEntityType.Expenses && _showExpenseTypes
        ? AccountingEntityType.ExpenseTypes : CurrentListEntity;
    private string CurrentSearch => GetSearch(CurrentSearchEntity);

    // Server-side filters: status is part of the API request and therefore affects totals and paging.
    private readonly Dictionary<AccountingEntityType, string> _cashBankStatusFilters = [];
    private string CashBankStatusFilter => Section.HasValue
        ? _cashBankStatusFilters.GetValueOrDefault(Section.Value) ?? string.Empty
        : string.Empty;

    private async Task OnCashBankStatusFilterChanged(ChangeEventArgs change)
    {
        if (!Section.HasValue) return;
        _cashBankStatusFilters[Section.Value] = change.Value?.ToString() ?? string.Empty;
        _pageByEntity[Section.Value] = 1;
        await LoadEntityListAsync(Section.Value);
    }

    private Task OpenCashAccountRecord(Guid id) => OpenRecordInTab(AccountingEntityType.CashAccounts, id, "صندوق");
    private Task OpenBankAccountRecord(Guid id) => OpenRecordInTab(AccountingEntityType.BankAccounts, id, "حساب بنكي");
    private Task OpenCashShiftRecord(Guid id) => OpenRecordInTab(AccountingEntityType.CashShifts, id, "وردية");
    private string GetShiftCurrencyLabel(Guid? cashId)
    {
        if (!cashId.HasValue || !_cashAccountDtos.TryGetValue(cashId.Value, out var cash)) return "العملة غير متاحة";
        return GetCurrencyLookup(cash.CurrencyId)?.PrimaryText ?? "العملة غير متاحة";
    }
    private int GetShiftCurrencyDecimals(Guid? cashId)
    {
        if (!cashId.HasValue || !_cashAccountDtos.TryGetValue(cashId.Value, out var cash) ||
            !cash.CurrencyId.HasValue || !_currencyDtos.TryGetValue(cash.CurrencyId.Value, out var currency)) return 2;
        return Math.Clamp((int)currency.DecimalPlaces, 0, 6);
    }
    private string FormatShiftAmount(Guid? cashId, decimal amount) =>
        amount.ToString($"N{GetShiftCurrencyDecimals(cashId)}");
    private readonly Dictionary<AccountingEntityType, string> _voucherStatusFilters = [];
    private string? _journalStatusFilter;
    private string CurrentJournalStatusFilter => _journalStatusFilter ?? InitialJournalStatus ?? string.Empty;

    private async Task ChangeJournalStatusFilterAsync(string value)
    {
        _journalStatusFilter = value;
        _pageByEntity[AccountingEntityType.Journals] = 1;
        await LoadEntityListAsync(AccountingEntityType.Journals);
    }

    private readonly Dictionary<AccountingEntityType, string> _voucherAllocationFilters = [];
    private string CurrentVoucherAllocationFilter => _voucherAllocationFilters.GetValueOrDefault(CurrentListEntity) ?? string.Empty;
    private async Task SetVoucherAllocationFilter(string value)
    {
        _voucherAllocationFilters[CurrentListEntity] = value;
        _pageByEntity[CurrentListEntity] = 1;
        await LoadEntityListAsync(CurrentListEntity);
    }

    private string CurrentVoucherStatusFilter => _voucherStatusFilters.GetValueOrDefault(CurrentListEntity) ?? string.Empty;
    private async Task SetVoucherStatusFilter(string value)
    {
        _voucherStatusFilters[CurrentListEntity] = value;
        _pageByEntity[CurrentListEntity] = 1;
        await LoadEntityListAsync(CurrentListEntity);
    }


    private bool _showExpenseTypes;
    private string _expenseTypeStatusFilter = string.Empty;
    private string _expenseStatusFilter = string.Empty;
    private string _expensePaymentFilter = string.Empty;
    private Guid? _expenseTypeFilter;
    private DateOnly? _expenseDateFrom;
    private DateOnly? _expenseDateTo;
    private string ExpenseDateFromText => _expenseDateFrom?.ToString("yyyy-MM-dd") ?? string.Empty;
    private string ExpenseDateToText => _expenseDateTo?.ToString("yyyy-MM-dd") ?? string.Empty;

    private void SetExpenseView(bool showTypes) => _showExpenseTypes = showTypes;

    private async Task OnExpenseTypeStatusChanged(ChangeEventArgs e)
    {
        _expenseTypeStatusFilter = e.Value?.ToString() ?? string.Empty;
        _pageByEntity[AccountingEntityType.ExpenseTypes] = 1;
        await LoadEntityListAsync(AccountingEntityType.ExpenseTypes);
    }

    private async Task ReloadFilteredExpensesAsync()
    {
        _pageByEntity[AccountingEntityType.Expenses] = 1;
        await LoadEntityListAsync(AccountingEntityType.Expenses);
    }
    private async Task OnExpenseStatusChanged(ChangeEventArgs e)
    {
        _expenseStatusFilter = e.Value?.ToString() ?? string.Empty;
        await ReloadFilteredExpensesAsync();
    }
    private async Task OnExpensePaymentChanged(ChangeEventArgs e)
    {
        _expensePaymentFilter = e.Value?.ToString() ?? string.Empty;
        await ReloadFilteredExpensesAsync();
    }
    private async Task OnExpenseTypeFilterChanged(string? value)
    {
        _expenseTypeFilter = Guid.TryParse(value, out var id) ? id : null;
        await ReloadFilteredExpensesAsync();
    }
    private async Task OnExpenseDateFromChanged(ChangeEventArgs e)
    {
        _expenseDateFrom = ParseExpenseFilterDate(e.Value?.ToString());
        await ReloadFilteredExpensesAsync();
    }
    private async Task OnExpenseDateToChanged(ChangeEventArgs e)
    {
        _expenseDateTo = ParseExpenseFilterDate(e.Value?.ToString());
        await ReloadFilteredExpensesAsync();
    }
    private static DateOnly? ParseExpenseFilterDate(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date) ? date : null;

    private string CurrentSearchPlaceholder => CurrentSearchEntity switch
    {
        AccountingEntityType.Accounts => "بحث بالكود أو اسم الحساب...",
        AccountingEntityType.Journals => "بحث برقم القيد أو البيان...",
        AccountingEntityType.ReceiptVouchers => "بحث برقم سند القبض أو البيان...",
        AccountingEntityType.PaymentVouchers => "بحث برقم سند الصرف أو البيان...",
        AccountingEntityType.CashAccounts => "بحث بالكود أو اسم الصندوق...",
        AccountingEntityType.BankAccounts => "بحث بالكود أو اسم البنك أو رقم الحساب...",
        AccountingEntityType.CashShifts => "بحث برقم الوردية...",
        AccountingEntityType.Expenses => "بحث برقم المصروف أو المستفيد أو البيان...",
        AccountingEntityType.ExpenseTypes => "بحث بالكود أو اسم نوع المصروف...",
        AccountingEntityType.FiscalYears => "بحث بكود أو اسم السنة المالية...",
        AccountingEntityType.PostingProfiles => "بحث بكود أو اسم ملف الترحيل...",
        AccountingEntityType.CostCenters => "بحث بكود أو اسم مركز التكلفة...",
        _ => "بحث..."
    };


    private Guid? SelectedAccountId =>
        Section == AccountingEntityType.Accounts &&
        Workspace.ActiveTab is { IsListTab: false, EntityType: AccountingEntityType.Accounts, EntityId: Guid id }
            ? id
            : null;

    private IReadOnlyList<AccountTreeNode> AccountTreeNodes => BuildAccountTreeNodes();

    private IReadOnlyList<AccountTreeNode> FilteredAccountTreeNodes =>
        string.IsNullOrWhiteSpace(_accountTreeSearch)
            ? AccountTreeNodes
            : FilterAccountTree(AccountTreeNodes, _accountTreeSearch);

    private string AccountBalanceText => FormatAccountAmount(_accountOverview.Balance);
    private string AccountPeriodDebitText => FormatAccountAmount(_accountOverview.PeriodDebit);
    private string AccountPeriodCreditText => FormatAccountAmount(_accountOverview.PeriodCredit);
    private string AccountLastMovementText => _accountOverview.LastMovementDate?.ToString("yyyy/MM/dd") ?? "لا توجد حركة";

    private bool CanEditActive =>
        Workspace.ActiveTab is { IsListTab: false, IsNew: false, IsEditMode: false, IsLoading: false, IsSaving: false } tab &&
        tab.EntityType != AccountingEntityType.CashShifts &&
        IsRecordEditable(tab);

    private bool ShowStandardEditActions => Workspace.ActiveTab?.Model switch
    {
        ReceiptVoucherEditor.FormModel m => m.Status == ReceiptVoucherStatus.Draft,
        PaymentVoucherEditor.FormModel m => m.Status == PaymentVoucherStatus.Draft,
        _ => true
    };

    private bool CanSaveActive =>
        Workspace.ActiveTab is { IsListTab: false, IsSaving: false } tab &&
        (tab.IsNew || tab.IsEditMode) &&
        IsRecordEditable(tab);

    private bool CanCancelActive =>
        Workspace.ActiveTab is { IsListTab: false, IsSaving: false } tab &&
        (tab.IsNew || tab.IsEditMode);

    private bool CanPrintActive =>
        Workspace.ActiveTab is
        {
            IsListTab: false,
            IsNew: false,
            IsEditMode: false,
            IsDirty: false,
            IsSaving: false
        } tab &&
        tab.EntityType is AccountingEntityType.ReceiptVouchers or AccountingEntityType.PaymentVouchers;

    private bool CanApproveActiveVoucher => IsActiveVoucherStatusActionAvailable(ReceiptVoucherStatus.Draft, PaymentVoucherStatus.Draft);

    private bool CanPostActiveVoucher => IsActiveVoucherStatusActionAvailable(ReceiptVoucherStatus.Approved, PaymentVoucherStatus.Approved);

    private bool CanCancelActiveVoucher =>
        IsActiveVoucherStatusActionAvailable(ReceiptVoucherStatus.Draft, PaymentVoucherStatus.Draft) ||
        IsActiveVoucherStatusActionAvailable(ReceiptVoucherStatus.Approved, PaymentVoucherStatus.Approved);

    private bool CanViewGeneratedJournal =>
        Workspace.ActiveTab is { IsListTab: false, IsNew: false, IsDirty: false, IsSaving: false } tab &&
        tab.Model switch
        {
            ReceiptVoucherEditor.FormModel m => m.Status == ReceiptVoucherStatus.Posted && m.JournalEntryId.HasValue,
            PaymentVoucherEditor.FormModel m => m.Status == PaymentVoucherStatus.Posted && m.JournalEntryId.HasValue,
            _ => false
        };

    private bool IsActiveVoucherStatusActionAvailable(
        ReceiptVoucherStatus receiptStatus,
        PaymentVoucherStatus paymentStatus)
    {
        if (Workspace.ActiveTab is not
            {
                IsListTab: false,
                IsNew: false,
                IsEditMode: false,
                IsDirty: false,
                IsLoading: false,
                IsSaving: false
            } tab)
            return false;

        return tab.Model switch
        {
            ReceiptVoucherEditor.FormModel m => m.Status == receiptStatus && !string.IsNullOrWhiteSpace(m.RowVersion),
            PaymentVoucherEditor.FormModel m => m.Status == paymentStatus && !string.IsNullOrWhiteSpace(m.RowVersion),
            _ => false
        };
    }

    private bool CanCloseActive => Workspace.ActiveTab is { IsListTab: false, CanClose: true, IsSaving: false };

    protected override Task OnInitializedAsync()
    {
        Workspace.OnChange += HandleWorkspaceChanged;
        _initialized = true;
        return Task.CompletedTask;
    }

    protected override async Task OnParametersSetAsync()
    {
        if (!_initialized)
            return;

        if (!Section.HasValue)
        {
            _loadedSection = null;
            return;
        }

        var sectionChanged = _loadedSection != Section.Value;
        if (sectionChanged)
        {
            _loadedSection = Section.Value;
            _loadedInitialRecordId = null;
            _loadedInitialJournalStatus = Section.Value == AccountingEntityType.Journals ? InitialJournalStatus : null;
            if (Section.Value == AccountingEntityType.Journals) _journalStatusFilter = null;
            Workspace.OpenOrActivateListTab(Section.Value);

            if (Section.Value is AccountingEntityType.ReceiptVouchers or AccountingEntityType.PaymentVouchers)
                _pageByEntity[AccountingEntityType.PaymentAllocations] = 1;

            await LoadSectionDataAsync(Section.Value);
        }
        // The query string may change while the same journal page component lives.
        // Requery the server instead of leaving rows from the previous status filter.
        if (!sectionChanged && Section.Value == AccountingEntityType.Journals &&
            !string.Equals(_loadedInitialJournalStatus, InitialJournalStatus, StringComparison.OrdinalIgnoreCase))
        {
            _loadedInitialJournalStatus = InitialJournalStatus;
            _journalStatusFilter = null;
            _pageByEntity[AccountingEntityType.Journals] = 1;
            await LoadSectionDataAsync(AccountingEntityType.Journals);
        }

        if (InitialRecordId.HasValue && _loadedInitialRecordId != InitialRecordId)
        {
            _loadedInitialRecordId = InitialRecordId;
            await OpenRecordInTab(Section.Value, InitialRecordId.Value, GetEntityDisplayName(Section.Value));
        }
        if (Section.Value == AccountingEntityType.PaymentVouchers && InitialPurchaseInvoiceId.HasValue &&
            _openedFromPurchaseInvoiceId != InitialPurchaseInvoiceId)
        {
            _openedFromPurchaseInvoiceId = InitialPurchaseInvoiceId;
            await OpenPaymentVoucherFromInvoiceAsync(InitialPurchaseInvoiceId.Value);
        }
        if (Section.Value == AccountingEntityType.ReceiptVouchers && InitialSalesInvoiceId.HasValue &&
            _openedFromSalesInvoiceId != InitialSalesInvoiceId)
        {
            _openedFromSalesInvoiceId = InitialSalesInvoiceId;
            await OpenReceiptVoucherFromInvoiceAsync(InitialSalesInvoiceId.Value);
        }
    }

    private async Task OpenReceiptVoucherFromInvoiceAsync(Guid invoiceId)
    {
        try
        {
            var invoice = await SalesService.GetSalesInvoiceByIdAsync(invoiceId);
            if (invoice is null || invoice.Status != OAS.Contracts.Sales.Enums.SalesInvoiceStatus.Posted)
            {
                Snackbar.Warning("يجب ترحيل الفاتورة قبل إعداد سند القبض.");
                return;
            }
            var balance = await SalesService.GetSalesInvoicePaymentSummaryAsync(invoiceId);
            if (balance is null || balance.OutstandingAmount <= 0m)
            {
                Snackbar.Info("لا يوجد مبلغ متبقٍ على الفاتورة.");
                return;
            }
            await OpenNewRecord(AccountingEntityType.ReceiptVouchers);
            if (Workspace.ActiveTab?.Model is not ReceiptVoucherEditor.FormModel model) return;
            model.Description = $"سداد فاتورة المبيعات {invoice.InvoiceCode}";
            model.Lines.Clear();
            model.Lines.Add(new UiVoucherSettlementLinesEditor.EditableSettlementLine
            {
                PartyType = UiSettlementPartyKind.Customer,
                CustomerId = invoice.CustomerId,
                PartyName = invoice.CustomerName,
                PartyLookupItem = new UiLookupItem(invoice.CustomerId.ToString("D"), invoice.CustomerName ?? "العميل", invoice.CustomerCode),
                CurrencyId = invoice.CurrencyId,
                CurrencyCodeSnapshot = invoice.CurrencyCodeSnapshot,
                CurrencyLookupItem = new UiLookupItem(invoice.CurrencyId.ToString("D"), invoice.CurrencyCodeSnapshot),
                ResolvedExchangeRate = await ResolveEffectiveRatePreviewAsync(invoice.CurrencyId, model.VoucherDate, CancellationToken.None),
                Amount = balance.OutstandingAmount,
                ReferenceType = "SalesInvoice",
                ReferenceId = invoice.Id,
                ReferenceNumber = invoice.InvoiceCode,
                Description = $"سداد فاتورة {invoice.InvoiceCode}"
            });
            Workspace.NotifyStateChanged();
            Snackbar.Info("احفظ ورحّل سند القبض ثم خصصه للفاتورة من تخصيص الدفعات.");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
    }

    private async Task OpenPaymentVoucherFromInvoiceAsync(Guid invoiceId)
    {
        try
        {
            var invoice = await PurchasingService.GetPurchaseInvoiceAsync(invoiceId);
            if (invoice is null || invoice.Status != PurchaseInvoiceStatus.Posted)
            {
                Snackbar.Warning("يجب أن تكون فاتورة المورد مرحلة قبل إعداد سند الصرف.");
                return;
            }
            var payment = await PurchasingService.GetPurchaseInvoicePaymentSummaryAsync(invoiceId);
            if (payment is null || payment.OutstandingAmount <= 0m)
            {
                Snackbar.Info("الفاتورة مسددة بالكامل؛ لا حاجة إلى سند صرف جديد.");
                return;
            }
            await OpenNewRecord(AccountingEntityType.PaymentVouchers);
            if (Workspace.ActiveTab?.Model is not PaymentVoucherEditor.FormModel model) return;

            model.Description = $"سداد فاتورة المورد {invoice.PurchaseInvoiceCode} — يتم التخصيص بعد ترحيل السند";
            model.Lines.Clear();
            model.Lines.Add(new UiVoucherSettlementLinesEditor.EditableSettlementLine
            {
                PartyType = UiSettlementPartyKind.Supplier,
                SupplierId = invoice.SupplierId,
                PartyName = invoice.SupplierName,
                PartyLookupItem = new UiLookupItem(invoice.SupplierId.ToString("D"),
                    invoice.SupplierName ?? invoice.SupplierCode ?? "المورد", invoice.SupplierCode),
                CurrencyId = invoice.CurrencyId,
                CurrencyCodeSnapshot = invoice.CurrencyCode,
                CurrencyLookupItem = new UiLookupItem(invoice.CurrencyId.ToString("D"),
                    invoice.CurrencyCode ?? "العملة"),
                ResolvedExchangeRate = await ResolveEffectiveRatePreviewAsync(invoice.CurrencyId, model.VoucherDate, CancellationToken.None),
                Amount = payment.OutstandingAmount,
                ReferenceType = "PurchaseInvoice",
                ReferenceId = invoice.Id,
                ReferenceNumber = invoice.PurchaseInvoiceCode,
                Description = $"سداد فاتورة المورد {invoice.PurchaseInvoiceCode}"
            });
            // The user must choose valid settlement account, method and confirm saving/posting.
            // A voucher reference is NOT a PaymentAllocation. No cross-currency allocation here.
            Workspace.NotifyStateChanged();
            Snackbar.Info("تم تجهيز سند الصرف من الفاتورة. اختر طريقة السداد والحساب ثم احفظ ورحّل السند، وبعد ذلك خصص الدفعة في مركز تخصيص المورد.");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
    }

    public void Dispose()
    {
        Workspace.OnChange -= HandleWorkspaceChanged;
        GC.SuppressFinalize(this);
    }

    private void HandleWorkspaceChanged() => _ = InvokeAsync(StateHasChanged);

    private bool IsRecordEditable(AccountingTabState tab) => tab.Model switch
    {
        JournalEntryEditor.FormModel m => m.Status == JournalEntryStatus.Draft && m.IsManualStandalone,
        ReceiptVoucherEditor.FormModel m => m.Status == ReceiptVoucherStatus.Draft,
        PaymentVoucherEditor.FormModel m => m.Status == PaymentVoucherStatus.Draft,
        ExpenseEditor.FormModel m => m.Status == ExpenseStatus.Draft,
        FiscalYearEditor.FormModel m => m.OriginalStatus == FiscalYearStatus.Future,
        FiscalPeriodEditor.FormModel m => m.OriginalStatus != FiscalPeriodStatus.Closed,
        _ => true
    };

    private async Task SelectTabAsync(Guid tabId)
    {
        var tab = Workspace.FindTab(tabId);
        if (tab is null) return;

        Workspace.ActiveTabId = tabId;
        Workspace.NotifyStateChanged();

        if (!tab.IsInitialized && tab.EntityId is Guid id)
        {
            await LoadExistingRecordAsync(tab, id);
        }
        else if (Section == AccountingEntityType.Accounts &&
                 tab.EntityType == AccountingEntityType.Accounts && !tab.IsListTab)
        {
            if (tab.EntityId is Guid accountId && _accountOverviewAccountId != accountId)
            {
                await LoadAccountOverviewAsync(accountId);
            }
            else if (tab.IsNew)
            {
                _accountOverviewAccountId = null;
                _accountOverviewLoading = false;
                _accountOverview = AccountOverviewMetrics.Empty with
                {
                    CurrencyText = _baseCurrencyText ?? string.Empty,
                    PeriodCaption = "لا توجد حركة بعد"
                };
            }
        }
    }

    private async Task CloseActiveTabAsync()
    {
        if (Workspace.ActiveTab is { IsListTab: false } tab)
            await CloseTabByIdAsync(tab.TabId);
    }

    private async Task CloseTabByIdAsync(Guid tabId)
    {
        var tab = Workspace.FindTab(tabId);
        if (tab is null || tab.IsListTab || !tab.CanClose) return;

        if (tab.IsDirty)
        {
            var confirmed = await Dialog.ConfirmAsync(
                "تغييرات غير محفوظة",
                $"توجد تغييرات لم يتم حفظها في «{tab.Title}». هل تريد تجاهلها؟",
                AlertTone.Warning,
                "تجاهل وإغلاق",
                "إلغاء");
            if (!confirmed) return;
        }

        var wasActive = Workspace.ActiveTabId == tabId;
        var pageTabsBeforeClose = Workspace.Tabs.Where(IsTabForCurrentSection).ToArray();
        var closedIndex = Array.FindIndex(pageTabsBeforeClose, x => x.TabId == tabId);

        Workspace.RemoveTab(tabId);

        if (wasActive)
            ActivateNearestCurrentPageTab(closedIndex);
    }

    private async Task CloseOtherTabsAsync(Guid tabId)
    {
        var others = Workspace.Tabs.Where(x => IsTabForCurrentSection(x) && !x.IsListTab && x.TabId != tabId && x.CanClose).ToArray();
        foreach (var tab in others)
        {
            if (tab.IsDirty)
            {
                var confirmed = await Dialog.ConfirmAsync(
                    "تغييرات غير محفوظة",
                    $"توجد تغييرات غير محفوظة في «{tab.Title}». هل تريد إغلاقها؟",
                    AlertTone.Warning,
                    "إغلاق",
                    "إلغاء");
                if (!confirmed) continue;
            }
            Workspace.RemoveTab(tab.TabId);
        }

        if (Workspace.FindTab(tabId) is { } keptTab && IsTabForCurrentSection(keptTab))
        {
            Workspace.ActiveTabId = keptTab.TabId;
            Workspace.NotifyStateChanged();
        }
        else
        {
            ReturnToSectionListIfNeeded();
        }
    }

    private async Task CloseAllTabsAsync()
    {
        var tabs = Workspace.Tabs.Where(x => IsTabForCurrentSection(x) && !x.IsListTab && x.CanClose).ToArray();
        foreach (var tab in tabs)
        {
            if (tab.IsDirty)
            {
                var confirmed = await Dialog.ConfirmAsync(
                    "تغييرات غير محفوظة",
                    $"توجد تغييرات غير محفوظة في «{tab.Title}». هل تريد إغلاقها؟",
                    AlertTone.Warning,
                    "إغلاق",
                    "إلغاء");
                if (!confirmed) continue;
            }
            Workspace.RemoveTab(tab.TabId);
        }
        ReturnToSectionListIfNeeded();
    }

    private void ActivateNearestCurrentPageTab(int previousIndex)
    {
        if (!Section.HasValue) return;

        var remaining = Workspace.Tabs.Where(IsTabForCurrentSection).ToArray();
        if (remaining.Length == 0)
        {
            Workspace.OpenOrActivateListTab(Section.Value);
            return;
        }

        var index = Math.Clamp(previousIndex < 0 ? 0 : previousIndex, 0, remaining.Length - 1);
        Workspace.ActiveTabId = remaining[index].TabId;
        Workspace.NotifyStateChanged();
    }

    private void ReturnToSectionListIfNeeded()
    {
        if (Section.HasValue &&
            (Workspace.ActiveTab is null || !IsTabForCurrentSection(Workspace.ActiveTab) || !Workspace.ActiveTab.IsListTab))
        {
            Workspace.OpenOrActivateListTab(Section.Value);
        }
    }

    private void BeginEditActive()
    {
        if (Workspace.ActiveTab is { IsListTab: false } tab && IsRecordEditable(tab))
        {
            tab.BeginEdit();
            Workspace.NotifyStateChanged();
        }
    }

    private void CancelActiveEdit()
    {
        if (Workspace.ActiveTab is not { IsListTab: false } tab) return;

        if (tab.IsNew)
        {
            var pageTabs = Workspace.Tabs.Where(IsTabForCurrentSection).ToArray();
            var index = Array.FindIndex(pageTabs, x => x.TabId == tab.TabId);
            Workspace.RemoveTab(tab.TabId);
            ActivateNearestCurrentPageTab(index);
            return;
        }

        if (tab.EntityId is Guid id)
            _ = ReloadAfterCancelAsync(tab, id);
    }

    private async Task ReloadAfterCancelAsync(AccountingTabState tab, Guid id)
    {
        await LoadExistingRecordAsync(tab, id);
        tab.CancelEdit();
        Workspace.NotifyStateChanged();
    }

    private PaymentAllocationEditor.FormModel? _voucherAllocationModel;
    private PaymentAllocationEditor? _voucherAllocationEditor;
    private PaymentVoucherEditor? _paymentVoucherEditor;

    private Task OpenPaymentFinancialReviewAsync(PaymentVoucherEditor.FormModel model) =>
        _paymentVoucherEditor?.OpenFinancialReviewAsync(model) ?? Task.CompletedTask;
    private bool _voucherAllocationChanged;

    private Task OpenAllocationForActiveVoucherAsync()
    {
        var current = Workspace.ActiveTab;
        return current?.EntityId is Guid id && CanAllocateActiveVoucher
            ? OpenVoucherAllocationAsync(id) : Task.CompletedTask;
    }

    private Task OpenVoucherAllocationAsync(Guid id)
    {
        if (Section is not (AccountingEntityType.ReceiptVouchers or AccountingEntityType.PaymentVouchers)) return Task.CompletedTask;
        var source = Section == AccountingEntityType.ReceiptVouchers ? PaymentSourceType.ReceiptVoucher : PaymentSourceType.PaymentVoucher;
        _voucherAllocationChanged = false;
        _voucherAllocationModel = new PaymentAllocationEditor.FormModel
        {
            InitialVoucherId = id,
            PaymentSourceType = source,
            TargetDocumentType = source == PaymentSourceType.ReceiptVoucher ? AllocationTargetDocumentType.SalesInvoice : AllocationTargetDocumentType.PurchaseInvoice
        };
        return Task.CompletedTask;
    }

    private Task VoucherModalAllocationsChangedAsync()
    {
        _voucherAllocationChanged = true;
        return Task.CompletedTask;
    }

    private async Task CloseVoucherAllocationAsync()
    {
        if (_voucherAllocationModel is null) return;
        if (_voucherAllocationEditor is not null && !await _voucherAllocationEditor.CanCloseAsync()) return;
        var refresh = _voucherAllocationChanged;
        _voucherAllocationChanged = false;
        _voucherAllocationModel = null;
        _voucherAllocationEditor = null;
        if (refresh) await RefreshAllocationListAfterChangeAsync();
    }

    private async Task OpenVoucherAllocationHistoryAsync(Guid id)
    {
        await CloseVoucherAllocationAsync();
        if (_voucherAllocationModel is null) await OpenExistingAllocationAsync(id);
    }

    private Task OpenExistingAllocationAsync(Guid id) =>
        OpenRecordInTab(AccountingEntityType.PaymentAllocations, id, "تخصيص دفعة");

    private async Task RefreshAllocationListAfterChangeAsync()
    {
        if (Section is AccountingEntityType.ReceiptVouchers or AccountingEntityType.PaymentVouchers)
        {
            try { await LoadEntityListAsync(Section.Value); }
            catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
            catch (Exception) { ApiFeedback.ShowUnexpected(); }
        }
        if (Workspace.ActiveTab is { Model: PaymentAllocationEditor.FormModel model } tab &&
            model.DraftAllocatedAmount == 0m)
            tab.CaptureBaseline(SerializeModel(tab.Model));
        Workspace.NotifyStateChanged();
    }

    private Task OpenNewRecord() => OpenNewRecord(CurrentListEntity);

    private async Task OpenNewRecord(AccountingEntityType entityType)
    {
        try
        {
            var tab = Workspace.OpenNewEntityTab(entityType);
            InitializeNewModel(tab);
            if (entityType == AccountingEntityType.Accounts)
            {
                _accountOverviewAccountId = null;
                _accountOverviewLoading = false;
                _accountOverview = AccountOverviewMetrics.Empty with
                {
                    CurrencyText = _baseCurrencyText ?? string.Empty,
                    PeriodCaption = "لا توجد حركة بعد"
                };
            }
            await ReserveAutomaticNumberAsync(tab);
            tab.CaptureBaseline(SerializeModel(tab.Model));
            Workspace.NotifyStateChanged();
        }
        catch (ApiClientException ex)
        {
            ShowAccountingError(ex.Error);
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
        }
    }

    private async Task<string?> ReserveJournalNumberForDateAsync(DateOnly postingDate)
    {
        try
        {
            return (await AccountingService.ReserveJournalNumberAsync(postingDate))?.Number;
        }
        catch (ApiClientException ex)
        {
            ShowAccountingError(ex.Error);
            return null;
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
            return null;
        }
    }

    private async Task ReserveAutomaticNumberAsync(AccountingTabState tab)
    {
        switch (tab.Model)
        {
            case JournalEntryEditor.FormModel model:
                model.JournalNumber = (await AccountingService.ReserveJournalNumberAsync(model.PostingDate))?.Number ?? string.Empty;
                break;
            case ReceiptVoucherEditor.FormModel model:
                model.VoucherNumber = (await AccountingService.ReserveReceiptVoucherNumberAsync(model.VoucherDate))?.Number ?? string.Empty;
                try
                {
                    var settings = await AccountingService.GetAccountingSettingsAsync();
                    if (settings is not null)
                    {
                        model.BaseCurrencyId = settings.BaseCurrencyId;
                        model.BaseCurrencyCode = settings.BaseCurrencyCode;
                        model.BaseCurrencyDecimalPlaces = (await AccountingService.GetCurrencyByIdAsync(settings.BaseCurrencyId))?.DecimalPlaces;
                    }
                }
                catch (Exception) { /* Save still resolves authoritative base currency on the server. */ }
                break;
            case PaymentVoucherEditor.FormModel model:
                model.VoucherNumber = (await AccountingService.ReservePaymentVoucherNumberAsync(model.VoucherDate))?.Number ?? string.Empty;
                try
                {
                    var settings = await AccountingService.GetAccountingSettingsAsync();
                    if (settings is not null)
                    {
                        model.BaseCurrencyId = settings.BaseCurrencyId;
                        model.BaseCurrencyCode = settings.BaseCurrencyCode;
                        model.BaseCurrencyDecimalPlaces = (await AccountingService.GetCurrencyByIdAsync(settings.BaseCurrencyId))?.DecimalPlaces;
                    }
                }
                catch (Exception) { /* Save still resolves authoritative base currency on the server. */ }
                break;
            case ExpenseEditor.FormModel model:
                model.ExpenseNumber = (await AccountingService.ReserveExpenseNumberAsync(model.ExpenseDate))?.Number ?? string.Empty;
                break;
            case CashShiftEditor.FormModel model:
                model.ShiftNumber = string.Empty; // Group member numbers are allocated atomically by the server.
                break;
            case CashAccountEditor.FormModel model:
                model.Code = (await AccountingService.ReserveCashAccountCodeAsync())?.CashAccountCode ?? string.Empty;
                break;
            case BankAccountEditor.FormModel model:
                model.Code = (await AccountingService.ReserveBankAccountCodeAsync())?.BankAccountCode ?? string.Empty;
                break;
        }
    }

    // New vouchers reserve a code based on their document year. Re-reserve whenever
    // the user changes to a different year, rather than submitting an old-year code.
    private async Task RefreshVoucherNumberAfterYearChangeAsync(DateOnly date)
    {
        var tab = Workspace.ActiveTab;
        if (tab is not { IsNew: true }) return;
        try
        {
            switch (tab.Model)
            {
                case ReceiptVoucherEditor.FormModel receipt:
                    receipt.VoucherNumber = (await AccountingService.ReserveReceiptVoucherNumberAsync(date))?.Number ?? string.Empty;
                    break;
                case PaymentVoucherEditor.FormModel payment:
                    payment.VoucherNumber = (await AccountingService.ReservePaymentVoucherNumberAsync(date))?.Number ?? string.Empty;
                    break;
            }
        }
        catch (ApiClientException ex)
        {
            // Never leave a number belonging to a previous financial year.
            if (tab.Model is ReceiptVoucherEditor.FormModel r) r.VoucherNumber = string.Empty;
            if (tab.Model is PaymentVoucherEditor.FormModel p) p.VoucherNumber = string.Empty;
            ShowAccountingError(ex.Error);
        }
        catch (Exception)
        {
            if (tab.Model is ReceiptVoucherEditor.FormModel r) r.VoucherNumber = string.Empty;
            if (tab.Model is PaymentVoucherEditor.FormModel p) p.VoucherNumber = string.Empty;
            ApiFeedback.ShowUnexpected();
        }
        Workspace.NotifyStateChanged();
    }

    private void InitializeNewModel(AccountingTabState tab)
    {
        tab.Model = tab.EntityType switch
        {
            AccountingEntityType.Accounts => new AccountEditor.FormModel(),
            AccountingEntityType.FiscalYears => new FiscalYearEditor.FormModel
            {
                StartDate = new DateOnly(DateTime.Today.Year, 1, 1),
                EndDate = new DateOnly(DateTime.Today.Year, 12, 31),
                Status = FiscalYearStatus.Future
            },
            AccountingEntityType.FiscalPeriods => new FiscalPeriodEditor.FormModel
            {
                FiscalYearId = Section == AccountingEntityType.FiscalYears ? _selectedFiscalYearId ?? Guid.Empty : Guid.Empty,
                StartDate = _selectedFiscalYearId.HasValue && _fiscalYearDtos.TryGetValue(_selectedFiscalYearId.Value, out var yearForStart)
                    ? yearForStart.StartDate : DateOnly.FromDateTime(DateTime.Today),
                EndDate = _selectedFiscalYearId.HasValue && _fiscalYearDtos.TryGetValue(_selectedFiscalYearId.Value, out var yearForEnd)
                    ? yearForEnd.StartDate : DateOnly.FromDateTime(DateTime.Today),
                PeriodNumber = 1,
                Status = FiscalPeriodStatus.Open
            },
            AccountingEntityType.Journals => new JournalEntryEditor.FormModel(),
            AccountingEntityType.PostingProfiles => new PostingProfileEditor.FormModel(),
            AccountingEntityType.CostCenters => new CostCenterEditor.FormModel(),
            AccountingEntityType.ReceiptVouchers => new ReceiptVoucherEditor.FormModel(),
            AccountingEntityType.PaymentVouchers => new PaymentVoucherEditor.FormModel(),
            AccountingEntityType.PaymentAllocations => new PaymentAllocationEditor.FormModel
            {
                PaymentSourceType = Section == AccountingEntityType.PaymentVouchers
                    ? PaymentSourceType.PaymentVoucher : PaymentSourceType.ReceiptVoucher
            },
            AccountingEntityType.CashAccounts => new CashAccountEditor.FormModel(),
            AccountingEntityType.BankAccounts => new BankAccountEditor.FormModel(),
            AccountingEntityType.CashShifts => new CashShiftEditor.FormModel(),
            AccountingEntityType.Expenses => new ExpenseEditor.FormModel(),
            AccountingEntityType.ExpenseTypes => new ExpenseTypeEditor.FormModel(),
            _ => throw new InvalidOperationException($"لا يوجد نموذج تحرير للنوع {tab.EntityType}.")
        };
        tab.IsInitialized = true;
    }

    private async Task RefreshActiveAsync()
    {
        if (Section == AccountingEntityType.Accounts)
            _currentAccountingPeriod = null;

        if (Workspace.ActiveTab is { IsListTab: false, EntityId: Guid id } tab)
            await LoadExistingRecordAsync(tab, id);
        else if (Section.HasValue)
        {
            if (Section == AccountingEntityType.CostCenters)
                _allCostCenters = [];
            await LoadSectionDataAsync(Section.Value);
        }
    }

    private string GetSearch(AccountingEntityType type) =>
        _searchByEntity.TryGetValue(type, out var value) ? value : string.Empty;

    private int GetPage(AccountingEntityType type) =>
        _pageByEntity.TryGetValue(type, out var value) ? Math.Max(1, value) : 1;

    private Task SetCurrentSearch(string? value)
    {
        _searchByEntity[CurrentSearchEntity] = value?.Trim() ?? string.Empty;
        return Task.CompletedTask;
    }

    private async Task OnSearchAsync(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        var section = CurrentListEntity;

        if (section == AccountingEntityType.CostCenters)
        {
            // The complete hierarchy is already loaded. Do not make a paged search
            // hide the ancestors of matching child centers.
            _searchByEntity[AccountingEntityType.CostCenters] = value;
            return;
        }
        if (section == AccountingEntityType.FiscalYears)
        {
            _searchByEntity[AccountingEntityType.FiscalYears] = value;
            _pageByEntity[AccountingEntityType.FiscalYears] = 1;
            await LoadEntityListAsync(AccountingEntityType.FiscalYears);
            return;
        }

        // The expense and expense-type views keep independent searches and paging.
        if (section == AccountingEntityType.Expenses)
        {
            var target = CurrentSearchEntity;
            _searchByEntity[target] = value;
            _pageByEntity[target] = 1;
            await LoadEntityListAsync(target);
            return;
        }

        foreach (var type in GetSectionEntityTypes(section))
        {
            _searchByEntity[type] = value;
            _pageByEntity[type] = 1;
        }

        await LoadSectionDataAsync(section);
    }

    private static string JournalFilterText(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "pending" => "بانتظار الاعتماد",
        "approved" => "معتمدة وجاهزة للترحيل",
        "draft" => "مسودات",
        "posted" => "مرحلة",
        "reversed" => "معكوسة",
        "unposted" => "غير مرحلة",
        _ => "جميع الحالات"
    };

    private PageRequest BuildPageRequest(AccountingEntityType type) => new()
    {
        PageNumber = type == AccountingEntityType.Accounts ? 1 : GetPage(type),
        PageSize = type == AccountingEntityType.Accounts ? PageRequest.MaximumPageSize : PageSize,
        Search = string.IsNullOrWhiteSpace(GetSearch(type)) ? null : GetSearch(type),
        Status = type switch
        {
            AccountingEntityType.Journals => CurrentJournalStatusFilter,
            AccountingEntityType.ReceiptVouchers or AccountingEntityType.PaymentVouchers => _voucherStatusFilters.GetValueOrDefault(type),
            AccountingEntityType.CashAccounts or AccountingEntityType.BankAccounts or AccountingEntityType.CashShifts => _cashBankStatusFilters.GetValueOrDefault(type),
            AccountingEntityType.Expenses => _expenseStatusFilter,
            AccountingEntityType.ExpenseTypes => _expenseTypeStatusFilter,
            AccountingEntityType.PostingProfiles => _postingProfileStatusFilter,
            _ => null
        },
        AllocationStatus = type is AccountingEntityType.ReceiptVouchers or AccountingEntityType.PaymentVouchers ? _voucherAllocationFilters.GetValueOrDefault(type) : null,
        DateFrom = type == AccountingEntityType.Expenses ? _expenseDateFrom : null,
        DateTo = type == AccountingEntityType.Expenses ? _expenseDateTo : null,
        ExpenseTypeId = type == AccountingEntityType.Expenses ? _expenseTypeFilter : null,
        FiscalYearId = type == AccountingEntityType.FiscalPeriods && Section == AccountingEntityType.FiscalYears
            ? _selectedFiscalYearId : null,
        PostingModule = type == AccountingEntityType.PostingProfiles ? _postingProfileModuleFilter : null,
        PostingDocumentType = type == AccountingEntityType.PostingProfiles ? _postingProfileDocumentFilter : null,
        PaymentMethod = type == AccountingEntityType.Expenses && int.TryParse(_expensePaymentFilter, out var method) ? method : null,
        SortBy = type switch
        {
            AccountingEntityType.FiscalYears => "StartDate",
            AccountingEntityType.Journals => "PostingDate",
            AccountingEntityType.ReceiptVouchers or AccountingEntityType.PaymentVouchers => "VoucherDate",
            AccountingEntityType.Expenses => "ExpenseDate",
            AccountingEntityType.CashShifts => "OpenedAtUtc",
            _ => null
        },
        SortDirection = type is AccountingEntityType.FiscalYears or AccountingEntityType.Journals or AccountingEntityType.ReceiptVouchers
            or AccountingEntityType.PaymentVouchers or AccountingEntityType.Expenses or AccountingEntityType.CashShifts
            ? SortDirection.Descending : SortDirection.Ascending
    };

    private static IReadOnlyList<AccountingEntityType> GetSectionEntityTypes(AccountingEntityType section) => section switch
    {
        AccountingEntityType.FiscalYears => [AccountingEntityType.FiscalYears, AccountingEntityType.FiscalPeriods],
        AccountingEntityType.Expenses => [AccountingEntityType.Expenses, AccountingEntityType.ExpenseTypes],
        _ => [section]
    };

    private static IReadOnlySet<AccountingEntityType> GetEditorEntityTypesForSection(AccountingEntityType section) => section switch
    {
        AccountingEntityType.FiscalYears => new HashSet<AccountingEntityType> { AccountingEntityType.FiscalYears, AccountingEntityType.FiscalPeriods },
        AccountingEntityType.Expenses => new HashSet<AccountingEntityType> { AccountingEntityType.Expenses, AccountingEntityType.ExpenseTypes },
        AccountingEntityType.ReceiptVouchers => new HashSet<AccountingEntityType> { AccountingEntityType.ReceiptVouchers, AccountingEntityType.PaymentAllocations, AccountingEntityType.Journals },
        AccountingEntityType.PaymentVouchers => new HashSet<AccountingEntityType> { AccountingEntityType.PaymentVouchers, AccountingEntityType.PaymentAllocations, AccountingEntityType.Journals },
        _ => new HashSet<AccountingEntityType> { section }
    };

    private static string GetSectionRoute(AccountingEntityType section) => section switch
    {
        AccountingEntityType.Accounts => "/accounting/accounts",
        AccountingEntityType.FiscalYears => "/accounting/fiscal-years",
        AccountingEntityType.Journals => "/accounting/journals",
        AccountingEntityType.PostingProfiles => "/accounting/posting-profiles",
        AccountingEntityType.ReceiptVouchers => "/accounting/receipt-vouchers",
        AccountingEntityType.PaymentVouchers => "/accounting/payment-vouchers",
        AccountingEntityType.CashAccounts => "/accounting/cash-accounts",
        AccountingEntityType.BankAccounts => "/accounting/bank-accounts",
        AccountingEntityType.CashShifts => "/accounting/cash-shifts",
        AccountingEntityType.Expenses => "/accounting/expenses",
        AccountingEntityType.CostCenters => "/accounting/cost-centers",
        _ => "/accounting"
    };

    private bool IsTabForCurrentSection(AccountingTabState tab)
    {
        if (!Section.HasValue) return false;
        if (tab.IsListTab) return tab.EntityType == Section.Value;
        return GetEditorEntityTypesForSection(Section.Value).Contains(tab.EntityType);
    }

    private async Task ChangePageAsync(AccountingEntityType type, int delta)
    {
        _pageByEntity[type] = Math.Max(1, GetPage(type) + delta);
        await LoadEntityListAsync(type);
    }

    private async Task LoadSectionDataAsync(AccountingEntityType section)
    {
        _isLoading = true;
        try
        {
            foreach (var type in GetSectionEntityTypes(section))
                await LoadEntityListAsync(type);


        }
        catch (ApiClientException ex)
        {
            ShowAccountingError(ex.Error);
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task LoadEntityListAsync(AccountingEntityType type)
    {
        var request = BuildPageRequest(type);
        switch (type)
        {
            case AccountingEntityType.Accounts:
                var accountRows = new List<AccountDto>();
                for (var pageNumber = 1; ; pageNumber++)
                {
                    var page = await AccountingService.GetAccountsPageAsync(request with { PageNumber = pageNumber, PageSize = PageRequest.MaximumPageSize });
                    accountRows.AddRange(page.Items);
                    if (page.Items.Count == 0 || accountRows.Count >= page.TotalCount) break;
                }
                _accountsPage = new PagedResult<AccountDto> { Items = accountRows, PageNumber = 1, PageSize = Math.Max(1, accountRows.Count), TotalCount = accountRows.Count };
                RememberAccountLookups(_accountsPage.Items);
                break;
            case AccountingEntityType.FiscalYears:
                _fiscalYearsPage = await AccountingService.GetFiscalYearsPageAsync(request);
                RememberFiscalYearLookups(_fiscalYearsPage.Items);
                foreach (var fiscalYear in _fiscalYearsPage.Items)
                    _fiscalYearDtos[fiscalYear.Id] = fiscalYear;
                if (!_selectedFiscalYearId.HasValue && _fiscalYearsPage.Items.Count > 0)
                    _selectedFiscalYearId = _fiscalYearsPage.Items[0].Id;
                break;
            case AccountingEntityType.FiscalPeriods:
                if (Section == AccountingEntityType.FiscalYears && !_selectedFiscalYearId.HasValue)
                    _fiscalPeriodsPage = new PagedResult<FiscalPeriodDto>();
                else
                    _fiscalPeriodsPage = await AccountingService.GetFiscalPeriodsPageAsync(request);
                RememberFiscalPeriodLookups(_fiscalPeriodsPage.Items);
                break;
            case AccountingEntityType.Journals:
                _journalsPage = await AccountingService.GetJournalsPageAsync(request);
                break;
            case AccountingEntityType.PostingProfiles:
                _postingProfilesPage = await AccountingService.GetPostingProfilesPageAsync(request);
                await RefreshPostingProfileCountsAsync();
                break;
            case AccountingEntityType.CostCenters:
                // Load a complete hierarchy rather than an arbitrary 25-record page.
                if (_allCostCenters.Count == 0)
                    await LoadCostCenterTreeAsync();
                break;
            case AccountingEntityType.ReceiptVouchers:
                await LoadReceiptDirectoryAsync();
                break;
            case AccountingEntityType.PaymentVouchers:
                await LoadPaymentDirectoryAsync();
                break;
            case AccountingEntityType.PaymentAllocations:
                _allocationsPage = await AccountingService.GetPaymentAllocationsPageAsync(request);
                break;
            case AccountingEntityType.CashAccounts:
                await LoadCashBoxDirectoryAsync(request);
                break;
            case AccountingEntityType.BankAccounts:
                _bankAccountsPage = await AccountingService.GetBankAccountsPageAsync(request);
                await RememberBankAccountLookupsAsync(_bankAccountsPage.Items);
                break;
            case AccountingEntityType.CashShifts:
                await LoadGroupedShiftDirectoryAsync(request);
                break;
            case AccountingEntityType.Expenses:
                _expensesPage = await AccountingService.GetExpensesPageAsync(request);
                break;
            case AccountingEntityType.ExpenseTypes:
                _expenseTypesPage = await AccountingService.GetExpenseTypesPageAsync(request);
                RememberExpenseTypeLookups(_expenseTypesPage.Items);
                break;
        }

        await HydrateListLookupsAsync(type);
    }

    private async Task LoadCostCenterTreeAsync()
    {
        var rows = new List<CostCenterDto>();
        for (var pageNumber = 1; ; pageNumber++)
        {
            var page = await AccountingService.GetCostCentersPageAsync(new PageRequest
            {
                PageNumber = pageNumber,
                PageSize = PageRequest.MaximumPageSize,
                SortBy = "Code"
            });
            rows.AddRange(page.Items);
            if (!page.HasNextPage)
                break;
        }
        _allCostCenters = rows;
        RememberCostCenterLookups(rows);
        _costCentersPage = new PagedResult<CostCenterDto>
        {
            Items = rows, PageNumber = 1,
            PageSize = Math.Max(1, rows.Count), TotalCount = rows.Count
        };
    }

    private async Task SelectFiscalYearAsync(Guid yearId)
    {
        _selectedFiscalYearId = yearId;
        _pageByEntity[AccountingEntityType.FiscalPeriods] = 1;
        await LoadEntityListAsync(AccountingEntityType.FiscalPeriods);
    }

    private Task OpenSelectedFiscalPeriodAsync(Guid id) =>
        OpenRecordInTab(AccountingEntityType.FiscalPeriods, id, "فترة مالية");

    private Task OpenFiscalYearDetailsAsync(Guid id) =>
        OpenRecordInTab(AccountingEntityType.FiscalYears, id, "سنة مالية");

    private static string CostCenterIndentStyle(int depth) =>
        $"padding-inline-start: {(0.55 + depth * 1.1).ToString(System.Globalization.CultureInfo.InvariantCulture)}rem;";

    private Task ToggleCostCenterTreeAsync(Guid id)
    {
        if (!_expandedCostCenterIds.Add(id))
            _expandedCostCenterIds.Remove(id);
        return Task.CompletedTask;
    }

    private bool AllCostCentersExpanded =>
        _allCostCenters.Where(x => x.ParentCostCenterId.HasValue)
            .Select(x => x.ParentCostCenterId!.Value).Distinct()
            .All(_expandedCostCenterIds.Contains);

    private Task ToggleAllCostCentersAsync()
    {
        var parents = _allCostCenters.Where(x => x.ParentCostCenterId.HasValue)
            .Select(x => x.ParentCostCenterId!.Value).ToHashSet();
        if (parents.All(_expandedCostCenterIds.Contains))
            _expandedCostCenterIds.Clear();
        else
            foreach (var id in parents) _expandedCostCenterIds.Add(id);
        return Task.CompletedTask;
    }

    private string GetCostCenterParentPath(Guid? id)
    {
        if (!id.HasValue) return "مركز رئيسي";
        var byId = _allCostCenters.ToDictionary(x => x.Id);
        var labels = new List<string>();
        var visited = new HashSet<Guid>();
        var parentId = id;
        while (parentId.HasValue && visited.Add(parentId.Value) && byId.TryGetValue(parentId.Value, out var parent))
        {
            labels.Add($"{parent.Code} - {parent.NameAr}");
            parentId = parent.ParentCostCenterId;
        }
        if (labels.Count == 0)
            return GetCostCenterLookup(id)?.PrimaryText ?? "المركز الأب غير متاح";
        labels.Reverse();
        return string.Join(" / ", labels);
    }

    private IReadOnlyList<CostCenterTreeRow> BuildCostCenterTreeRows()
    {
        var all = _allCostCenters;
        var byId = all.ToDictionary(x => x.Id);
        var children = all.Where(x => x.ParentCostCenterId.HasValue)
            .GroupBy(x => x.ParentCostCenterId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToArray());
        var search = GetSearch(AccountingEntityType.CostCenters).Trim();
        var searching = search.Length > 0;
        var candidates = all.Where(x =>
                (_costCenterStatusFilter != "active" || x.IsActive) &&
                (_costCenterStatusFilter != "inactive" || !x.IsActive) &&
                (!searching || x.Code.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                 x.NameAr.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                 (x.NameEn?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)))
            .Select(x => x.Id).ToHashSet();
        // Retain all ancestors of matched descendants so the result keeps its context.
        var visible = new HashSet<Guid>(candidates);
        foreach (var id in candidates)
        {
            var visitedParents = new HashSet<Guid> { id };
            var parent = byId[id].ParentCostCenterId;
            while (parent is Guid parentId && byId.TryGetValue(parentId, out var ancestor) && visitedParents.Add(parentId))
            {
                visible.Add(parentId);
                parent = ancestor.ParentCostCenterId;
            }
        }
        var result = new List<CostCenterTreeRow>();
        var visited = new HashSet<Guid>();
        void Visit(CostCenterDto center, int depth)
        {
            if (!visible.Contains(center.Id) || !visited.Add(center.Id)) return;
            var descendants = children.GetValueOrDefault(center.Id) ?? [];
            var hasChildren = descendants.Any(x => visible.Contains(x.Id));
            var expanded = searching || _expandedCostCenterIds.Contains(center.Id);
            result.Add(new CostCenterTreeRow(center, Math.Min(depth, 12), hasChildren, expanded));
            if (expanded)
                foreach (var child in descendants) Visit(child, depth + 1);
        }
        var roots = all.Where(x => !x.ParentCostCenterId.HasValue || !byId.ContainsKey(x.ParentCostCenterId.Value))
            .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots) Visit(root, 0);
        // A fully orphaned legacy cycle has no root. Show those records rather
        // than hiding the entire directory; do not unhide collapsed children.
        if (result.Count == 0)
            foreach (var orphan in all.Where(x => visible.Contains(x.Id) && !visited.Contains(x.Id)))
                Visit(orphan, 0);
        return result;
    }

    private Task OnCostCenterStatusChanged(ChangeEventArgs change)
    {
        _costCenterStatusFilter = change.Value?.ToString() ?? string.Empty;
        return Task.CompletedTask;
    }

    private async Task LoadPaymentAllocationsForVoucherSectionAsync(AccountingEntityType section)
    {
        var sourceFilter = section == AccountingEntityType.ReceiptVouchers
            ? nameof(PaymentSourceType.ReceiptVoucher)
            : nameof(PaymentSourceType.PaymentVoucher);

        _allocationsPage = await AccountingService.GetPaymentAllocationsPageAsync(new PageRequest
        {
            PageNumber = GetPage(AccountingEntityType.PaymentAllocations),
            PageSize = PageSize,
            Search = sourceFilter
        });
        await HydrateListLookupsAsync(AccountingEntityType.PaymentAllocations);
    }

    private async Task ChangeAllocationPageAsync(int delta)
    {
        if (!Section.HasValue || Section.Value is not (AccountingEntityType.ReceiptVouchers or AccountingEntityType.PaymentVouchers))
            return;

        _pageByEntity[AccountingEntityType.PaymentAllocations] = Math.Max(1, GetPage(AccountingEntityType.PaymentAllocations) + delta);
        await LoadPaymentAllocationsForVoucherSectionAsync(Section.Value);
    }

    private Task OpenCurrentRecordAsync(Guid id) =>
        OpenRecordInTab(CurrentListEntity, id, GetEntityDisplayName(CurrentListEntity));

    private Task OpenAccountFromTreeAsync(Guid id)
        => OpenRecordInTab(AccountingEntityType.Accounts, id, "حساب");

    private Task ExpandAllAccountTreeAsync()
    {
        _accountTreeCollapseAllKey = Math.Max(_accountTreeCollapseAllKey, _accountTreeExpandAllKey);
        _accountTreeExpandAllKey++;
        _accountTreeExpanded = true;
        return InvokeAsync(StateHasChanged);
    }

    private Task CollapseAllAccountTreeAsync()
    {
        _accountTreeExpandAllKey = Math.Max(_accountTreeExpandAllKey, _accountTreeCollapseAllKey);
        _accountTreeCollapseAllKey++;
        _accountTreeExpanded = false;
        return InvokeAsync(StateHasChanged);
    }

    private Task ToggleAccountTreeExpansionAsync()
        => _accountTreeExpanded
            ? CollapseAllAccountTreeAsync()
            : ExpandAllAccountTreeAsync();

    private async Task OpenChildAccountAsync()
    {
        var parentId = SelectedAccountId;
        if (!parentId.HasValue)
        {
            Snackbar.Warning("اختر حسابًا من الشجرة أولًا ثم أنشئ حسابًا فرعيًا.");
            return;
        }

        var parent = _accountsPage.Items.FirstOrDefault(x => x.Id == parentId.Value);
        if (parent is null)
        {
            try
            {
                parent = await AccountingService.GetAccountByIdAsync(parentId.Value);
            }
            catch
            {
                parent = null;
            }
        }

        if (parent is null)
        {
            Snackbar.Error("تعذر تحميل بيانات الحساب الأب.");
            return;
        }

        try
        {
            var tab = Workspace.OpenNewEntityTab(AccountingEntityType.Accounts);
            InitializeNewModel(tab);

            if (tab.Model is AccountEditor.FormModel model)
            {
                model.ParentAccountId = parent.Id;
                model.Level = Math.Clamp(parent.Level + 1, 1, 255);
                model.AccountClass = parent.AccountClass;
                model.NormalBalance = parent.NormalBalance;
                model.AccountType = AccountType.Posting;
                model.IsPostingAccount = true;
                model.AllowManualPosting = true;
                model.IsControlAccount = false;
            }

            _accountOverviewAccountId = null;
            _accountOverviewLoading = false;
            _accountOverview = AccountOverviewMetrics.Empty with
            {
                CurrencyText = _baseCurrencyText ?? string.Empty,
                PeriodCaption = "سيُنشأ تحت الحساب المحدد"
            };

            await LoadFinancialAncestorsAsync(parent.Id);
            await ReserveAutomaticNumberAsync(tab);
            tab.CaptureBaseline(SerializeModel(tab.Model));
            Workspace.NotifyStateChanged();
        }
        catch (ApiClientException ex)
        {
            ShowAccountingError(ex.Error);
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
        }
    }

    private async Task OpenRecordInTab(AccountingEntityType entityType, Guid id, string title)
    {
        // Preserve the already loaded account name on an existing tab. Opening it
        // again from the tree must not rename the tab to the generic "حساب" label.
        var existingAccountTab = entityType == AccountingEntityType.Accounts
            ? Workspace.Tabs.FirstOrDefault(t => t.EntityType == entityType && !t.IsListTab && t.EntityId == id)
            : null;
        var tab = Workspace.OpenOrActivateEntityTab(entityType, id, existingAccountTab?.Title ?? title);
        if (!tab.IsInitialized)
        {
            await LoadExistingRecordAsync(tab, id);
        }
        else if (entityType == AccountingEntityType.Accounts)
        {
            await LoadAccountOverviewAsync(id);
        }
    }

    private async Task LoadExistingRecordAsync(AccountingTabState tab, Guid id)
    {
        tab.IsLoading = true;
        Workspace.NotifyStateChanged();

        try
        {
            switch (tab.EntityType)
            {
                case AccountingEntityType.Accounts:
                    {
                        var dto = await AccountingService.GetAccountByIdAsync(id) ?? throw NotFound("الحساب");
                        if (dto.ParentAccountId is Guid parentId) await LoadFinancialAncestorsAsync(parentId);
                        var model = new AccountEditor.FormModel
                        {
                            Code = dto.Code,
                            NameAr = dto.NameAr,
                            NameEn = dto.NameEn,
                            ParentAccountId = dto.ParentAccountId,
                            Level = dto.Level,
                            AccountClass = dto.AccountClass,
                            FinancialStatementCategory = dto.FinancialStatementCategory,
                            AccountType = dto.AccountType,
                            NormalBalance = dto.NormalBalance,
                            IsPostingAccount = dto.IsPostingAccount,
                            IsControlAccount = dto.IsControlAccount,
                            AllowManualPosting = dto.AllowManualPosting,
                            IsSystemAccount = dto.IsSystemAccount,
                            IsActive = dto.IsActive,
                            EffectiveDate = dto.EffectiveDate,
                            RowVersion = dto.RowVersion
                        };
                        RememberAccountLookups([dto]);
                        CompleteLoadedTab(tab, dto.Id, $"{dto.Code} - {dto.NameAr}", model);
                        await LoadAccountOverviewAsync(dto.Id);
                        break;
                    }
                case AccountingEntityType.FiscalYears:
                    {
                        var dto = await AccountingService.GetFiscalYearByIdAsync(id) ?? throw NotFound("السنة المالية");
                        RememberFiscalYearLookups([dto]);
                        _fiscalYearDtos[dto.Id] = dto;
                        var model = new FiscalYearEditor.FormModel
                        {
                            Code = dto.Code,
                            Name = dto.Name,
                            StartDate = dto.StartDate,
                            EndDate = dto.EndDate,
                            Status = dto.Status,
                            OriginalStatus = dto.Status,
                            RowVersion = dto.RowVersion
                        };
                        CompleteLoadedTab(tab, dto.Id, $"{dto.Code} - {dto.Name}", model);
                        break;
                    }
                case AccountingEntityType.FiscalPeriods:
                    {
                        var dto = await AccountingService.GetFiscalPeriodByIdAsync(id) ?? throw NotFound("الفترة المالية");
                        await EnsureFiscalYearLookupAsync(dto.FiscalYearId);
                        RememberFiscalPeriodLookups([dto]);
                        var model = new FiscalPeriodEditor.FormModel
                        {
                            FiscalYearId = dto.FiscalYearId,
                            PeriodNumber = dto.PeriodNumber,
                            Name = dto.Name,
                            StartDate = dto.StartDate,
                            EndDate = dto.EndDate,
                            Status = dto.Status,
                            OriginalStatus = dto.Status,
                            SalesLocked = dto.SalesLocked,
                            InventoryLocked = dto.InventoryLocked,
                            AccountingLocked = dto.AccountingLocked,
                            RowVersion = dto.RowVersion
                        };
                        CompleteLoadedTab(tab, dto.Id, $"الفترة {dto.PeriodNumber} - {dto.Name}", model);
                        break;
                    }
                case AccountingEntityType.Journals:
                    {
                        var dto = await AccountingService.GetJournalByIdAsync(id) ?? throw NotFound("القيد");
                        await EnsureFiscalPeriodLookupAsync(dto.FiscalPeriodId);
                        var lines = new List<UiJournalLinesEditor.EditableJournalLine>();
                        foreach (var line in dto.Lines.OrderBy(x => x.LineNumber))
                        {
                            var account = await EnsureAccountLookupAsync(line.AccountId);
                            var costCenter = await EnsureCostCenterLookupAsync(line.CostCenterId);
                            var customer = await EnsureCustomerLookupAsync(line.CustomerId);
                            var supplier = await EnsureSupplierLookupAsync(line.SupplierId);
                            var employee = await EnsureEmployeeAccountLookupAsync(line.EmployeeId);
                            var currency = await EnsureCurrencyLookupAsync(line.TransactionCurrencyId);
                            lines.Add(new UiJournalLinesEditor.EditableJournalLine
                            {
                                AccountId = line.AccountId,
                                AccountDisplay = account?.PrimaryText ?? line.AccountId.ToString("D"),
                                AccountLookupItem = account,
                                Description = line.Description ?? string.Empty,
                                CostCenterId = line.CostCenterId,
                                CostCenterDisplay = costCenter?.PrimaryText,
                                CostCenterLookupItem = costCenter,
                                DebitAmount = line.TransactionDebitAmount ?? line.DebitAmount,
                                CreditAmount = line.TransactionCreditAmount ?? line.CreditAmount,
                                CustomerId = line.CustomerId,
                                CustomerLookupItem = customer,
                                SupplierId = line.SupplierId,
                                SupplierLookupItem = supplier,
                                EmployeeId = line.EmployeeId,
                                EmployeeLookupItem = employee,
                                ProductVariantId = line.ProductVariantId,
                                WarehouseId = line.WarehouseId,
                                TransactionCurrencyId = line.TransactionCurrencyId,
                                CurrencyCode = line.TransactionCurrencyCodeSnapshot,
                                CurrencyLookupItem = currency,
                                ResolvedExchangeRate = line.ExchangeRateSource == ExchangeRateSource.Manual ? null : line.ExchangeRate,
                                ManualExchangeRate = line.ExchangeRateSource == ExchangeRateSource.Manual ? line.ExchangeRate : null
                            });
                        }

                        var sourceDocumentCode = await ResolveSourceDocumentCodeAsync(
                            dto.SourceDocumentType,
                            dto.SourceDocumentId);

                        var reversedJournalCode = dto.Reversal?.ReversalJournalNumber;

                        var model = new JournalEntryEditor.FormModel
                        {
                            JournalNumber = dto.JournalNumber,
                            JournalType = dto.JournalType,
                            PostingDate = dto.PostingDate,
                            DocumentDate = dto.DocumentDate,
                            FiscalPeriodId = dto.FiscalPeriodId,
                            Description = dto.Description,
                            SourceModule = dto.SourceModule,
                            SourceDocumentType = dto.SourceDocumentType,
                            SourceDocumentId = dto.SourceDocumentId,
                            SourceDocumentCode = sourceDocumentCode,
                            Status = dto.Status,
                            ReversedJournalId = dto.ReversedJournalId,
                            ReversedJournalCode = reversedJournalCode,
                            ReversalInfo = dto.Reversal,
                            RowVersion = dto.RowVersion,
                            Lines = lines
                        };
                        CompleteLoadedTab(tab, dto.Id, dto.JournalNumber, model);
                        break;
                    }
                case AccountingEntityType.PostingProfiles:
                    {
                        var dto = await AccountingService.GetPostingProfileByIdAsync(id) ?? throw NotFound("ملف الترحيل");
                        var lines = new List<UiPostingProfileLinesEditor.EditablePostingProfileLine>();
                        foreach (var line in dto.Lines)
                        {
                            var account = await EnsureAccountLookupAsync(line.AccountId);
                            lines.Add(new UiPostingProfileLinesEditor.EditablePostingProfileLine
                            {
                                AccountRole = line.AccountRole,
                                AccountId = line.AccountId,
                                AccountDisplay = account?.PrimaryText ?? line.AccountId.ToString("D"),
                                AccountLookupItem = account,
                                IsRequired = line.IsRequired
                            });
                        }
                        var model = new PostingProfileEditor.FormModel
                        {
                            Code = dto.Code,
                            Name = dto.Name,
                            Module = dto.Module,
                            DocumentType = dto.DocumentType,
                            IsActive = dto.IsActive,
                            RowVersion = dto.RowVersion,
                            Lines = lines
                        };
                        CompleteLoadedTab(tab, dto.Id, $"{dto.Code} - {dto.Name}", model);
                        break;
                    }
                case AccountingEntityType.CostCenters:
                    {
                        var dto = await AccountingService.GetCostCenterByIdAsync(id) ?? throw NotFound("مركز التكلفة");
                        await EnsureCostCenterLookupAsync(dto.ParentCostCenterId);
                        RememberCostCenterLookups([dto]);
                        var model = new CostCenterEditor.FormModel
                        {
                            Code = dto.Code,
                            NameAr = dto.NameAr,
                            NameEn = dto.NameEn,
                            ParentCostCenterId = dto.ParentCostCenterId,
                            IsActive = dto.IsActive,
                            RowVersion = dto.RowVersion
                        };
                        CompleteLoadedTab(tab, dto.Id, $"{dto.Code} - {dto.NameAr}", model);
                        break;
                    }
                case AccountingEntityType.ReceiptVouchers:
                    {
                        var dto = await AccountingService.GetReceiptVoucherByIdAsync(id) ?? throw NotFound("سند القبض");
                        var lines = await MapReceiptSettlementLinesAsync(dto.Lines);
                        var voucherJournal = await LoadVoucherJournalAsync(dto.JournalEntryId);
                        var model = new ReceiptVoucherEditor.FormModel
                        {
                            VoucherNumber = dto.VoucherNumber,
                            VoucherDate = dto.VoucherDate,
                            BaseCurrencyId = dto.BaseCurrencyId,
                            BaseCurrencyCode = dto.BaseCurrencyCodeSnapshot,
                            BaseCurrencyDecimalPlaces = dto.BaseCurrencyDecimalPlacesSnapshot,
                            BaseTotalAmount = dto.BaseTotalAmount,
                            Description = dto.Description ?? string.Empty,
                            Status = dto.Status,
                            JournalEntryId = dto.JournalEntryId,
                            GeneratedJournalNumber = voucherJournal?.JournalNumber,
                            ReversalJournalId = voucherJournal?.ReversedJournalId,
                            ReversalPosted = voucherJournal?.Reversal?.ReversalJournalStatus == JournalEntryStatus.Posted,
                            JournalLoaded = voucherJournal is not null,
                            OriginalPostingDate = voucherJournal?.PostingDate,
                            RowVersion = dto.RowVersion,
                            Lines = lines
                        };
                        RememberPaymentSourceLookups([dto]);
                        CompleteLoadedTab(tab, dto.Id, dto.VoucherNumber, model);
                        break;
                    }
                case AccountingEntityType.PaymentVouchers:
                    {
                        var dto = await AccountingService.GetPaymentVoucherByIdAsync(id) ?? throw NotFound("سند الصرف");
                        var lines = await MapPaymentSettlementLinesAsync(dto.Lines);
                        var voucherJournal = await LoadVoucherJournalAsync(dto.JournalEntryId);
                        var model = new PaymentVoucherEditor.FormModel
                        {
                            VoucherNumber = dto.VoucherNumber,
                            VoucherDate = dto.VoucherDate,
                            BaseCurrencyId = dto.BaseCurrencyId,
                            BaseCurrencyCode = dto.BaseCurrencyCodeSnapshot,
                            BaseCurrencyDecimalPlaces = dto.BaseCurrencyDecimalPlacesSnapshot,
                            BaseTotalAmount = dto.BaseTotalAmount,
                            Description = dto.Description ?? string.Empty,
                            Status = dto.Status,
                            JournalEntryId = dto.JournalEntryId,
                            GeneratedJournalNumber = voucherJournal?.JournalNumber,
                            ReversalJournalId = voucherJournal?.ReversedJournalId,
                            ReversalPosted = voucherJournal?.Reversal?.ReversalJournalStatus == JournalEntryStatus.Posted,
                            JournalLoaded = voucherJournal is not null,
                            OriginalPostingDate = voucherJournal?.PostingDate,
                            RowVersion = dto.RowVersion,
                            Lines = lines
                        };
                        RememberPaymentSourceLookups([dto]);
                        CompleteLoadedTab(tab, dto.Id, dto.VoucherNumber, model);
                        break;
                    }
                case AccountingEntityType.PaymentAllocations:
                    {
                        var dto = await AccountingService.GetPaymentAllocationByIdAsync(id) ?? throw NotFound("تخصيص السداد");
                        var sourceType = dto.ReceiptVoucherLineId.HasValue ? PaymentSourceType.ReceiptVoucher : PaymentSourceType.PaymentVoucher;
                        var sourceLineId = dto.ReceiptVoucherLineId ?? dto.PaymentVoucherLineId;
                        if (sourceLineId.HasValue) await EnsurePaymentSourceLineLookupAsync(sourceType, sourceLineId.Value);
                        var model = new PaymentAllocationEditor.FormModel
                        {
                            PaymentSourceType = sourceType,
                            ReceiptVoucherLineId = dto.ReceiptVoucherLineId,
                            PaymentVoucherLineId = dto.PaymentVoucherLineId,
                            TargetDocumentType = dto.TargetDocumentType,
                            TargetDocumentId = dto.TargetDocumentId,
                            CurrencyId = dto.CurrencyId,
                            CurrencyCodeSnapshot = dto.CurrencyCodeSnapshot,
                            AllocatedAmount = dto.AllocatedAmount,
                            ExchangeRate = dto.ExchangeRate,
                            BaseAllocatedAmount = dto.BaseAllocatedAmount,
                            AllocatedAtUtc = dto.AllocatedAtUtc,
                            IsReversed = dto.IsReversed,
                            RowVersion = dto.RowVersion,
                            ReversalReason = dto.ReversalReason
                        };
                        CompleteLoadedTab(tab, dto.Id, $"تخصيص {dto.AllocatedAmount:N2} {dto.CurrencyCodeSnapshot}", model);
                        break;
                    }
                case AccountingEntityType.CashAccounts:
                    {
                        var dto = await AccountingService.GetCashAccountByIdAsync(id) ?? throw NotFound("الصندوق");
                        var boxId = dto.CashBoxId ?? dto.Id;
                        var members = (await FetchAllCashAccountsAsync()).Where(x => (x.CashBoxId ?? x.Id) == boxId).ToArray();
                        if (members.Length == 0) throw NotFound("الصندوق");
                        var root = members.FirstOrDefault(x => x.Id == boxId) ?? members[0];
                        foreach (var member in members)
                        {
                            await EnsureAccountLookupAsync(member.AccountId);
                            await EnsureCurrencyLookupAsync(member.CurrencyId);
                        }
                        var model = new CashAccountEditor.FormModel
                        {
                            CashBoxId = boxId,
                            Code = root.CashBoxCode ?? root.Code,
                            Name = root.CashBoxName ?? root.Name,
                            RequiresOpenShift = root.RequiresOpenShift,
                            Currencies = members.OrderBy(x => x.Code).Select(x => new CashAccountEditor.CurrencyLine
                            {
                                Id = x.Id, AccountId = x.AccountId, CurrencyId = x.CurrencyId,
                                MovementType = x.MovementType, IsDefault = x.IsDefault,
                                IsActive = x.IsActive, RowVersion = x.RowVersion
                            }).ToList()
                        };
                        CompleteLoadedTab(tab, root.Id, $"{model.Code} - {model.Name}", model);
                        break;
                    }
                case AccountingEntityType.BankAccounts:
                    {
                        var dto = await AccountingService.GetBankAccountByIdAsync(id) ?? throw NotFound("الحساب البنكي");
                        await EnsureAccountLookupAsync(dto.AccountId);
                        await EnsureCurrencyLookupAsync(dto.CurrencyId);
                        await RememberBankAccountLookupsAsync([dto]);
                        var model = new BankAccountEditor.FormModel
                        {
                            Code = dto.Code,
                            BankName = dto.BankName,
                            AccountName = dto.AccountName,
                            AccountNumber = dto.AccountNumber,
                            IBAN = dto.IBAN,
                            AccountId = dto.AccountId,
                            CurrencyId = dto.CurrencyId,
                            IsActive = dto.IsActive,
                            RowVersion = dto.RowVersion
                        };
                        CompleteLoadedTab(tab, dto.Id, $"{dto.BankName} - {dto.AccountName}", model);
                        break;
                    }
                case AccountingEntityType.CashShifts:
                    {
                        var dto = await AccountingService.GetCashShiftByIdAsync(id) ?? throw NotFound("وردية الصندوق");
                        await EnsureCashAccountLookupAsync(dto.CashAccountId);
                        if (_cashAccountDtos.TryGetValue(dto.CashAccountId, out var shiftCash))
                            await EnsureCurrencyLookupAsync(shiftCash.CurrencyId);
                        var model = await BuildShiftEditorModelAsync(dto);
                        CompleteLoadedTab(tab, dto.Id, $"وردية {model.ShiftNumber}", model);
                        break;
                    }
                case AccountingEntityType.Expenses:
                    {
                        var dto = await AccountingService.GetExpenseByIdAsync(id) ?? throw NotFound("المصروف");
                        await EnsureExpenseTypeLookupAsync(dto.ExpenseTypeId);
                        await EnsureAccountLookupAsync(dto.ExpenseAccountId);
                        await EnsureCashAccountLookupAsync(dto.CashAccountId);
                        await EnsureBankAccountLookupAsync(dto.BankAccountId);
                        var model = new ExpenseEditor.FormModel
                        {
                            ExpenseNumber = dto.ExpenseNumber,
                            ExpenseDate = dto.ExpenseDate,
                            ExpenseTypeId = dto.ExpenseTypeId,
                            ExpenseAccountId = dto.ExpenseAccountId,
                            Beneficiary = dto.Beneficiary,
                            Amount = dto.Amount,
                            CurrencyId = dto.CurrencyId, CurrencyCode = dto.CurrencyCodeSnapshot,
                            ExchangeRate = dto.ExchangeRate, BaseAmount = dto.BaseAmount, BaseCurrencyCode = dto.BaseCurrencyCodeSnapshot,
                            BaseDecimalPlaces = dto.BaseCurrencyDecimalPlacesSnapshot ?? 2,
                            PaymentMethod = dto.PaymentMethod,
                            CashAccountId = dto.CashAccountId,
                            BankAccountId = dto.BankAccountId,
                            Description = dto.Description,
                            Status = dto.Status,
                            JournalEntryId = dto.JournalEntryId,
                            RowVersion = dto.RowVersion
                        };
                        CompleteLoadedTab(tab, dto.Id, dto.ExpenseNumber, model);
                        break;
                    }
                case AccountingEntityType.ExpenseTypes:
                    {
                        var dto = await AccountingService.GetExpenseTypeByIdAsync(id) ?? throw NotFound("نوع المصروف");
                        await EnsureAccountLookupAsync(dto.DefaultExpenseAccountId);
                        RememberExpenseTypeLookups([dto]);
                        var model = new ExpenseTypeEditor.FormModel
                        {
                            Code = dto.Code,
                            NameAr = dto.NameAr,
                            NameEn = dto.NameEn,
                            DefaultExpenseAccountId = dto.DefaultExpenseAccountId,
                            IsActive = dto.IsActive,
                            RowVersion = dto.RowVersion
                        };
                        CompleteLoadedTab(tab, dto.Id, $"{dto.Code} - {dto.NameAr}", model);
                        break;
                    }
                default:
                    throw new InvalidOperationException("نوع السجل غير مدعوم.");
            }
        }
        catch (ApiClientException ex)
        {
            ShowAccountingError(ex.Error);
        }
        catch (InvalidOperationException)
        {
            Snackbar.Error("تعذر تحميل السجل المطلوب أو أن نوعه غير مدعوم.");
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            tab.IsLoading = false;
            Workspace.NotifyStateChanged();
        }
    }

    private static InvalidOperationException NotFound(string entityName) =>
        new($"لم يتم العثور على {entityName} المطلوب.");

    private static string SerializeModel(object? model) =>
        model is null ? string.Empty : JsonSerializer.Serialize(model, model.GetType());

    private static string ShortId(Guid value) => value.ToString("N")[..8];

    private void CompleteLoadedTab(AccountingTabState tab, Guid id, string title, object model)
    {
        tab.CompleteSave(id, title, model, SerializeModel(model));
        tab.IsLoading = false;
    }

    private async Task<List<UiVoucherSettlementLinesEditor.EditableSettlementLine>> MapReceiptSettlementLinesAsync(
        IEnumerable<ReceiptVoucherLineDto> source)
    {
        var result = new List<UiVoucherSettlementLinesEditor.EditableSettlementLine>();
        foreach (var line in source)
        {
            result.Add(await MapSettlementLineAsync(
                line.PartyType, line.CustomerId, line.SupplierId, line.EmployeeId,
                line.PartyNameSnapshot, line.CounterpartyAccountId,
                line.PaymentMethod, line.CashAccountId, line.BankAccountId, line.SettlementAccountId,
                line.CurrencyId, line.CurrencyCodeSnapshot, line.Amount, line.ExchangeRate,
                line.ExchangeRateDate, line.ExchangeRateSource, line.BaseAmount,
                line.ReferenceNumber, line.ReferenceDate, line.ReferenceType, line.ReferenceId,
                line.Description, line.AccountId));
        }
        return result;
    }

    private async Task<List<UiVoucherSettlementLinesEditor.EditableSettlementLine>> MapPaymentSettlementLinesAsync(
        IEnumerable<PaymentVoucherLineDto> source)
    {
        var result = new List<UiVoucherSettlementLinesEditor.EditableSettlementLine>();
        foreach (var line in source)
        {
            result.Add(await MapSettlementLineAsync(
                line.PartyType, line.CustomerId, line.SupplierId, line.EmployeeId,
                line.PartyNameSnapshot, line.CounterpartyAccountId,
                line.PaymentMethod, line.CashAccountId, line.BankAccountId, line.SettlementAccountId,
                line.CurrencyId, line.CurrencyCodeSnapshot, line.Amount, line.ExchangeRate,
                line.ExchangeRateDate, line.ExchangeRateSource, line.BaseAmount,
                line.ReferenceNumber, line.ReferenceDate, line.ReferenceType, line.ReferenceId,
                line.Description, line.AccountId));
        }
        return result;
    }

    private async Task<UiVoucherSettlementLinesEditor.EditableSettlementLine> MapSettlementLineAsync(
        SettlementPartyType? partyType, Guid? customerId, Guid? supplierId, Guid? employeeId,
        string? partyName, Guid? counterpartyAccountId, PaymentMethod? paymentMethod,
        Guid? cashAccountId, Guid? bankAccountId, Guid? settlementAccountId,
        Guid? currencyId, string? currencyCode, decimal amount, decimal? exchangeRate,
        DateOnly? exchangeRateDate, ExchangeRateSource? exchangeRateSource, decimal? baseAmount,
        string? referenceNumber, DateOnly? referenceDate, string? referenceType, Guid? referenceId,
        string? description, Guid legacyAccountId)
    {
        UiLookupItem? partyLookup = null;
        if (customerId.HasValue) partyLookup = await EnsureCustomerLookupAsync(customerId);
        else if (supplierId.HasValue) partyLookup = await EnsureSupplierLookupAsync(supplierId);
        else if (employeeId.HasValue) partyLookup = await EnsureEmployeeAccountLookupAsync(employeeId);

        var counterpartyLookup = await EnsureAccountLookupAsync(counterpartyAccountId ?? (partyType is null ? legacyAccountId : null));
        UiLookupItem? settlementLookup = null;
        if (cashAccountId.HasValue) settlementLookup = await EnsureCashAccountLookupAsync(cashAccountId);
        else if (bankAccountId.HasValue) settlementLookup = await EnsureBankAccountLookupAsync(bankAccountId);
        else if (settlementAccountId.HasValue) settlementLookup = await EnsureAccountLookupAsync(settlementAccountId);

        var currencyLookup = await EnsureCurrencyLookupAsync(currencyId);
        var selection = AccountingVoucherSettlementSelectionRules.Normalize(
            paymentMethod, cashAccountId, bankAccountId, settlementAccountId);

        return new UiVoucherSettlementLinesEditor.EditableSettlementLine
        {
            PartyType = (UiSettlementPartyKind)(byte)(partyType ?? SettlementPartyType.Other),
            CustomerId = customerId,
            SupplierId = supplierId,
            EmployeeId = employeeId,
            PartyName = partyName ?? (partyType is null ? "سطر تاريخي" : null),
            CounterpartyAccountId = counterpartyAccountId ?? (partyType is null ? legacyAccountId : null),
            PaymentMethod = (UiPaymentMethodKind)(byte)(paymentMethod ?? PaymentMethod.Other),
            CashAccountId = selection.CashAccountId,
            BankAccountId = selection.BankAccountId,
            SettlementAccountId = selection.SettlementAccountId,
            CurrencyId = currencyId,
            CurrencyCodeSnapshot = currencyCode,
            Amount = amount,
            ResolvedExchangeRate = exchangeRateSource == ExchangeRateSource.Manual ? null : exchangeRate,
            ManualExchangeRate = exchangeRateSource == ExchangeRateSource.Manual ? exchangeRate : null,
            ExchangeRateDate = exchangeRateDate,
            ExchangeRateSource = exchangeRateSource.HasValue ? (UiExchangeRateSourceKind?)(byte)exchangeRateSource.Value : null,
            BaseAmount = baseAmount,
            ReferenceNumber = referenceNumber,
            ReferenceDate = referenceDate,
            ReferenceType = referenceType,
            ReferenceId = referenceId,
            Description = description,
            PartyLookupItem = partyLookup,
            CounterpartyAccountLookupItem = counterpartyLookup,
            SettlementLookupItem = settlementLookup,
            CurrencyLookupItem = currencyLookup
        };
    }

    private async Task SaveActiveAsync()
    {
        if (Workspace.ActiveTab is not { IsListTab: false } tab || tab.Model is null || !CanSaveActive)
            return;

        tab.IsSaving = true;
        Workspace.NotifyStateChanged();

        try
        {
            if (!await ValidateUniqueFieldsBeforeSaveAsync(tab))
                return;

            // Account updates perform their no-write save check immediately before PUT,
            // using the *same immutable request* for both calls (see SaveAccountAsync).

            switch (tab.EntityType)
            {
                case AccountingEntityType.Accounts:
                    await SaveAccountAsync(tab, (AccountEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.FiscalYears:
                    await SaveFiscalYearAsync(tab, (FiscalYearEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.FiscalPeriods:
                    await SaveFiscalPeriodAsync(tab, (FiscalPeriodEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.Journals:
                    await SaveJournalAsync(tab, (JournalEntryEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.PostingProfiles:
                    await SavePostingProfileAsync(tab, (PostingProfileEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.CostCenters:
                    await SaveCostCenterAsync(tab, (CostCenterEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.ReceiptVouchers:
                    await SaveReceiptVoucherAsync(tab, (ReceiptVoucherEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.PaymentVouchers:
                    await SavePaymentVoucherAsync(tab, (PaymentVoucherEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.PaymentAllocations:
                    await SavePaymentAllocationAsync(tab, (PaymentAllocationEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.CashAccounts:
                    await SaveCashAccountAsync(tab, (CashAccountEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.BankAccounts:
                    await SaveBankAccountAsync(tab, (BankAccountEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.CashShifts:
                    await SaveCashShiftAsync(tab, (CashShiftEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.Expenses:
                    await SaveExpenseAsync(tab, (ExpenseEditor.FormModel)tab.Model);
                    break;
                case AccountingEntityType.ExpenseTypes:
                    await SaveExpenseTypeAsync(tab, (ExpenseTypeEditor.FormModel)tab.Model);
                    break;
                default:
                    Snackbar.Warning("الحفظ غير متاح لهذا النوع من السجلات.");
                    break;
            }
        }
        catch (ApiClientException ex)
        {
            // القيود الفريدة تُفحص قبل الحفظ، وهذا الفرع مجرد حماية احتياطية
            // لسباق نادر بين عمليتي حفظ متزامنتين.
            if (!TryApplyUniqueConflictToModel(tab, ex.Error.Code))
                ShowAccountingError(ex.Error);
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            tab.IsSaving = false;
            Workspace.NotifyStateChanged();
        }
    }

    private async Task SaveAccountAsync(AccountingTabState tab, AccountEditor.FormModel model)
    {
        if (string.IsNullOrWhiteSpace(model.Code) || string.IsNullOrWhiteSpace(model.NameAr))
        {
            Snackbar.Warning("كود الحساب والاسم العربي مطلوبان.");
            return;
        }
        if (model.Level is < 1 or > 255)
        {
            Snackbar.Warning("مستوى الحساب يجب أن يكون بين 1 و255.");
            return;
        }

        model.FinancialCategoryError = null;
        if (model.ParentAccountId is Guid financialParentId) await LoadFinancialAncestorsAsync(financialParentId);
        if (ResolveFinancialCategory(model.AccountClass, model.FinancialStatementCategory, model.ParentAccountId) is null)
        {
            model.FinancialCategoryError = "حدد تصنيف القوائم المالية أو اختر حساباً أب مصنفاً.";
            Snackbar.Warning(model.FinancialCategoryError);
            return;
        }
        AccountDto? result;
        if (tab.IsNew)
        {
            result = await AccountingService.CreateAccountAsync(new CreateAccountRequest(
                model.Code.Trim(), model.NameAr.Trim(), NullIfBlank(model.NameEn), model.ParentAccountId,
                checked((byte)model.Level), model.AccountClass, model.AccountType, model.NormalBalance,
                model.IsPostingAccount, model.IsControlAccount, model.AllowManualPosting,
                model.IsSystemAccount, model.IsActive, model.EffectiveDate, model.FinancialStatementCategory));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            var accountId = tab.EntityId!.Value;
            // Capture once: no divergence between the inspected values and the PUT body.
            var update = BuildAccountUpdateRequest(model);
            if (!await ValidateAccountBeforeSaveAsync(accountId, update))
                return;

            result = await AccountingService.UpdateAccountAsync(accountId, update);
        }

        await CompleteSaveAsync(tab, result?.Id, result is null ? null : $"{result.Code} - {result.NameAr}", "تم حفظ الحساب بنجاح.");
    }

    private async Task SaveFiscalYearAsync(AccountingTabState tab, FiscalYearEditor.FormModel model)
    {
        if (string.IsNullOrWhiteSpace(model.Code) || string.IsNullOrWhiteSpace(model.Name) || !model.StartDate.HasValue || !model.EndDate.HasValue)
        {
            Snackbar.Warning("الكود والاسم وتاريخا بداية ونهاية السنة المالية مطلوبة.");
            return;
        }
        if (model.EndDate < model.StartDate)
        {
            Snackbar.Warning("تاريخ نهاية السنة المالية يجب أن يكون بعد تاريخ البداية.");
            return;
        }

        var wasNewYear = tab.IsNew;
        FiscalYearDto? result;
        if (tab.IsNew)
        {
            result = await AccountingService.CreateFiscalYearAsync(new CreateFiscalYearRequest(
                model.Code.Trim(), model.Name.Trim(), model.StartDate.Value, model.EndDate.Value));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            result = model.OriginalStatus == FiscalYearStatus.Future
                ? await AccountingService.UpdateFiscalYearAsync(tab.EntityId!.Value, new UpdateFiscalYearRequest(
                    model.Code.Trim(), model.Name.Trim(), model.StartDate.Value, model.EndDate.Value, model.RowVersion))
                : await AccountingService.GetFiscalYearByIdAsync(tab.EntityId!.Value);
        }

        // Workflow transitions are deliberately separate from saving the year.
        if (result is not null)
        {
            model.Status = result.Status;
            model.OriginalStatus = result.Status;
            model.RowVersion = result.RowVersion;
        }

        await CompleteSaveAsync(tab, result?.Id, result is null ? null : $"{result.Code} - {result.Name}", "تم حفظ السنة المالية بنجاح.");
        if (result is not null)
            _fiscalYearDtos[result.Id] = result;
        if (wasNewYear && result is not null && Section == AccountingEntityType.FiscalYears)
            await SelectFiscalYearAsync(result.Id);
    }

    private async Task SaveFiscalPeriodAsync(AccountingTabState tab, FiscalPeriodEditor.FormModel model)
    {
        if (model.FiscalYearId == Guid.Empty || string.IsNullOrWhiteSpace(model.Name))
        {
            Snackbar.Warning("السنة المالية واسم الفترة مطلوبان.");
            return;
        }
        if (model.PeriodNumber is < 1 or > 255)
        {
            Snackbar.Warning("رقم الفترة غير صالح.");
            return;
        }
        if (model.EndDate < model.StartDate)
        {
            Snackbar.Warning("تاريخ نهاية الفترة يجب أن يكون بعد تاريخ البداية.");
            return;
        }
        // Early feedback; the application integrity service remains authoritative.
        var owningYear = _fiscalYearDtos.GetValueOrDefault(model.FiscalYearId)
            ?? await AccountingService.GetFiscalYearByIdAsync(model.FiscalYearId);
        if (owningYear is null || model.StartDate < owningYear.StartDate || model.EndDate > owningYear.EndDate)
        {
            Snackbar.Warning("تواريخ الفترة يجب أن تقع بالكامل ضمن تاريخ بداية ونهاية السنة المالية المختارة.");
            return;
        }

        FiscalPeriodDto? result;
        if (tab.IsNew)
        {
            result = await AccountingService.CreateFiscalPeriodAsync(new CreateFiscalPeriodRequest(
                model.FiscalYearId, checked((byte)model.PeriodNumber), model.Name.Trim(), model.StartDate, model.EndDate));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            result = model.OriginalStatus == FiscalPeriodStatus.Open
                ? await AccountingService.UpdateFiscalPeriodAsync(tab.EntityId!.Value, new UpdateFiscalPeriodRequest(
                    model.Name.Trim(), model.StartDate, model.EndDate, model.RowVersion))
                : await AccountingService.GetFiscalPeriodByIdAsync(tab.EntityId!.Value);
        }

        if (result is not null && result.Status != FiscalPeriodStatus.Closed &&
            (result.SalesLocked != model.SalesLocked || result.InventoryLocked != model.InventoryLocked || result.AccountingLocked != model.AccountingLocked))
        {
            result = await AccountingService.SetPeriodLocksAsync(result.Id, new SetFiscalPeriodLocksRequest(
                model.SalesLocked, model.InventoryLocked, model.AccountingLocked, result.RowVersion));
        }

        // Closing a period is never a side effect of saving its details or locks.
        if (result is not null)
        {
            model.Status = result.Status;
            model.OriginalStatus = result.Status;
            model.SalesLocked = result.SalesLocked;
            model.InventoryLocked = result.InventoryLocked;
            model.AccountingLocked = result.AccountingLocked;
            model.RowVersion = result.RowVersion;
        }

        await CompleteSaveAsync(tab, result?.Id, result is null ? null : $"الفترة {result.PeriodNumber} - {result.Name}", "تم حفظ الفترة المالية بنجاح.");
    }

    private bool CanRunFiscalAction(AccountingTabState? tab) =>
        tab is { IsListTab: false, IsNew: false, IsSaving: false, IsLoading: false,
                 IsDirty: false, IsEditMode: false, EntityId: Guid };

    private static string FiscalReadinessMessage(FiscalCloseReadinessDto? readiness)
    {
        if (readiness is null) return "لم يتوفر تقرير الجاهزية.";
        var issues = readiness.Checks.Where(x => !x.Passed).Select(x =>
            $"• {x.Description} (عدد الموانع: {x.BlockingCount})").ToArray();
        return issues.Length == 0
            ? "اجتاز فحص الجاهزية الحالي جميع المتطلبات المسجلة."
            : string.Join("\n", issues);
    }

    private async Task CheckActiveFiscalReadinessAsync()
    {
        if (!CanRunFiscalAction(Workspace.ActiveTab) || _fiscalActionBusy) return;
        var tab = Workspace.ActiveTab!;
        if (tab.EntityType is not (AccountingEntityType.FiscalYears or AccountingEntityType.FiscalPeriods)) return;
        _fiscalActionBusy = true;
        try
        {
            var result = tab.EntityType == AccountingEntityType.FiscalYears
                ? await AccountingService.GetFiscalYearCloseReadinessAsync(tab.EntityId!.Value)
                : await AccountingService.GetFiscalPeriodCloseReadinessAsync(tab.EntityId!.Value);
            await Dialog.ConfirmAsync("فحص جاهزية الإقفال", FiscalReadinessMessage(result),
                result?.CanClose == true ? AlertTone.Success : AlertTone.Warning,
                confirmText: "حسنًا", cancelText: "إغلاق");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
        finally { _fiscalActionBusy = false; }
    }

    private async Task ChangeActiveFiscalYearStatusAsync(FiscalYearStatus target)
    {
        if (!CanRunFiscalAction(Workspace.ActiveTab) || _fiscalActionBusy ||
            Workspace.ActiveTab is not { EntityType: AccountingEntityType.FiscalYears,
                Model: FiscalYearEditor.FormModel model, EntityId: Guid id } tab) return;
        if (target == FiscalYearStatus.Open && model.Status is not (FiscalYearStatus.Future or FiscalYearStatus.Closing)) return;
        if (target == FiscalYearStatus.Closing && model.Status != FiscalYearStatus.Open) return;
        if (target == FiscalYearStatus.Closed && model.Status != FiscalYearStatus.Closing) return;
        _fiscalActionBusy = true;
        try
        {
            if (target == FiscalYearStatus.Closed)
            {
                var readiness = await AccountingService.GetFiscalYearCloseReadinessAsync(id);
                if (readiness?.CanClose != true)
                {
                    Snackbar.Warning("تعذر الإقفال: " + FiscalReadinessMessage(readiness));
                    return;
                }
            }
            var actionText = target switch
            {
                FiscalYearStatus.Open => "فتح السنة المالية",
                FiscalYearStatus.Closing => "بدء إجراءات الإقفال",
                _ => "الإقفال النهائي للسنة"
            };
            if (!await Dialog.ConfirmAsync("تأكيد " + actionText,
                $"السنة: {model.Code} — {model.Name}\nالحالة الحالية: {AccountingArabicPresenter.GetFiscalYearStatusText(model.Status)}\nلن يغيّر هذا الإجراء بيانات السنة، وإنما ينتقل بحالتها المحاسبية. هل تؤكد؟",
                target == FiscalYearStatus.Closed ? AlertTone.Danger : AlertTone.Warning,
                confirmText: actionText, cancelText: "رجوع")) return;
            await AccountingService.SetFiscalYearStatusAsync(id, new SetFiscalYearStatusRequest(target, model.RowVersion));
            await LoadExistingRecordAsync(tab, id);
            await LoadEntityListAsync(AccountingEntityType.FiscalYears);
            Snackbar.Success("تم تحديث حالة السنة المالية.");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
        finally { _fiscalActionBusy = false; }
    }

    private async Task ChangeActiveFiscalPeriodStatusAsync(FiscalPeriodStatus target)
    {
        if (!CanRunFiscalAction(Workspace.ActiveTab) || _fiscalActionBusy ||
            Workspace.ActiveTab is not { EntityType: AccountingEntityType.FiscalPeriods,
                Model: FiscalPeriodEditor.FormModel model, EntityId: Guid id } tab) return;
        if (target == FiscalPeriodStatus.SoftClosed && model.Status != FiscalPeriodStatus.Open) return;
        if (target == FiscalPeriodStatus.Closed && model.Status != FiscalPeriodStatus.SoftClosed) return;
        _fiscalActionBusy = true;
        try
        {
            if (target == FiscalPeriodStatus.Closed)
            {
                var readiness = await AccountingService.GetFiscalPeriodCloseReadinessAsync(id);
                if (readiness?.CanClose != true)
                {
                    Snackbar.Warning("تعذر الإقفال: " + FiscalReadinessMessage(readiness));
                    return;
                }
            }
            var actionText = target == FiscalPeriodStatus.Closed ? "الإقفال النهائي" : "الإغلاق المبدئي";
            if (!await Dialog.ConfirmAsync("تأكيد " + actionText,
                $"الفترة: {model.PeriodNumber} — {model.Name}\nالسنة المرتبطة: {GetFiscalYearLookup(model.FiscalYearId)?.PrimaryText ?? "غير متاحة"}\nقد يؤثر الإقفال على العمليات والترحيل داخل الفترة، ولا يدعم النظام إعادة فتح الفترة المغلقة. هل تؤكد؟",
                target == FiscalPeriodStatus.Closed ? AlertTone.Danger : AlertTone.Warning,
                confirmText: actionText, cancelText: "رجوع")) return;
            await AccountingService.SetFiscalPeriodStatusAsync(id, new SetFiscalPeriodStatusRequest(target, model.RowVersion));
            await LoadExistingRecordAsync(tab, id);
            await LoadEntityListAsync(AccountingEntityType.FiscalPeriods);
            Snackbar.Success("تم تحديث حالة الفترة المالية.");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
        finally { _fiscalActionBusy = false; }
    }

    private async Task SaveJournalAsync(AccountingTabState tab, JournalEntryEditor.FormModel model)
    {
        if (!model.FiscalPeriodId.HasValue)
        {
            Snackbar.Warning("يجب اختيار الفترة المالية قبل حفظ القيد.");
            return;
        }
        if (string.IsNullOrWhiteSpace(model.Description))
        {
            Snackbar.Warning("البيان العام للقيد مطلوب.");
            return;
        }

        // Only truly empty placeholders may be ignored. A partially entered row must not disappear silently.
        var validLines = model.Lines.Where(x =>
            x.AccountId.HasValue || x.DebitAmount != 0 || x.CreditAmount != 0 ||
            x.TransactionCurrencyId.HasValue || x.CostCenterId.HasValue ||
            x.CustomerId.HasValue || x.SupplierId.HasValue || x.EmployeeId.HasValue ||
            !string.IsNullOrWhiteSpace(x.Description)).ToArray();
        for (var i = 0; i < validLines.Length; i++)
        {
            var line = validLines[i];
            if (!line.AccountId.HasValue || (line.DebitAmount <= 0 && line.CreditAmount <= 0))
            {
                Snackbar.Warning($"السطر {i + 1}: اختر حسابًا وأدخل مبلغ مدين أو دائن. لن يُستبعد السطر أثناء الحفظ.");
                return;
            }
            if (line.MissingExchangeRate)
            {
                Snackbar.Warning($"السطر {i + 1}: سعر الصرف غير متوفر. اختر سعرًا صحيحًا قبل حفظ القيد.");
                return;
            }
        }
        if (validLines.Length < 2)
        {
            Snackbar.Warning("القيد يحتاج سطرين صالحين على الأقل.");
            return;
        }
        if (validLines.Any(x => x.DebitAmount > 0 && x.CreditAmount > 0))
        {
            Snackbar.Warning("لا يمكن أن يكون السطر مديناً ودائناً في نفس الوقت.");
            return;
        }
        var totalDebit = validLines.Sum(x => x.BaseDebitAmount);
        var totalCredit = validLines.Sum(x => x.BaseCreditAmount);
        if (totalDebit != totalCredit)
        {
            Snackbar.Warning($"القيد غير متزن. المدين {totalDebit:N4} والدائن {totalCredit:N4}.");
            return;
        }

        for (var i = 0; i < validLines.Length; i++)
        {
            if (!await ValidateAccountSelectionAsync(
                    validLines[i].AccountId!.Value,
                    AccountingAccountEligibilityContext.ManualJournal,
                    $"سطر القيد {i + 1}"))
                return;
        }

        var lines = validLines.Select(x => new CreateJournalEntryLineRequest(
            x.AccountId!.Value,
            x.DebitAmount,
            x.CreditAmount,
            x.TransactionCurrencyId,
            x.ManualExchangeRate,
            ExchangeRateType.Accounting,
            NullIfBlank(x.Description),
            x.CustomerId,
            x.SupplierId,
            x.EmployeeId,
            x.CostCenterId,
            x.ProductVariantId,
            x.WarehouseId)).ToArray();

        JournalEntryDto? result;
        if (tab.IsNew)
        {
            result = await AccountingService.CreateJournalAsync(new CreateJournalEntryRequest(
                model.JournalType, model.PostingDate, model.DocumentDate, model.FiscalPeriodId.Value,
                model.Description.Trim(), model.SourceModule, model.SourceDocumentType, model.SourceDocumentId, lines, model.JournalNumber));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            result = await AccountingService.UpdateJournalAsync(tab.EntityId!.Value, new UpdateJournalEntryRequest(
                model.JournalType, model.PostingDate, model.DocumentDate, model.FiscalPeriodId.Value,
                model.Description.Trim(), model.SourceModule, model.SourceDocumentType, model.SourceDocumentId,
                lines, model.RowVersion));
        }

        await CompleteSaveAsync(tab, result?.Id, result?.JournalNumber, "تم حفظ القيد بنجاح.");
    }

    private async Task SavePostingProfileAsync(AccountingTabState tab, PostingProfileEditor.FormModel model)
    {
        model.CodeError = null;
        model.LinesError = null;
        foreach (var line in model.Lines)
        {
            line.RoleError = null;
            line.AccountError = null;
        }
        if (string.IsNullOrWhiteSpace(model.Code) || string.IsNullOrWhiteSpace(model.Name) ||
            string.IsNullOrWhiteSpace(model.Module) || string.IsNullOrWhiteSpace(model.DocumentType))
        {
            model.CodeError = string.IsNullOrWhiteSpace(model.Code) ? "الكود مطلوب" : null;
            Snackbar.Warning("الكود والاسم والوحدة ونوع المستند مطلوبة.");
            return;
        }
        if (!PostingProfileUiCatalog.IsKnownScope(model.Module, model.DocumentType))
        {
            Snackbar.Warning("نوع المستند غير مدعوم في ملفات الترحيل.");
            return;
        }
        // Server resolves the current account rules; no client-supplied account overrides.
        var lines = Array.Empty<CreatePostingProfileLineRequest>();

        PostingProfileDto? result;
        if (tab.IsNew)
        {
            // Creation never deactivates an existing profile. Activate explicitly afterward.
            result = await AccountingService.CreatePostingProfileAsync(new CreatePostingProfileRequest(
                model.Code.Trim(), model.Name.Trim(), model.Module.Trim(), model.DocumentType.Trim(), lines, false));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            result = await AccountingService.UpdatePostingProfileAsync(tab.EntityId!.Value, new UpdatePostingProfileRequest(
                model.Code.Trim(), model.Name.Trim(), model.Module.Trim(), model.DocumentType.Trim(), lines, model.IsActive, model.RowVersion));
        }
        await CompleteSaveAsync(tab, result?.Id, result is null ? null : $"{result.Code} - {result.Name}",
            "تم حفظ قواعد وبيانات ملف الترحيل. التفعيل إجراء مستقل.");
    }

    private async Task SaveCostCenterAsync(AccountingTabState tab, CostCenterEditor.FormModel model)
    {
        if (string.IsNullOrWhiteSpace(model.Code) || string.IsNullOrWhiteSpace(model.NameAr))
        {
            Snackbar.Warning("كود مركز التكلفة والاسم العربي مطلوبان.");
            return;
        }

        if (!tab.IsNew && model.ParentCostCenterId == tab.EntityId)
        {
            Snackbar.Warning("لا يمكن اختيار مركز التكلفة نفسه مركزًا أبًا.");
            return;
        }
        CostCenterDto? result;
        if (tab.IsNew)
        {
            result = await AccountingService.CreateCostCenterAsync(new CreateCostCenterRequest(
                model.Code.Trim(), model.NameAr.Trim(), NullIfBlank(model.NameEn), model.ParentCostCenterId, model.IsActive));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            result = await AccountingService.UpdateCostCenterAsync(tab.EntityId!.Value, new UpdateCostCenterRequest(
                model.Code.Trim(), model.NameAr.Trim(), NullIfBlank(model.NameEn), model.ParentCostCenterId, model.IsActive, model.RowVersion));
        }

        await CompleteSaveAsync(tab, result?.Id, result is null ? null : $"{result.Code} - {result.NameAr}", "تم حفظ مركز التكلفة بنجاح.");
    }

    private async Task SaveReceiptVoucherAsync(AccountingTabState tab, ReceiptVoucherEditor.FormModel model)
    {
        if (tab.IsNew && !UiVoucherSettlementLinesEditor.SingleParty(model.Lines)) { Snackbar.Warning("يجب أن يكون سند القبض لطرف واحد."); return; }
        if (!ValidateSettlementLines(model.Lines)) return;
        if (!await ValidateSettlementAccountEligibilityAsync(model.Lines)) return;

        var lines = model.Lines.Select(x =>
        {
            var paymentMethod = (PaymentMethod)(byte)x.PaymentMethod;
            var settlement = AccountingVoucherSettlementSelectionRules.Normalize(
                paymentMethod, x.CashAccountId, x.BankAccountId, x.SettlementAccountId);

            return new CreateReceiptVoucherLineRequest(
                (SettlementPartyType)(byte)x.PartyType, x.CustomerId, x.SupplierId, x.EmployeeId,
                NullIfBlank(x.PartyName), x.CounterpartyAccountId, paymentMethod,
                settlement.CashAccountId, settlement.BankAccountId, settlement.SettlementAccountId,
                x.CurrencyId!.Value, x.Amount, x.ManualExchangeRate, ExchangeRateType.Accounting,
                NullIfBlank(x.ReferenceNumber), x.ReferenceDate, NullIfBlank(x.ReferenceType), x.ReferenceId,
                NullIfBlank(x.Description));
        }).ToArray();

        ReceiptVoucherDto? result;
        if (tab.IsNew)
        {
            result = await AccountingService.CreateReceiptVoucherAsync(new CreateReceiptVoucherRequest(
                model.VoucherDate, NullIfBlank(model.Description), lines, model.VoucherNumber));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            result = await AccountingService.UpdateReceiptVoucherAsync(tab.EntityId!.Value, new UpdateReceiptVoucherRequest(
                model.VoucherDate, NullIfBlank(model.Description), lines, model.RowVersion));
        }

        await CompleteSaveAsync(tab, result?.Id, result?.VoucherNumber, "تم حفظ سند القبض بنجاح.");
    }

    private async Task SavePaymentVoucherAsync(AccountingTabState tab, PaymentVoucherEditor.FormModel model)
    {
        if (!ValidateSettlementLines(model.Lines)) return;
        if (!await ValidateSettlementAccountEligibilityAsync(model.Lines)) return;
        if (!await ValidatePaymentFundsAsync(model)) return;

        var lines = model.Lines.Select(x =>
        {
            var paymentMethod = (PaymentMethod)(byte)x.PaymentMethod;
            var settlement = AccountingVoucherSettlementSelectionRules.Normalize(
                paymentMethod, x.CashAccountId, x.BankAccountId, x.SettlementAccountId);

            return new CreatePaymentVoucherLineRequest(
                (SettlementPartyType)(byte)x.PartyType, x.CustomerId, x.SupplierId, x.EmployeeId,
                NullIfBlank(x.PartyName), x.CounterpartyAccountId, paymentMethod,
                settlement.CashAccountId, settlement.BankAccountId, settlement.SettlementAccountId,
                x.CurrencyId!.Value, x.Amount, x.ManualExchangeRate, ExchangeRateType.Accounting,
                NullIfBlank(x.ReferenceNumber), x.ReferenceDate, NullIfBlank(x.ReferenceType), x.ReferenceId,
                NullIfBlank(x.Description));
        }).ToArray();

        PaymentVoucherDto? result;
        if (tab.IsNew)
        {
            result = await AccountingService.CreatePaymentVoucherAsync(new CreatePaymentVoucherRequest(
                model.VoucherDate, NullIfBlank(model.Description), lines, model.VoucherNumber));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            result = await AccountingService.UpdatePaymentVoucherAsync(tab.EntityId!.Value, new UpdatePaymentVoucherRequest(
                model.VoucherDate, NullIfBlank(model.Description), lines, model.RowVersion));
        }

        await CompleteSaveAsync(tab, result?.Id, result?.VoucherNumber, "تم حفظ سند الصرف بنجاح.");
    }

    private async Task<bool> ValidatePaymentFundsAsync(PaymentVoucherEditor.FormModel model, bool forPosting = false)
    {
        if (await PaymentVoucherFundsPreview.RefreshAsync(VoucherFundsApi, model.Lines, model.VoucherDate, forPosting: forPosting)) return true;
        var index = model.Lines.FindIndex(x => !string.IsNullOrWhiteSpace(x.FundsError));
        if (index >= 0) return RejectVoucherLine(model.Lines[index], index + 1, model.Lines[index].FundsError!);
        Snackbar.Warning("تعذر التحقق من رصيد الصرف.");
        return false;
    }

    private bool ValidateSettlementLines(IReadOnlyList<UiVoucherSettlementLinesEditor.EditableSettlementLine> lines)
    {
        if (lines.Count == 0) { Snackbar.Warning("يجب إضافة سطر تسوية واحد على الأقل."); return false; }
        foreach (var candidate in lines) candidate.ValidationError = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i]; var number = i + 1;
            if (line.Amount <= 0 || line.Amount >= 1000000000000000m || !line.CurrencyId.HasValue) return RejectVoucherLine(line, number, "العملة ومبلغ صالح أكبر من صفر مطلوبان.");
            if (line.ManualRatePending) return RejectVoucherLine(line, number, "أدخل سعر صرف يدويًا صالحًا أو اختر السعر التلقائي.");
            if (line.EffectiveExchangeRate is not > 0) return RejectVoucherLine(line, number, "لا يتوفر سعر صرف صالح للعملة في تاريخ السند. اختر سعرًا معتمدًا.");
            var invalidParty =
                (line.PartyType == UiSettlementPartyKind.Customer && !line.CustomerId.HasValue) ||
                (line.PartyType == UiSettlementPartyKind.Supplier && !line.SupplierId.HasValue) ||
                (line.PartyType == UiSettlementPartyKind.Employee && !line.EmployeeId.HasValue) ||
                (line.PartyType == UiSettlementPartyKind.Other && (string.IsNullOrWhiteSpace(line.PartyName) || !line.CounterpartyAccountId.HasValue));
            if (invalidParty) return RejectVoucherLine(line, number, "أكمل بيانات الطرف والحساب المقابل.");
            var invalidSettlement =
                (line.PaymentMethod == UiPaymentMethodKind.Cash && !line.CashAccountId.HasValue) ||
                (line.PaymentMethod is UiPaymentMethodKind.BankTransfer or UiPaymentMethodKind.Cheque or UiPaymentMethodKind.Card && !line.BankAccountId.HasValue) ||
                (line.PaymentMethod == UiPaymentMethodKind.Other && !line.SettlementAccountId.HasValue);
            if (invalidSettlement) return RejectVoucherLine(line, number, "اختر الصندوق أو البنك أو حساب التسوية الموافق لطريقة الدفع.");
            if (line.PaymentMethod == UiPaymentMethodKind.Cheque && string.IsNullOrWhiteSpace(line.ReferenceNumber)) return RejectVoucherLine(line, number, "رقم الشيك مطلوب.");
        }
        return true;
    }

    private bool RejectVoucherLine(UiVoucherSettlementLinesEditor.EditableSettlementLine line, int number, string reason)
    {
        line.ValidationError = reason;
        Snackbar.Warning($"السطر {number}: {reason}");
        Workspace.NotifyStateChanged();
        return false;
    }

    private async Task<bool> ValidateSettlementAccountEligibilityAsync(
        IReadOnlyList<UiVoucherSettlementLinesEditor.EditableSettlementLine> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var label = $"السطر {i + 1}";

            // A saved draft or a party prefilled by another screen may bypass the lookup.
            Guid? partyAccountId = null;
            if (line.PartyType == UiSettlementPartyKind.Supplier && line.SupplierId is Guid supplierId)
            {
                var supplier = await AccountingService.GetSupplierByIdAsync(supplierId);
                if (supplier is null || !supplier.IsActive)
                    return RejectVoucherLine(line, i + 1, "المورد غير موجود أو غير نشط.");
                partyAccountId = supplier.AccountId;
            }
            else if (line.PartyType == UiSettlementPartyKind.Customer && line.CustomerId is Guid customerId)
            {
                var customer = await AccountingService.GetCustomerByIdAsync(customerId);
                if (customer is null || !customer.IsActive)
                    return RejectVoucherLine(line, i + 1, "العميل غير موجود أو غير نشط.");
                partyAccountId = customer.AccountId;
            }
            if (partyAccountId is Guid accountId)
            {
                var partyAccount = await AccountingService.GetAccountByIdAsync(accountId);
                if (partyAccount is null)
                    return RejectVoucherLine(line, i + 1, "الحساب المحاسبي المرتبط بالطرف غير موجود.");
                var eligibility = AccountingAccountEligibility.Evaluate(partyAccount, AccountingAccountEligibilityContext.AutomaticPosting);
                if (!eligibility.IsEligible)
                    return RejectVoucherLine(line, i + 1,
                        $"الحساب المحاسبي المرتبط بالطرف ({partyAccount.Code} - {partyAccount.NameAr}): {eligibility.Reason}");
            }

            if (line.PartyType == UiSettlementPartyKind.Other && line.CounterpartyAccountId.HasValue &&
                !await ValidateAccountSelectionAsync(
                    line.CounterpartyAccountId.Value,
                    AccountingAccountEligibilityContext.OtherCounterparty,
                    $"{label} - الحساب المقابل"))
                return false;

            switch (line.PaymentMethod)
            {
                case UiPaymentMethodKind.Cash when line.CashAccountId.HasValue:
                    if (!await ValidateCashAccountSelectionAsync(
                            line.CashAccountId.Value,
                            line.CurrencyId,
                            $"{label} - الصندوق"))
                        return RejectVoucherLine(line, i + 1, "الصندوق غير صالح للعملية أو لا يسمح نوع حركته بها.");
                    break;

                case UiPaymentMethodKind.BankTransfer or UiPaymentMethodKind.Cheque or UiPaymentMethodKind.Card
                    when line.BankAccountId.HasValue:
                    if (!await ValidateBankAccountSelectionAsync(
                            line.BankAccountId.Value,
                            line.CurrencyId,
                            $"{label} - الحساب البنكي"))
                        return false;
                    break;

                case UiPaymentMethodKind.Other when line.SettlementAccountId.HasValue:
                    if (!await ValidateAccountSelectionAsync(
                            line.SettlementAccountId.Value,
                            AccountingAccountEligibilityContext.OtherSettlement,
                            $"{label} - حساب التسوية"))
                        return false;
                    break;
            }
        }

        return true;
    }

    private async Task<bool> ValidateAccountSelectionAsync(
        Guid accountId,
        AccountingAccountEligibilityContext context,
        string fieldLabel)
    {
        var account = await AccountingService.GetAccountByIdAsync(accountId);
        if (account is null)
        {
            Snackbar.Warning($"{fieldLabel}: الحساب المحدد لم يعد موجوداً.");
            return false;
        }

        _accountDtos[account.Id] = account;
        _accountLookups[account.Id] = ToAccountLookup(account);

        var eligibility = AccountingAccountEligibility.Evaluate(account, context);
        if (eligibility.IsEligible)
            return true;

        Snackbar.Warning($"{fieldLabel}: الحساب {account.Code} - {account.NameAr} غير صالح لهذه العملية. {eligibility.Reason}");
        return false;
    }

    private async Task<bool> ValidateCashAccountSelectionAsync(
        Guid cashAccountId,
        Guid? requiredCurrencyId,
        string fieldLabel)
    {
        var cash = await AccountingService.GetCashAccountByIdAsync(cashAccountId);
        if (cash is null)
        {
            Snackbar.Warning($"{fieldLabel}: الصندوق المحدد لم يعد موجوداً.");
            return false;
        }

        var type = Workspace.ActiveTab?.EntityType;
        if ((type == AccountingEntityType.ReceiptVouchers && cash.MovementType == CashAccountMovementType.PaymentOnly) ||
            ((type == AccountingEntityType.PaymentVouchers || type == AccountingEntityType.Expenses) && cash.MovementType == CashAccountMovementType.ReceiptOnly))
        {
            Snackbar.Warning($"{fieldLabel}: نوع حركة الصندوق لا يسمح بهذه العملية.");
            return false;
        }
        var lookup = await BuildCashAccountLookupAsync(cash, requiredCurrencyId, CancellationToken.None);
        if (!lookup.Disabled)
        {
            _cashAccountLookups[cash.Id] = lookup;
            return true;
        }

        Snackbar.Warning($"{fieldLabel}: {lookup.SecondaryText ?? "الصندوق غير صالح لهذه العملية."}");
        return false;
    }

    private async Task<bool> ValidateBankAccountSelectionAsync(
        Guid bankAccountId,
        Guid? requiredCurrencyId,
        string fieldLabel)
    {
        var bank = await AccountingService.GetBankAccountByIdAsync(bankAccountId);
        if (bank is null)
        {
            Snackbar.Warning($"{fieldLabel}: الحساب البنكي المحدد لم يعد موجوداً.");
            return false;
        }

        var lookup = await BuildBankAccountLookupAsync(bank, requiredCurrencyId, CancellationToken.None);
        if (!lookup.Disabled)
        {
            _bankAccountLookups[bank.Id] = lookup;
            return true;
        }

        Snackbar.Warning($"{fieldLabel}: {lookup.SecondaryText ?? "الحساب البنكي غير صالح لهذه العملية."}");
        return false;
    }

    private async Task SavePaymentAllocationAsync(AccountingTabState tab, PaymentAllocationEditor.FormModel model)
    {
        if (!model.SourceLineId.HasValue || !model.TargetDocumentId.HasValue || model.AllocatedAmount <= 0)
        {
            Snackbar.Warning("سطر السداد والمستند الهدف ومبلغ التخصيص مطلوبة.");
            return;
        }

        PaymentAllocationDto? result;
        if (tab.IsNew)
        {
            result = await AccountingService.CreatePaymentAllocationAsync(new CreatePaymentAllocationRequest(
                model.PaymentSourceType == PaymentSourceType.ReceiptVoucher ? model.SourceLineId : null,
                model.PaymentSourceType == PaymentSourceType.PaymentVoucher ? model.SourceLineId : null,
                model.TargetDocumentType, model.TargetDocumentId.Value, model.AllocatedAmount));
        }
        else
        {
            if (!tab.EntityId.HasValue) throw new InvalidOperationException("معرف التخصيص غير متوفر.");
            result = await AccountingService.UpdatePaymentAllocationAsync(tab.EntityId.Value, new UpdatePaymentAllocationRequest(model.AllocatedAmount));
        }

        await CompleteSaveAsync(tab, result?.Id, result is null ? null : $"تخصيص {result.AllocatedAmount:N2} {result.CurrencyCodeSnapshot}", "تم حفظ تخصيص السداد بنجاح.");
    }

    private async Task SaveCashAccountAsync(AccountingTabState tab, CashAccountEditor.FormModel model)
    {
        model.ConfigurationError = null;
        foreach (var line in model.Currencies) line.Error = null;
        if (string.IsNullOrWhiteSpace(model.Name) || model.Currencies.Count == 0)
        {
            model.ConfigurationError = "أدخل اسم الصندوق وأضف عملة واحدة على الأقل.";
            return;
        }
        foreach (var line in model.Currencies)
        {
            if (!line.CurrencyId.HasValue || line.CurrencyId == Guid.Empty) line.Error = "حدد العملة. الحساب القديم غير محدد العملة يحتاج إلى مراجعة محاسبية.";
            else if (model.Currencies.Count(x => x.CurrencyId == line.CurrencyId) > 1) line.Error = "لا يمكن تكرار العملة داخل الصندوق.";
            else if (line.IsDefault && !line.IsActive) line.Error = "لا يمكن تعيين عملة غير نشطة كافتراضية.";
        }
        if (model.Currencies.Any(x => x.Error is not null)) return;
        if (tab.IsNew && model.Currencies.Count > 1 && !model.Currencies.Any(x => x.IsActive))
        { model.ConfigurationError = "يجب تفعيل عملة واحدة على الأقل عند إنشاء صندوق متعدد العملات."; return; }
        if (!tab.IsNew && model.Currencies.Any(x => !x.Id.HasValue) && !model.Currencies.Any(x => x.Id.HasValue && x.IsActive))
        { model.ConfigurationError = "فعّل إحدى العملات المحفوظة قبل إضافة عملة جديدة للصندوق."; return; }
        var current = await FetchAllCashAccountsAsync();
        var members = model.CashBoxId is Guid boxId ? current.Where(x => (x.CashBoxId ?? x.Id) == boxId).ToArray() : [];
        foreach (var line in model.Currencies)
        {
            if (line.IsActive && line.IsDefault && current.Any(x => x.CurrencyId == line.CurrencyId && x.IsActive && x.IsDefault && x.Id != line.Id))
                line.Error = "يوجد صندوق افتراضي نشط لهذه العملة بالفعل.";
            if (line.Id.HasValue && !members.Any(x => x.Id == line.Id && x.CurrencyId == line.CurrencyId && x.RowVersion == line.RowVersion))
                line.Error = "تغيرت بيانات هذه العملة. حدّث الصندوق قبل الحفظ.";
        }
        if (model.Currencies.Any(x => x.Error is not null)) return;
        if (!tab.IsNew && members.Length != model.Currencies.Count(x => x.Id.HasValue))
        { model.ConfigurationError = "تغيرت عملات الصندوق. حدّث البيانات."; return; }
        var settingsChanged = model.Currencies.Any(line => !line.Id.HasValue || members.Any(x => x.Id == line.Id &&
            (x.IsActive != line.IsActive || x.MovementType != line.MovementType || x.RequiresOpenShift != model.RequiresOpenShift)));
        if (!tab.IsNew && settingsChanged)
        {
            try
            {
                var active = await GetActiveCashShiftAccountIdsAsync(CancellationToken.None);
                if (members.Any(x => active.Contains(x.Id)))
                { model.ConfigurationError = "أغلق جميع الورديات النشطة قبل إضافة عملة أو تغيير نوع حركتها أو حالتها أو إعداد الوردية."; return; }
            }
            catch (ApiClientException ex) when (ex.StatusCode == 403) { /* The server still enforces the rule. */ }
        }
        try
        {
            Guid id;
            if (tab.IsNew)
            {
                id = await AccountingService.CreateCashBoxAsync(new CreateCashBoxRequest(model.Name.Trim(), model.RequiresOpenShift,
                    model.Currencies.Select(x => new CashBoxCurrencyRequest(x.CurrencyId!.Value, x.MovementType, x.IsDefault, x.IsActive)).ToArray(), model.Code));
            }
            else
            {
                id = model.CashBoxId ?? throw new InvalidOperationException("معرف الصندوق غير متاح.");
                await AccountingService.UpdateCashBoxAsync(id, new UpdateCashBoxRequest(model.Name.Trim(), model.RequiresOpenShift,
                    model.Currencies.Select(x => new UpdateCashBoxCurrencyRequest(x.Id, x.CurrencyId!.Value, x.MovementType, x.IsActive, x.IsDefault, x.RowVersion)).ToArray()));
            }
            await CompleteSaveAsync(tab, id, model.Name.Trim(), "تم حفظ الصندوق وجميع عملاته بنجاح.");
        }
        catch (ApiClientException ex)
        { model.ConfigurationError = ex.Error.Message; }
    }

    private async Task SaveBankAccountAsync(AccountingTabState tab, BankAccountEditor.FormModel model)
    {
        if (string.IsNullOrWhiteSpace(model.BankName) ||
            string.IsNullOrWhiteSpace(model.AccountName) || string.IsNullOrWhiteSpace(model.AccountNumber) || !model.CurrencyId.HasValue)
        {
            Snackbar.Warning("أكمل بيانات الحساب البنكي وحدد العملة.");
            return;
        }

        if (!string.IsNullOrWhiteSpace(model.IBAN) && !BankIban.IsValid(model.IBAN))
        {
            Snackbar.Warning("رقم IBAN غير صالح. تحقق من رمز البلد ورقمي التحقق وتنسيق الرقم.");
            return;
        }
        if (!tab.IsNew && tab.EntityId.HasValue)
        {
            var current = await AccountingService.GetBankAccountByIdAsync(tab.EntityId.Value);
            if (current is not null && current.CurrencyId != model.CurrencyId)
            {
                Snackbar.Warning("لا يمكن تغيير عملة حساب بنكي قائم من التعديل العادي.");
                return;
            }
        }

        BankAccountDto? result;
        if (tab.IsNew)
        {
            var settings = await AccountingService.GetAccountingSettingsAsync();
            if (settings?.BankParentAccountId is null)
            {
                Snackbar.Warning("يجب تحديد الحساب الرئيسي للبنوك في إعدادات المحاسبة أولاً.");
                return;
            }

            if (!await ValidateAccountSelectionAsync(
                    settings.BankParentAccountId.Value,
                    AccountingAccountEligibilityContext.AssetControlParent,
                    "الحساب الرئيسي للبنوك"))
            {
                return;
            }

            result = await AccountingService.CreateBankAccountAsync(new CreateBankAccountRequest(model.Code.Trim(), model.BankName.Trim(), model.AccountName.Trim(), model.AccountNumber.Trim(), NullIfBlank(model.IBAN), model.CurrencyId.Value, model.IsActive));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            result = await AccountingService.UpdateBankAccountAsync(tab.EntityId!.Value, new UpdateBankAccountRequest(model.BankName.Trim(), model.AccountName.Trim(), model.AccountNumber.Trim(), NullIfBlank(model.IBAN), model.CurrencyId.Value, model.IsActive, model.RowVersion));
        }
        await CompleteSaveAsync(tab, result?.Id, result is null ? null : $"{result.BankName} - {result.AccountName}", "تم حفظ الحساب البنكي بنجاح.");
    }

    private const string ActiveCashShiftError = "توجد وردية مفتوحة أو قيد الإغلاق لهذا الصندوق. أغلقها أولاً أو اختر صندوقاً آخر.";

    private async Task SaveCashShiftAsync(AccountingTabState tab, CashShiftEditor.FormModel model)
    {
        if (!tab.IsNew)
        {
            Snackbar.Warning("الوردية الموجودة تُدار من خلال إجراءات الإغلاق والاعتماد، ولا تُعدل كتحديث عام.");
            return;
        }

        model.CashAccountError = null;
        model.OpeningBalanceError = null;
        if (model.CashBoxId is not Guid boxId || model.CurrencyLines.Count == 0 || model.LoadingCurrencies)
        {
            model.CashAccountError = "اختر صندوقاً وحمّل جميع أرصدة عملاته قبل فتح الوردية.";
            return;
        }
        if (model.CurrencyLines.Any(x => !x.Book.HasValue || x.Actual is null or < 0 ||
            (x.Actual != x.Book && string.IsNullOrWhiteSpace(x.Reason))))
        {
            model.OpeningBalanceError = "أدخل الجرد الفعلي لكل عملة وسبب أي فرق عن الرصيد الدفتري.";
            return;
        }
        var allMembers = (await FetchAllCashAccountsAsync()).Where(x => x.CashBoxId == boxId).ToArray();
        var current = allMembers.Where(x=>x.IsActive).ToArray();
        var active = await GetActiveCashShiftAccountIdsAsync(CancellationToken.None);
        if (allMembers.Any(x => active.Contains(x.Id)) || !current.Select(x=>x.Id).ToHashSet().SetEquals(model.CurrencyLines.Select(x=>x.AccountId)))
        {
            model.CashAccountError = "تغيرت عملات الصندوق أو توجد وردية نشطة. حدّث بيانات الصندوق قبل المتابعة.";
            return;
        }
        foreach (var member in current)
            if (!await ValidateCashAccountSelectionAsync(member.Id, null, "الصندوق")) return;
        if (model.CashBoxId != boxId || model.LoadingCurrencies) return;
        var group = await AccountingService.OpenCashBoxShiftAsync(new(boxId, model.CurrencyLines.Select(x =>
            new CreateCashShiftRequest(x.AccountId, x.Actual!.Value, null, x.Reason, x.Book)).ToArray()));
        var rows = await AccountingService.GetCashBoxShiftsAsync(boxId);
        var result = rows?.Where(x => x.CashBoxShiftId == group).OrderBy(x => x.ShiftNumber).FirstOrDefault()
            ?? throw new InvalidOperationException("تم إرسال طلب الفتح ولكن تعذر تحميل الوردية؛ حدّث القائمة قبل إعادة المحاولة.");
        await CompleteSaveAsync(tab, result.Id, $"وردية {result.ShiftNumber}", "تم فتح الوردية لجميع العملات بنجاح.");
    }

    private async Task SaveExpenseAsync(AccountingTabState tab, ExpenseEditor.FormModel model)
    {
        if (!model.ExpenseTypeId.HasValue || !model.ExpenseAccountId.HasValue || model.Amount <= 0)
        {
            Snackbar.Warning("نوع المصروف والحساب والمبلغ مطلوبة.");
            return;
        }
        if (!ValidatePaymentAccount(model.PaymentMethod, model.CashAccountId, model.BankAccountId))
            return;
        if (!await ValidateAccountSelectionAsync(
                model.ExpenseAccountId.Value,
                AccountingAccountEligibilityContext.ExpenseAccount,
                "حساب المصروف"))
            return;
        if (model.PaymentMethod == PaymentMethod.Cash && model.CashAccountId.HasValue &&
            !await ValidateCashAccountSelectionAsync(model.CashAccountId.Value, null, "صندوق المصروف"))
            return;
        if (model.PaymentMethod != PaymentMethod.Cash && model.BankAccountId.HasValue &&
            !await ValidateBankAccountSelectionAsync(model.BankAccountId.Value, null, "الحساب البنكي للمصروف"))
            return;

        if (!model.CurrencyId.HasValue || !model.ExchangeRate.HasValue)
        {
            model.CurrencyError = "حدد حساب الدفع وحدّث عملة المصروف وسعر الصرف.";
            return;
        }
        ExpenseDto? result;
        if (tab.IsNew)
        {
            result = await AccountingService.CreateExpenseAsync(new CreateExpenseRequest(
                model.ExpenseDate, model.ExpenseTypeId.Value, model.ExpenseAccountId.Value,
                NullIfBlank(model.Beneficiary), model.Amount, model.PaymentMethod,
                model.CashAccountId, model.BankAccountId, NullIfBlank(model.Description), model.ExpenseNumber, model.CurrencyId, model.ExchangeRate));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            result = await AccountingService.UpdateExpenseAsync(tab.EntityId!.Value, new UpdateExpenseRequest(
                model.ExpenseDate, model.ExpenseTypeId.Value, model.ExpenseAccountId.Value,
                NullIfBlank(model.Beneficiary), model.Amount, model.PaymentMethod,
                model.CashAccountId, model.BankAccountId, NullIfBlank(model.Description), model.RowVersion, model.CurrencyId, model.ExchangeRate));
        }

        await CompleteSaveAsync(tab, result?.Id, result?.ExpenseNumber, "تم حفظ المصروف بنجاح.");
    }

    private async Task SaveExpenseTypeAsync(AccountingTabState tab, ExpenseTypeEditor.FormModel model)
    {
        if (string.IsNullOrWhiteSpace(model.Code) || string.IsNullOrWhiteSpace(model.NameAr))
        {
            Snackbar.Warning("كود نوع المصروف والاسم العربي مطلوبان.");
            return;
        }

        if (model.DefaultExpenseAccountId.HasValue &&
            !await ValidateAccountSelectionAsync(
                model.DefaultExpenseAccountId.Value,
                AccountingAccountEligibilityContext.ExpenseAccount,
                "الحساب الافتراضي للمصروف"))
            return;

        ExpenseTypeDto? result;
        if (tab.IsNew)
        {
            result = await AccountingService.CreateExpenseTypeAsync(new CreateExpenseTypeRequest(
                model.Code.Trim(), model.NameAr.Trim(), NullIfBlank(model.NameEn), model.DefaultExpenseAccountId, model.IsActive));
        }
        else
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            result = await AccountingService.UpdateExpenseTypeAsync(tab.EntityId!.Value, new UpdateExpenseTypeRequest(
                model.Code.Trim(), model.NameAr.Trim(), NullIfBlank(model.NameEn), model.DefaultExpenseAccountId, model.IsActive, model.RowVersion));
        }

        await CompleteSaveAsync(tab, result?.Id, result is null ? null : $"{result.Code} - {result.NameAr}", "تم حفظ نوع المصروف بنجاح.");
    }

    private bool ValidatePaymentAccount(PaymentMethod method, Guid? cashAccountId, Guid? bankAccountId)
    {
        if (method == PaymentMethod.Cash && !cashAccountId.HasValue)
        {
            Snackbar.Warning("اختر الصندوق عند استخدام الدفع النقدي.");
            return false;
        }
        if (method != PaymentMethod.Cash && !bankAccountId.HasValue)
        {
            Snackbar.Warning("اختر الحساب البنكي لطريقة الدفع المحددة.");
            return false;
        }
        return true;
    }

    private bool ValidateVoucherLines(decimal totalAmount, IEnumerable<decimal> amounts)
    {
        var lineAmounts = amounts.ToArray();
        if (lineAmounts.Length == 0)
        {
            Snackbar.Warning("أضف سطراً واحداً على الأقل إلى السند.");
            return false;
        }
        var linesTotal = lineAmounts.Sum();
        if (linesTotal != totalAmount)
        {
            Snackbar.Warning($"إجمالي أسطر السند ({linesTotal:N2}) يجب أن يساوي إجمالي السند ({totalAmount:N2}).");
            return false;
        }
        return true;
    }

    private static void EnsureEntityIdAndRowVersion(AccountingTabState tab, string rowVersion)
    {
        if (!tab.EntityId.HasValue)
            throw new InvalidOperationException("معرف السجل غير متوفر للتعديل.");
        if (string.IsNullOrWhiteSpace(rowVersion))
            throw new InvalidOperationException("بيانات التزامن RowVersion غير متوفرة. أعد تحميل السجل ثم حاول مرة أخرى.");
    }

    private async Task CompleteSaveAsync(AccountingTabState tab, Guid? id, string? title, string successMessage)
    {
        if (!id.HasValue)
            throw new InvalidOperationException("لم يُرجع الخادم السجل بعد الحفظ.");

        tab.CompleteSave(id.Value, string.IsNullOrWhiteSpace(title) ? GetEntityDisplayName(tab.EntityType) : title!,
            tab.Model!, SerializeModel(tab.Model));

        await LoadExistingRecordAsync(tab, id.Value);
        await RefreshListsForEntityAsync(tab.EntityType);
        Snackbar.Success(successMessage);
    }

    private async Task RefreshListsForEntityAsync(AccountingEntityType entityType)
    {
        if (entityType == AccountingEntityType.CostCenters)
            _allCostCenters = [];

        if (entityType == AccountingEntityType.PaymentAllocations &&
            Section is AccountingEntityType.ReceiptVouchers or AccountingEntityType.PaymentVouchers)
        {
            await LoadEntityListAsync(Section.Value);
        }
        else
        {
            await LoadEntityListAsync(entityType);
        }

        if (Section.HasValue &&
            (GetSectionEntityTypes(Section.Value).Contains(entityType) || entityType == AccountingEntityType.PaymentAllocations))
        {
            await InvokeAsync(StateHasChanged);
        }
    }

    private void MarkActiveDirty()
    {
        if (Workspace.ActiveTab is not { IsListTab: false, Model: not null } tab) return;
        tab.CheckDirty(SerializeModel(tab.Model));
        Workspace.NotifyStateChanged();
    }

    private async Task OnCashShiftModelChangedAsync()
    {
        MarkActiveDirty();
        if (Workspace.ActiveTab?.Model is not CashShiftEditor.FormModel { CashAccountId: Guid cashAccountId } ||
            !_cashAccountDtos.TryGetValue(cashAccountId, out var cashAccount) ||
            !cashAccount.CurrencyId.HasValue ||
            _currencyLookups.ContainsKey(cashAccount.CurrencyId.Value)) return;
        try
        {
            await EnsureCurrencyLookupAsync(cashAccount.CurrencyId);
            Workspace.NotifyStateChanged();
        }
        catch (ApiClientException)
        {
            // Currency lookup is supplemental for display; saving still validates on the server.
        }
    }


    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task ChangeJournalStatusAsync(JournalEntryStatus status)
    {
        if (Workspace.ActiveTab is not { EntityId: Guid id, Model: JournalEntryEditor.FormModel model } tab)
            return;

        if (tab.IsNew || tab.IsDirty || tab.IsEditMode || tab.IsSaving)
        {
            Snackbar.Warning("احفظ التعديلات أو ألغها قبل تغيير حالة القيد.");
            return;
        }

        if (status == JournalEntryStatus.Posted &&
            !await ValidateSelectedFiscalPeriodForPostingAsync(model.FiscalPeriodId, model.PostingDate))
        {
            return;
        }

        var action = status switch
        {
            JournalEntryStatus.PendingApproval => "إرسال للاعتماد",
            JournalEntryStatus.Approved => "اعتماد القيد",
            JournalEntryStatus.Posted => "ترحيل القيد",
            _ => "تغيير الحالة"
        };
        var confirmed = await Dialog.ConfirmAsync(
            action,
            $"القيد: {model.JournalNumber} — التاريخ: {model.PostingDate:yyyy/MM/dd}. " +
            $"المدين الأساسي: {model.Lines.Sum(x => x.BaseDebitAmount):N4}، " +
            $"الدائن الأساسي: {model.Lines.Sum(x => x.BaseCreditAmount):N4}. هل تريد المتابعة؟",
            AlertTone.Warning, action, "رجوع");
        if (!confirmed) return;

        try
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            var result = await AccountingService.SetJournalStatusAsync(id, new SetJournalEntryStatusRequest(status, model.RowVersion));
            if (result is null) throw new InvalidOperationException("لم يُرجع الخادم القيد المحدث.");
            await LoadExistingRecordAsync(tab, result.Id);
            if (status == JournalEntryStatus.Posted && result.Reversal?.OriginalJournalId is Guid originalId)
            {
                var originalTab = Workspace.Tabs.FirstOrDefault(t => t.EntityType == AccountingEntityType.Journals && t.EntityId == originalId && !t.IsDirty && !t.IsEditMode && !t.IsSaving);
                if (originalTab is not null) await LoadExistingRecordAsync(originalTab, originalId);
            }
            await RefreshListsForEntityAsync(AccountingEntityType.Journals);
            Snackbar.Success(status switch
            {
                JournalEntryStatus.PendingApproval => "تم إرسال القيد للاعتماد.",
                JournalEntryStatus.Approved => "تم اعتماد القيد.",
                JournalEntryStatus.Posted => "تم ترحيل القيد بنجاح.",
                _ => "تم تحديث حالة القيد."
            });
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
    }

    private async Task ReverseActiveJournalAsync()
    {
        if (Workspace.ActiveTab is not { EntityId: Guid id, Model: JournalEntryEditor.FormModel model } tab || !model.IsManualStandalone || model.Status != JournalEntryStatus.Posted || model.ReversedJournalId.HasValue) return;
        if (tab.IsDirty || tab.IsEditMode || tab.IsSaving)
        {
            Snackbar.Warning("احفظ التعديلات أو ألغها قبل عكس القيد.");
            return;
        }
        var result = await Dialog.ShowAsync<JournalReversalDialog>("عكس القيد", new Dictionary<string, object> { [nameof(JournalReversalDialog.OriginalDate)] = model.PostingDate.ToDateTime(TimeOnly.MinValue) });
        if (result.Cancelled || result.Value is not ReverseJournalEntryRequest request) return;

        try
        {
            var reversal = await AccountingService.ReverseJournalAsync(id, request) ?? throw new InvalidOperationException("لم يُرجع الخادم القيد العكسي.");
            await LoadExistingRecordAsync(tab, id);
            await LoadEntityListAsync(AccountingEntityType.Journals);
            var reversalTab = Workspace.OpenOrActivateEntityTab(AccountingEntityType.Journals, reversal.Id, reversal.JournalNumber);
            await LoadExistingRecordAsync(reversalTab, reversal.Id);
            Snackbar.Success("تم إنشاء القيد العكسي بنجاح.");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
    }

    private async Task PrintActiveVoucherAsync()
    {
        var tab = Workspace.ActiveTab;
        if (tab?.EntityId is not Guid documentId || tab.IsNew)
        {
            Snackbar.Warning("احفظ السند أولاً قبل الطباعة.");
            return;
        }

        if (tab.EntityType is not (AccountingEntityType.ReceiptVouchers or AccountingEntityType.PaymentVouchers))
            return;

        if (tab.IsDirty)
        {
            Snackbar.Warning("احفظ التعديلات قبل إرسال السند للطباعة.");
            return;
        }

        _isPrinting = true;
        Workspace.NotifyStateChanged();

        try
        {
            var queued = tab.EntityType == AccountingEntityType.ReceiptVouchers
                ? await PrintingService.PrintReceiptVoucherAsync(documentId)
                : await PrintingService.PrintPaymentVoucherAsync(documentId);

            if (queued is null)
            {
                Snackbar.Error("تعذر إرسال مهمة الطباعة إلى خدمة الطباعة.");
                return;
            }

            Snackbar.Success("تم إرسال السند إلى OAS Print للطباعة.");
        }
        catch (ApiClientException ex)
        {
            ShowAccountingError(ex.Error);
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            _isPrinting = false;
            Workspace.NotifyStateChanged();
        }
    }

    private async Task ChangeReceiptStatusAsync(ReceiptVoucherStatus status)
    {
        if (Workspace.ActiveTab is not { EntityId: Guid id, Model: ReceiptVoucherEditor.FormModel model } tab)
            return;

        if (!ValidateVoucherStatusAction(tab, model.RowVersion))
            return;

        if (!await ConfirmVoucherStatusActionAsync("سند القبض", status.ToString()))
            return;

        tab.IsSaving = true;
        Workspace.NotifyStateChanged();

        try
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            var result = await AccountingService.SetReceiptVoucherStatusAsync(
                id,
                new SetReceiptVoucherStatusRequest(status, model.RowVersion));

            if (result is null)
                throw new InvalidOperationException("لم يُرجع الخادم سند القبض المحدث.");

            await LoadExistingRecordAsync(tab, result.Id);
            await LoadEntityListAsync(AccountingEntityType.ReceiptVouchers);

            Snackbar.Success(status switch
            {
                ReceiptVoucherStatus.Approved => "تم اعتماد سند القبض بنجاح.",
                ReceiptVoucherStatus.Posted => "تم ترحيل سند القبض وإنشاء القيد المحاسبي بنجاح.",
                ReceiptVoucherStatus.Cancelled => "تم إلغاء سند القبض بنجاح.",
                _ => "تم تحديث سند القبض بنجاح."
            });
        }
        catch (ApiClientException ex)
        {
            ShowAccountingError(ex.Error);
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            tab.IsSaving = false;
            Workspace.NotifyStateChanged();
        }
    }

    private async Task ChangePaymentStatusAsync(PaymentVoucherStatus status)
    {
        if (Workspace.ActiveTab is not { EntityId: Guid id, Model: PaymentVoucherEditor.FormModel model } tab)
            return;

        if (!ValidateVoucherStatusAction(tab, model.RowVersion))
            return;

        if (status is PaymentVoucherStatus.Approved or PaymentVoucherStatus.Posted)
        {
            // Legacy headers are validated on the server: their per-line form has no settlement ids.
            if (model.BaseCurrencyId.HasValue && !await ValidatePaymentFundsAsync(model, status == PaymentVoucherStatus.Posted)) return;
        }

        if (!await ConfirmVoucherStatusActionAsync("سند الصرف", status.ToString()))
            return;

        tab.IsSaving = true;
        Workspace.NotifyStateChanged();

        try
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            var result = await AccountingService.SetPaymentVoucherStatusAsync(
                id,
                new SetPaymentVoucherStatusRequest(status, model.RowVersion));

            if (result is null)
                throw new InvalidOperationException("لم يُرجع الخادم سند الصرف المحدث.");

            await LoadExistingRecordAsync(tab, result.Id);
            await LoadEntityListAsync(AccountingEntityType.PaymentVouchers);

            Snackbar.Success(status switch
            {
                PaymentVoucherStatus.Approved => "تم اعتماد سند الصرف بنجاح.",
                PaymentVoucherStatus.Posted => "تم ترحيل سند الصرف وإنشاء القيد المحاسبي بنجاح.",
                PaymentVoucherStatus.Cancelled => "تم إلغاء سند الصرف بنجاح.",
                _ => "تم تحديث سند الصرف بنجاح."
            });
        }
        catch (ApiClientException ex)
        {
            ShowAccountingError(ex.Error);
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            tab.IsSaving = false;
            Workspace.NotifyStateChanged();
        }
    }

    private bool ValidateVoucherStatusAction(AccountingTabState tab, string rowVersion)
    {
        if (tab.IsNew || !tab.EntityId.HasValue || string.IsNullOrWhiteSpace(rowVersion))
        {
            Snackbar.Warning("يجب حفظ السند أولاً قبل تنفيذ هذا الإجراء.");
            return false;
        }

        if (tab.IsDirty || tab.IsEditMode)
        {
            Snackbar.Warning("احفظ التعديلات قبل تنفيذ هذا الإجراء.");
            return false;
        }

        return true;
    }

    private string VoucherActionReviewText()
    {
        string number;
        DateOnly date;
        IReadOnlyList<UiVoucherSettlementLinesEditor.EditableSettlementLine> lines;
        decimal? baseAmount;
        string? baseCurrency;

        switch (Workspace.ActiveTab?.Model)
        {
            case ReceiptVoucherEditor.FormModel receipt:
                number = receipt.VoucherNumber;
                date = receipt.VoucherDate;
                lines = receipt.Lines;
                baseAmount = receipt.BaseTotalAmount;
                baseCurrency = receipt.BaseCurrencyCode;
                break;
            case PaymentVoucherEditor.FormModel payment:
                number = payment.VoucherNumber;
                date = payment.VoucherDate;
                lines = payment.Lines;
                baseAmount = payment.BaseTotalAmount;
                baseCurrency = payment.BaseCurrencyCode;
                break;
            default:
                return string.Empty;
        }

        var amounts = lines.GroupBy(x => x.CurrencyCodeSnapshot ?? "عملة غير محددة")
            .Select(g => $"{g.Sum(x => x.Amount):N2} {g.Key}");
        var baseTotal = baseAmount.HasValue ? $"{baseAmount.Value:N2} {baseCurrency}" : "غير متاح";
        return $"رقم السند: {number}\nالتاريخ: {date:yyyy-MM-dd}\nالأسطر: {lines.Count}\nالإجماليات: {string.Join("، ", amounts)}\nالإجمالي الأساسي المحفوظ: {baseTotal}\n";
    }

    private async Task<bool> ConfirmVoucherStatusActionAsync(string voucherName, string status)
    {
        if (string.Equals(status, nameof(ReceiptVoucherStatus.Posted), StringComparison.Ordinal))
        {
            var voucherDate = Workspace.ActiveTab?.Model switch
            {
                ReceiptVoucherEditor.FormModel receipt => receipt.VoucherDate,
                PaymentVoucherEditor.FormModel payment => payment.VoucherDate,
                _ => (DateOnly?)null
            };

            if (!voucherDate.HasValue)
            {
                Snackbar.Warning("تعذر تحديد تاريخ السند قبل الترحيل.");
                return false;
            }

            // فحص متوقع في الواجهة قبل استدعاء الترحيل.
            // يبقى تحقق الـBackend موجوداً كحماية نهائية ضد التزامن أو الطلبات الخارجية.
            if (!await ValidateFiscalPeriodForPostingAsync(voucherDate.Value))
                return false;

            return await Dialog.ConfirmAsync(
                "تأكيد ترحيل السند",
                $"{VoucherActionReviewText()}\nسيتم إنشاء قيد محاسبي رسمي، وبعد الترحيل لن يمكن تعديل السند مباشرة.\nهل تريد المتابعة؟",
                AlertTone.Warning,
                confirmText: "ترحيل",
                cancelText: "رجوع");
        }

        if (string.Equals(status, nameof(ReceiptVoucherStatus.Cancelled), StringComparison.Ordinal))
        {
            return await Dialog.ConfirmAsync(
                "تأكيد إلغاء السند",
                $"{VoucherActionReviewText()}\nسيتم إلغاء {voucherName} ولن يكون قابلاً للاعتماد أو الترحيل بعد ذلك. هل تريد المتابعة؟",
                AlertTone.Danger,
                confirmText: "إلغاء السند",
                cancelText: "رجوع");
        }

        return true;
    }

    private async Task<bool> ValidateFiscalPeriodForPostingAsync(DateOnly postingDate)
    {
        try
        {
            var matches = new List<FiscalPeriodDto>();
            var pageNumber = 1;

            while (true)
            {
                var page = await AccountingService.GetFiscalPeriodsPageAsync(
                    new PageRequest
                    {
                        PageNumber = pageNumber,
                        PageSize = PageRequest.MaximumPageSize,
                        SortBy = "StartDate",
                        SortDirection = SortDirection.Ascending
                    });

                matches.AddRange(page.Items.Where(x =>
                    x.StartDate <= postingDate &&
                    x.EndDate >= postingDate));

                if (matches.Count > 1 || !page.HasNextPage)
                    break;

                pageNumber++;
            }

            if (matches.Count == 0)
            {
                Snackbar.Warning(
                    $"لا توجد فترة مالية تغطي تاريخ السند {postingDate:yyyy-MM-dd}. أنشئ الفترة المالية المناسبة أو غيّر تاريخ السند قبل الترحيل.");
                return false;
            }

            if (matches.Count > 1)
            {
                Snackbar.Warning(
                    $"يوجد أكثر من فترة مالية تغطي تاريخ السند {postingDate:yyyy-MM-dd}. راجع إعداد الفترات المالية قبل الترحيل.");
                return false;
            }

            var period = matches[0];

            if (period.Status == FiscalPeriodStatus.Closed || period.AccountingLocked)
            {
                Snackbar.Warning(
                    $"الفترة المالية «{period.Name}» لا تسمح بالترحيل المحاسبي. افتح الفترة أو أزل قفل المحاسبة أولاً.");
                return false;
            }

            return true;
        }
        catch (ApiClientException ex)
        {
            ShowAccountingError(ex.Error);
            return false;
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
            return false;
        }
    }

    private async Task<bool> ValidateSelectedFiscalPeriodForPostingAsync(
        Guid? fiscalPeriodId,
        DateOnly postingDate)
    {
        if (!fiscalPeriodId.HasValue)
        {
            Snackbar.Warning("يجب اختيار الفترة المالية قبل ترحيل القيد.");
            return false;
        }

        try
        {
            var period = await AccountingService.GetFiscalPeriodByIdAsync(fiscalPeriodId.Value);

            if (period is null)
            {
                Snackbar.Warning("الفترة المالية المحددة لم تعد موجودة. اختر فترة مالية صحيحة قبل الترحيل.");
                return false;
            }

            if (postingDate < period.StartDate || postingDate > period.EndDate)
            {
                Snackbar.Warning(
                    $"تاريخ الترحيل {postingDate:yyyy-MM-dd} لا يقع داخل الفترة المالية «{period.Name}».");
                return false;
            }

            if (period.Status == FiscalPeriodStatus.Closed || period.AccountingLocked)
            {
                Snackbar.Warning(
                    $"الفترة المالية «{period.Name}» لا تسمح بالترحيل المحاسبي. افتح الفترة أو أزل قفل المحاسبة أولاً.");
                return false;
            }

            return true;
        }
        catch (ApiClientException ex)
        {
            ShowAccountingError(ex.Error);
            return false;
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
            return false;
        }
    }

    private async Task<string?> ResolveJournalNumberAsync(Guid? journalId)
    {
        if (!journalId.HasValue)
            return null;

        try
        {
            return (await AccountingService.GetJournalByIdAsync(journalId.Value))?.JournalNumber;
        }
        catch
        {
            // المرجع للعرض فقط؛ لا نمنع فتح القيد إذا تعذر تحميل الرقم.
            return null;
        }
    }

    private async Task<string?> ResolveSourceDocumentCodeAsync(
        string? sourceDocumentType,
        Guid? sourceDocumentId)
    {
        if (!sourceDocumentId.HasValue || string.IsNullOrWhiteSpace(sourceDocumentType))
            return null;

        try
        {
            return sourceDocumentType.Trim() switch
            {
                "Expense" =>
                    (await AccountingService.GetExpenseByIdAsync(sourceDocumentId.Value))?.ExpenseNumber,

                "ReceiptVoucher" or "ReceiptVoucherReversal" =>
                    (await AccountingService.GetReceiptVoucherByIdAsync(sourceDocumentId.Value))?.VoucherNumber,

                "PaymentVoucher" or "PaymentVoucherReversal" =>
                    (await AccountingService.GetPaymentVoucherByIdAsync(sourceDocumentId.Value))?.VoucherNumber,

                "JournalEntryReversal" =>
                    (await AccountingService.GetJournalByIdAsync(sourceDocumentId.Value))?.JournalNumber,

                _ => null
            };
        }
        catch (ApiClientException)
        {
            // المرجع للعرض فقط؛ فشل تحميله لا يمنع فتح القيد.
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task ViewGeneratedJournalAsync()
    {
        Guid? journalId = Workspace.ActiveTab?.Model switch
        {
            ReceiptVoucherEditor.FormModel m when m.Status == ReceiptVoucherStatus.Posted => m.JournalEntryId,
            PaymentVoucherEditor.FormModel m when m.Status == PaymentVoucherStatus.Posted => m.JournalEntryId,
            _ => null
        };

        if (!journalId.HasValue)
        {
            Snackbar.Warning("لا يوجد قيد محاسبي مرتبط بهذا السند.");
            return;
        }

        await OpenRecordInTab(AccountingEntityType.Journals, journalId.Value, "القيد المحاسبي");
    }

    private async Task ChangeExpenseStatusAsync(ExpenseStatus status)
    {
        if (Workspace.ActiveTab is not { EntityId: Guid id, Model: ExpenseEditor.FormModel model } tab) return;

        if (status == ExpenseStatus.Posted &&
            !await ValidateFiscalPeriodForPostingAsync(model.ExpenseDate))
        {
            return;
        }

        try
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            var result = await AccountingService.SetExpenseStatusAsync(id, new SetExpenseStatusRequest(status, model.RowVersion));
            if (result is null) throw new InvalidOperationException("لم يُرجع الخادم المصروف المحدث.");
            await LoadExistingRecordAsync(tab, result.Id);
            await LoadEntityListAsync(AccountingEntityType.Expenses);
            Snackbar.Success(status == ExpenseStatus.Posted ? "تم ترحيل المصروف وربطه بالقيد المحاسبي." : "تم اعتماد المصروف.");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
    }

    private async Task CloseActiveCashShiftAsync()
    {
        if (Workspace.ActiveTab is not { EntityId: Guid id, Model: CashShiftEditor.FormModel model } tab) return;
        if (model.CashBoxShiftId is Guid groupId)
        {
            if (model.CurrencyLines.Count == 0 || model.CurrencyLines.Any(x => x.Shift is null || x.Actual is null or < 0))
            { Snackbar.Warning("أدخل الجرد الفعلي لكل عملة قبل إغلاق الوردية."); return; }
            if (!await Dialog.ConfirmAsync("إغلاق الوردية", "سيتم إغلاق جميع العملات وتثبيت فروق الجرد بصورة مستقلة. هل تريد المتابعة؟", AlertTone.Warning, "إغلاق الوردية", "إلغاء")) return;
            try
            {
                if (!await AccountingService.CloseCashBoxShiftAsync(groupId, new(model.CurrencyLines.Select(x => new CashBoxShiftCloseLine(x.Shift!.Id, x.Actual, x.Shift.RowVersion)).ToArray())))
                    throw new InvalidOperationException("تعذر إغلاق الوردية.");
                await LoadExistingRecordAsync(tab, id);
                await LoadEntityListAsync(AccountingEntityType.CashShifts);
                Snackbar.Success("تم إغلاق جميع عملات الوردية.");
            }
            catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
            catch (Exception) { ApiFeedback.ShowUnexpected(); }
            return;
        }
        if (!model.ActualClosingBalance.HasValue)
        {
            Snackbar.Warning("أدخل قيمة الجرد الفعلي قبل إغلاق الوردية.");
            return;
        }

        var confirmed = await Dialog.ConfirmAsync(
            "إغلاق الوردية",
            $"الجرد الفعلي: {FormatShiftAmount(model.CashAccountId, model.ActualClosingBalance.Value)}. سيُحتسب الرصيد المتوقع من القيود المرحلة في وقت الوردية. تأكد من الجرد الفعلي قبل المتابعة.",
            AlertTone.Warning,
            "إغلاق الوردية",
            "إلغاء");
        if (!confirmed) return;

        try
        {
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            var result = await AccountingService.CloseCashShiftAsync(id,
                new SetCashShiftClosingRequest(model.ActualClosingBalance.Value, model.RowVersion));
            if (result is null) throw new InvalidOperationException("لم يُرجع الخادم الوردية المحدثة.");
            await LoadExistingRecordAsync(tab, result.Id);
            await LoadEntityListAsync(AccountingEntityType.CashShifts);
            Snackbar.Success("تم إغلاق الوردية وتثبيت نتيجة الجرد.");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
    }

    private async Task ApproveActiveCashShiftAsync()
    {
        if (Workspace.ActiveTab is not { EntityId: Guid id, Model: CashShiftEditor.FormModel model } tab) return;
        var confirmed = await Dialog.ConfirmAsync(
            "مراجعة اعتماد الوردية",
            "راجع الحركات النقدية والجرد الفعلي، خصوصًا الورديات القديمة. الاعتماد يثبت حالة الوردية ولا ينشئ تسوية محاسبية. هل تريد المتابعة؟",
            AlertTone.Warning,
            "اعتماد بعد المراجعة",
            "إلغاء");
        if (!confirmed) return;
        try
        {
            if (model.CashBoxShiftId is Guid groupId)
            {
                if (model.CurrencyLines.Count == 0 || model.CurrencyLines.Any(x => x.Shift?.Status != CashShiftStatus.Closed))
                { Snackbar.Warning("يجب إغلاق جميع عملات الوردية قبل الاعتماد."); return; }
                if (!await AccountingService.ApproveCashBoxShiftAsync(groupId, new(model.CurrencyLines.Select(x => new CashBoxShiftVersion(x.Shift!.Id, x.Shift.RowVersion)).ToArray())))
                    throw new InvalidOperationException("تعذر اعتماد الوردية.");
                await LoadExistingRecordAsync(tab, id);
                await LoadEntityListAsync(AccountingEntityType.CashShifts);
                Snackbar.Success("تم اعتماد جميع عملات الوردية.");
                return;
            }
            EnsureEntityIdAndRowVersion(tab, model.RowVersion);
            var result = await AccountingService.ApproveCashShiftAsync(id, model.RowVersion);
            if (result is null) throw new InvalidOperationException("لم يُرجع الخادم الوردية المحدثة.");
            await LoadExistingRecordAsync(tab, result.Id);
            await LoadEntityListAsync(AccountingEntityType.CashShifts);
            Snackbar.Success("تم اعتماد حالة الوردية بعد المراجعة اليدوية.");
        }
        catch (ApiClientException ex) { ShowAccountingError(ex.Error); }
        catch (Exception) { ApiFeedback.ShowUnexpected(); }
    }

    // Lookup providers. All accounting-owned lookups query the API; no UI mock data is generated.
    private Task<IReadOnlyList<UiLookupItem>> SearchAccountsAsync(string text, CancellationToken cancellationToken) =>
        SearchAccountsAsync(text, AccountingAccountEligibilityContext.DisplayOnly, cancellationToken);

    private Task<IReadOnlyList<UiLookupItem>> SearchManualJournalAccountsAsync(string text, CancellationToken cancellationToken) =>
        SearchAccountsAsync(text, AccountingAccountEligibilityContext.ManualJournal, cancellationToken);

    private Task<IReadOnlyList<UiLookupItem>> SearchPostingProfileAccountsAsync(string text, CancellationToken cancellationToken) =>
        SearchAccountsAsync(text, AccountingAccountEligibilityContext.PostingProfile, cancellationToken);

    private Task<IReadOnlyList<UiLookupItem>> SearchExpenseAccountsAsync(string text, CancellationToken cancellationToken) =>
        SearchAccountsAsync(text, AccountingAccountEligibilityContext.ExpenseAccount, cancellationToken);

    private Task<IReadOnlyList<UiLookupItem>> SearchOtherCounterpartyAccountsAsync(string text, CancellationToken cancellationToken) =>
        SearchAccountsAsync(text, AccountingAccountEligibilityContext.OtherCounterparty, cancellationToken);

    private Task<IReadOnlyList<UiLookupItem>> SearchOtherSettlementAccountsAsync(string text, CancellationToken cancellationToken) =>
        SearchAccountsAsync(text, AccountingAccountEligibilityContext.OtherSettlement, cancellationToken);

    private async Task<IReadOnlyList<UiLookupItem>> SearchAccountsAsync(
        string text,
        AccountingAccountEligibilityContext context,
        CancellationToken cancellationToken)
    {
        var normalizedSearch = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        var accounts = new List<AccountDto>();
        var pageNumber = 1;

        while (true)
        {
            var page = await AccountingService.GetAccountsPageAsync(
                new PageRequest
                {
                    PageNumber = pageNumber,
                    PageSize = PageRequest.MaximumPageSize,
                    Search = normalizedSearch,
                    SortBy = "Code",
                    SortDirection = SortDirection.Ascending
                },
                cancellationToken);

            accounts.AddRange(page.Items);

            // Empty lookup queries intentionally stop at one maximum-sized page.
            // Once the user types, all server-side matches are paged so no valid match
            // is hidden merely because it is beyond PageRequest.MaximumPageSize.
            if (normalizedSearch is null || !page.HasNextPage)
                break;

            pageNumber++;
        }

        RememberAccountLookups(accounts);
        return accounts
            .Select(x => AccountingLookupEligibility.ToAccountLookup(x, context))
            .ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchCostCentersAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.GetCostCentersPageAsync(new PageRequest { PageNumber = 1, PageSize = PageRequest.MaximumPageSize, Search = text }, cancellationToken);
        RememberCostCenterLookups(result.Items);
        return result.Items.Select(ToCostCenterLookup).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchFiscalYearsAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.GetFiscalYearsPageAsync(new PageRequest { PageNumber = 1, PageSize = PageRequest.MaximumPageSize, Search = text }, cancellationToken);
        RememberFiscalYearLookups(result.Items);
        return result.Items.Select(ToFiscalYearLookup).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchFiscalPeriodsAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.GetFiscalPeriodsPageAsync(new PageRequest { PageNumber = 1, PageSize = PageRequest.MaximumPageSize, Search = text }, cancellationToken);
        RememberFiscalPeriodLookups(result.Items);
        return result.Items.Select(ToFiscalPeriodLookup).ToArray();
    }

    private async Task<HashSet<Guid>> GetActiveCashShiftAccountIdsAsync(CancellationToken cancellationToken)
    {
        var ids = new HashSet<Guid>();
        // Use the existing paged API, not the currently displayed (possibly filtered) list.
        // ShiftNumber is unique, so paging has a deterministic ordering.
        foreach (var status in new[] { "open", "closing" })
        {
            for (var pageNumber = 1; ; pageNumber++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = await AccountingService.GetCashShiftsPageAsync(new PageRequest
                {
                    PageNumber = pageNumber,
                    PageSize = PageRequest.MaximumPageSize,
                    Status = status,
                    SortBy = "ShiftNumber"
                }, cancellationToken);
                foreach (var shift in page.Items)
                    if (shift.Status is CashShiftStatus.Open or CashShiftStatus.Closing)
                        ids.Add(shift.CashAccountId);
                if (!page.HasNextPage) break;
            }
        }
        return ids;
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchAvailableCashShiftAccountsAsync(
        string text, CancellationToken cancellationToken)
    {
        try
        {
            var busy = await GetActiveCashShiftAccountIdsAsync(cancellationToken);
            var allCash = await FetchAllCashAccountsAsync();
            var available = new List<UiLookupItem>();
            foreach (var group in allCash.Where(x=>x.CashBoxId.HasValue).GroupBy(x=>x.CashBoxId!.Value))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var members = group.Where(x=>x.IsActive).ToArray();
                if (members.Length == 0 || members.Any(x=>!x.CurrencyId.HasValue) || group.Any(x=>busy.Contains(x.Id))) continue;
                var root = members[0];
                var name = root.CashBoxName ?? root.Name;
                var code = root.CashBoxCode ?? root.Code;
                if (!string.IsNullOrWhiteSpace(text) && !name.Contains(text, StringComparison.OrdinalIgnoreCase) && !code.Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
                available.Add(new UiLookupItem(group.Key.ToString("D"), name, $"{code} · {members.Length} عملة", "fa-solid fa-vault"));
            }
            return available.OrderBy(x=>x.PrimaryText).ToArray();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            Snackbar.Warning("تعذر التحقق من الصناديق المتاحة. أعد فتح القائمة أو حاول البحث مرة أخرى.");
            return Array.Empty<UiLookupItem>();
        }
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchCashAccountsAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.GetCashAccountsPageAsync(
            new PageRequest { PageNumber = 1, PageSize = PageRequest.MaximumPageSize, Search = text, Status = "active", CashReceipt = false },
            cancellationToken);

        var lookups = await Task.WhenAll(result.Items.Select(x => BuildCashAccountLookupAsync(x, null, cancellationToken)));
        for (var i = 0; i < result.Items.Count; i++)
        {
            _cashAccountDtos[result.Items[i].Id] = result.Items[i];
            _cashAccountLookups[result.Items[i].Id] = lookups[i];
        }
        return lookups;
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchBankAccountsAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.GetBankAccountsPageAsync(
            new PageRequest { PageNumber = 1, PageSize = PageRequest.MaximumPageSize, Search = text },
            cancellationToken);

        var lookups = await Task.WhenAll(result.Items.Select(x => BuildBankAccountLookupAsync(x, null, cancellationToken)));
        for (var i = 0; i < result.Items.Count; i++)
            _bankAccountLookups[result.Items[i].Id] = lookups[i];
        return lookups;
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchPaymentCashAccountsAsync(string text, CancellationToken cancellationToken)
    {
        var items = await SearchCashAccountsAsync(text, cancellationToken);
        return items.Where(x => Guid.TryParse(x.Value, out var id) && _cashAccountDtos.TryGetValue(id, out var cash) &&
            cash.IsActive && cash.MovementType != CashAccountMovementType.ReceiptOnly).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchCashAccountsByCurrencyAsync(
        Guid? currencyId,
        string text,
        CancellationToken cancellationToken)
    {
        if (!currencyId.HasValue)
            return Array.Empty<UiLookupItem>();

        var result = await AccountingService.GetCashAccountsPageAsync(
            new PageRequest
            {
                PageNumber = 1,
                PageSize = PageRequest.MaximumPageSize,
                Search = text,
                Status = "active", CashCurrencyId = currencyId,
                CashReceipt = Workspace.ActiveTab?.EntityType == AccountingEntityType.ReceiptVouchers
            },
            cancellationToken);

        foreach (var cash in result.Items) _cashAccountDtos[cash.Id] = cash;
        return await Task.WhenAll(
            result.Items.Where(x => x.IsActive && x.CurrencyId == currencyId &&
                (Workspace.ActiveTab?.EntityType == AccountingEntityType.ReceiptVouchers
                    ? x.MovementType != CashAccountMovementType.PaymentOnly
                    : x.MovementType != CashAccountMovementType.ReceiptOnly))
                .Select(x => BuildCashAccountLookupAsync(x, currencyId, cancellationToken)));
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchBankAccountsByCurrencyAsync(
        Guid? currencyId,
        string text,
        CancellationToken cancellationToken)
    {
        if (!currencyId.HasValue)
            return Array.Empty<UiLookupItem>();

        var result = await AccountingService.GetBankAccountsPageAsync(
            new PageRequest
            {
                PageNumber = 1,
                PageSize = PageRequest.MaximumPageSize,
                Search = text
            },
            cancellationToken);

        return await Task.WhenAll(
            result.Items.Select(x => BuildBankAccountLookupAsync(x, currencyId, cancellationToken)));
    }

    private async Task<AccountDto?> GetAccountDtoAsync(Guid id, CancellationToken cancellationToken)
    {
        if (_accountDtos.TryGetValue(id, out var cached))
            return cached;

        /*
         * This is a secondary lookup used while composing cash/bank lookup
         * rows. It must not be aborted merely because the user typed another
         * character in the parent lookup. UiLookup now protects all searches
         * globally, and this extra guard also keeps this N+1 enrichment safe
         * if the method is called from another cancellable flow later.
         */
        var account = await AccountingService.GetAccountByIdAsync(
            id,
            CancellationToken.None);

        if (account is not null)
        {
            _accountDtos[id] = account;
            _accountLookups[id] = ToAccountLookup(account);
        }

        return account;
    }

    private async Task<UiLookupItem> BuildCashAccountLookupAsync(
        CashAccountDto cash,
        Guid? requiredCurrencyId,
        CancellationToken cancellationToken)
    {
        var account = await GetAccountDtoAsync(cash.AccountId, cancellationToken);
        return AccountingLookupEligibility.ToCashAccountLookup(cash, account, requiredCurrencyId);
    }

    private async Task<UiLookupItem> BuildBankAccountLookupAsync(
        BankAccountDto bank,
        Guid? requiredCurrencyId,
        CancellationToken cancellationToken)
    {
        var account = await GetAccountDtoAsync(bank.AccountId, cancellationToken);
        return AccountingLookupEligibility.ToBankAccountLookup(bank, account, requiredCurrencyId);
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchExpenseTypesAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.GetExpenseTypesPageAsync(new PageRequest { PageNumber = 1, PageSize = PageRequest.MaximumPageSize, Search = text }, cancellationToken);
        RememberExpenseTypeLookups(result.Items);
        return result.Items.Select(ToExpenseTypeLookup).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchCustomersAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.LookupCustomersAsync(text, cancellationToken) ?? [];
        foreach (var customer in result) _customerLookups[customer.Id] = ToCustomerLookup(customer);
        return result.Select(ToCustomerLookup).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchSuppliersAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.LookupSuppliersAsync(text, cancellationToken) ?? [];
        foreach (var supplier in result) _supplierLookups[supplier.Id] = ToSupplierLookup(supplier);
        return result.Select(ToSupplierLookup).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchVoucherCustomersAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.LookupCustomersAsync(text, cancellationToken) ?? [];
        return result.Select(x => x.PostingError is string error
            ? new UiLookupItem(x.Id.ToString("D"), x.DisplayText, error, "fa-solid fa-user-tie", Disabled: true)
            : ToCustomerLookup(x)).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchVoucherSuppliersAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.LookupSuppliersAsync(text, cancellationToken) ?? [];
        return result.Select(x => x.PostingError is string error
            ? new UiLookupItem(x.Id.ToString("D"), x.DisplayText, error, "fa-solid fa-truck-field", Disabled: true)
            : ToSupplierLookup(x)).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchCurrenciesAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.GetCurrenciesPageAsync(new PageRequest { PageNumber = 1, PageSize = 50, Search = text }, cancellationToken);
        foreach (var currency in result.Items)
        {
            _currencyDtos[currency.Id] = currency;
            _currencyLookups[currency.Id] = ToCurrencyLookup(currency);
        }
        return result.Items.Where(x => x.IsActive).Select(ToCurrencyLookup).ToArray();
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchEmployeeAccountsAsync(string text, CancellationToken cancellationToken)
    {
        var result = await AccountingService.GetEmployeeAccountsPageAsync(new PageRequest { PageNumber = 1, PageSize = 100, Search = text }, cancellationToken);
        foreach (var mapping in result.Items) _employeeAccountLookups[mapping.EmployeeId] = ToEmployeeAccountLookup(mapping);
        return result.Items.Select(ToEmployeeAccountLookup).ToArray();
    }

    private async Task<decimal?> ResolveEffectiveRatePreviewAsync(
        Guid currencyId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await AccountingService.GetEffectiveExchangeRateAsync(
                currencyId,
                date,
                ExchangeRateType.Accounting,
                cancellationToken);
            return result?.Rate;
        }
        catch
        {
            // Saving remains server-authoritative. A missing preview must not make
            // the editor crash; the command handler will return the real business error.
            return null;
        }
    }

    private async Task<IReadOnlyList<UiLookupItem>> SearchPaymentSourcesAsync(string text, CancellationToken cancellationToken)
    {
        if (Workspace.ActiveTab?.Model is not PaymentAllocationEditor.FormModel model) return [];
        var items = new List<UiLookupItem>();
        if (model.PaymentSourceType == PaymentSourceType.ReceiptVoucher)
        {
            var page = await AccountingService.GetReceiptVouchersPageAsync(new PageRequest { PageNumber = 1, PageSize = 50, Search = text }, cancellationToken);
            foreach (var voucher in page.Items)
                foreach (var line in voucher.Lines.Where(x => x.CurrencyId.HasValue && x.ExchangeRate is > 0))
                {
                    var item = ToReceiptSourceLineLookup(voucher, line);
                    _paymentSourceLookups[line.Id] = item;
                    items.Add(item);
                }
        }
        else if (model.PaymentSourceType == PaymentSourceType.PaymentVoucher)
        {
            var page = await AccountingService.GetPaymentVouchersPageAsync(new PageRequest { PageNumber = 1, PageSize = 50, Search = text }, cancellationToken);
            foreach (var voucher in page.Items)
                foreach (var line in voucher.Lines.Where(x => x.CurrencyId.HasValue && x.ExchangeRate is > 0))
                {
                    var item = ToPaymentSourceLineLookup(voucher, line);
                    _paymentSourceLookups[line.Id] = item;
                    items.Add(item);
                }
        }
        return items;
    }

    private UiLookupItem? GetAccountLookup(Guid? id) => GetLookup(_accountLookups, id);
    private UiLookupItem? GetAccountLookup(Guid? id, AccountingAccountEligibilityContext context)
    {
        if (!id.HasValue) return null;
        return _accountDtos.TryGetValue(id.Value, out var account)
            ? AccountingLookupEligibility.ToAccountLookup(account, context)
            : GetLookup(_accountLookups, id);
    }
    private UiLookupItem? GetCostCenterLookup(Guid? id) => GetLookup(_costCenterLookups, id);
    private UiLookupItem? GetFiscalYearLookup(Guid? id) => GetLookup(_fiscalYearLookups, id);
    private UiLookupItem? GetFiscalPeriodLookup(Guid? id) => GetLookup(_fiscalPeriodLookups, id);
    private UiLookupItem? GetCashAccountLookup(Guid? id) => GetLookup(_cashAccountLookups, id);
    private UiLookupItem? GetBankAccountLookup(Guid? id) => GetLookup(_bankAccountLookups, id);
    private UiLookupItem? GetExpenseTypeLookup(Guid? id) => GetLookup(_expenseTypeLookups, id);
    private UiLookupItem? GetPaymentSourceLookup(Guid? id) => GetLookup(_paymentSourceLookups, id);
    private UiLookupItem? GetCustomerLookup(Guid? id) => GetLookup(_customerLookups, id);
    private UiLookupItem? GetSupplierLookup(Guid? id) => GetLookup(_supplierLookups, id);
    private UiLookupItem? GetCurrencyLookup(Guid? id) => GetLookup(_currencyLookups, id);
    private UiLookupItem? GetEmployeeAccountLookup(Guid? employeeId) => GetLookup(_employeeAccountLookups, employeeId);

    private static UiLookupItem? GetLookup(IReadOnlyDictionary<Guid, UiLookupItem> source, Guid? id) =>
        id.HasValue && source.TryGetValue(id.Value, out var item) ? item : null;

    private static UiLookupItem? GetExternalReferenceLookup(Guid? id, string label) =>
        id.HasValue
            ? new UiLookupItem(id.Value.ToString("D"), $"{label} مرتبط", id.Value.ToString("D"), "fa-solid fa-link")
            : null;

    private async Task<UiLookupItem?> EnsureCustomerLookupAsync(Guid? id)
    {
        if (!id.HasValue) return null;
        if (_customerLookups.TryGetValue(id.Value, out var existing)) return existing;
        var dto = await AccountingService.GetCustomerByIdAsync(id.Value);
        if (dto is null) return null;
        var item = new UiLookupItem(
            dto.Id.ToString("D"),
            $"{dto.CustomerCode} | {dto.AccountCode} | {dto.NameAr}",
            dto.IsActive ? "نشط" : "العميل غير نشط",
            "fa-solid fa-user-tie",
            Disabled: !dto.IsActive);
        _customerLookups[dto.Id] = item;
        return item;
    }

    private async Task<UiLookupItem?> EnsureSupplierLookupAsync(Guid? id)
    {
        if (!id.HasValue) return null;
        if (_supplierLookups.TryGetValue(id.Value, out var existing)) return existing;
        var dto = await AccountingService.GetSupplierByIdAsync(id.Value);
        if (dto is null) return null;
        var item = new UiLookupItem(
            dto.Id.ToString("D"),
            $"{dto.SupplierCode} | {dto.AccountCode} | {dto.NameAr}",
            dto.IsActive ? "نشط" : "المورد غير نشط",
            "fa-solid fa-truck-field",
            Disabled: !dto.IsActive);
        _supplierLookups[dto.Id] = item;
        return item;
    }

    private async Task<UiLookupItem?> EnsureCurrencyLookupAsync(Guid? id)
    {
        if (!id.HasValue) return null;
        if (_currencyLookups.TryGetValue(id.Value, out var existing)) return existing;
        var dto = await AccountingService.GetCurrencyByIdAsync(id.Value);
        if (dto is null) return null;
        _currencyDtos[dto.Id] = dto;
        var item = ToCurrencyLookup(dto);
        _currencyLookups[dto.Id] = item;
        return item;
    }

    private async Task<UiLookupItem?> EnsureEmployeeAccountLookupAsync(Guid? employeeId)
    {
        if (!employeeId.HasValue) return null;
        if (_employeeAccountLookups.TryGetValue(employeeId.Value, out var existing)) return existing;
        var pageNumber = 1;
        while (true)
        {
            var page = await AccountingService.GetEmployeeAccountsPageAsync(
                new PageRequest { PageNumber = pageNumber, PageSize = PageRequest.MaximumPageSize });

            foreach (var dto in page.Items)
                _employeeAccountLookups[dto.EmployeeId] = ToEmployeeAccountLookup(dto);

            if (_employeeAccountLookups.TryGetValue(employeeId.Value, out var item))
                return item;

            if (!page.HasNextPage)
                return null;

            pageNumber++;
        }
    }

    private async Task<UiLookupItem?> EnsureAccountLookupAsync(Guid? id)
    {
        if (!id.HasValue) return null;
        if (_accountLookups.TryGetValue(id.Value, out var existing)) return existing;
        var dto = await AccountingService.GetAccountByIdAsync(id.Value);
        if (dto is null) return null;
        _accountDtos[dto.Id] = dto;
        var item = ToAccountLookup(dto);
        _accountLookups[dto.Id] = item;
        return item;
    }

    private async Task<UiLookupItem?> EnsureCostCenterLookupAsync(Guid? id)
    {
        if (!id.HasValue) return null;
        if (_costCenterLookups.TryGetValue(id.Value, out var existing)) return existing;
        var dto = await AccountingService.GetCostCenterByIdAsync(id.Value);
        if (dto is null) return null;
        var item = ToCostCenterLookup(dto);
        _costCenterLookups[dto.Id] = item;
        return item;
    }

    private async Task<UiLookupItem?> EnsureFiscalYearLookupAsync(Guid id)
    {
        if (_fiscalYearLookups.TryGetValue(id, out var existing)) return existing;
        var dto = await AccountingService.GetFiscalYearByIdAsync(id);
        if (dto is null) return null;
        var item = ToFiscalYearLookup(dto);
        _fiscalYearLookups[id] = item;
        return item;
    }

    private async Task<UiLookupItem?> EnsureFiscalPeriodLookupAsync(Guid id)
    {
        if (_fiscalPeriodLookups.TryGetValue(id, out var existing)) return existing;
        var dto = await AccountingService.GetFiscalPeriodByIdAsync(id);
        if (dto is null) return null;
        var item = ToFiscalPeriodLookup(dto);
        _fiscalPeriodLookups[id] = item;
        return item;
    }

    private async Task<UiLookupItem?> EnsureCashAccountLookupAsync(Guid? id)
    {
        if (!id.HasValue) return null;
        if (_cashAccountLookups.TryGetValue(id.Value, out var cached)) return cached;
        var dto = await AccountingService.GetCashAccountByIdAsync(id.Value);
        if (dto is null) return null;
        _cashAccountDtos[id.Value] = dto;
        var item = await BuildCashAccountLookupAsync(dto, null, CancellationToken.None);
        _cashAccountLookups[id.Value] = item;
        return item;
    }

    private async Task<UiLookupItem?> EnsureBankAccountLookupAsync(Guid? id)
    {
        if (!id.HasValue) return null;
        if (_bankAccountLookups.TryGetValue(id.Value, out var cached)) return cached;
        var dto = await AccountingService.GetBankAccountByIdAsync(id.Value);
        if (dto is null) return null;
        _bankAccountDtos[dto.Id] = dto;
        var item = await BuildBankAccountLookupAsync(dto, null, CancellationToken.None);
        _bankAccountLookups[id.Value] = item;
        return item;
    }

    private async Task<UiLookupItem?> EnsureExpenseTypeLookupAsync(Guid id)
    {
        if (_expenseTypeLookups.TryGetValue(id, out var existing)) return existing;
        var dto = await AccountingService.GetExpenseTypeByIdAsync(id);
        if (dto is null) return null;
        var item = ToExpenseTypeLookup(dto);
        _expenseTypeLookups[id] = item;
        return item;
    }

    private async Task<UiLookupItem?> EnsurePaymentSourceLineLookupAsync(PaymentSourceType type, Guid lineId)
    {
        if (_paymentSourceLookups.TryGetValue(lineId, out var existing)) return existing;
        if (type == PaymentSourceType.ReceiptVoucher)
        {
            var page = await AccountingService.GetReceiptVouchersPageAsync(new PageRequest { PageNumber = 1, PageSize = PageRequest.MaximumPageSize });
            foreach (var voucher in page.Items)
            {
                var line = voucher.Lines.FirstOrDefault(x => x.Id == lineId);
                if (line is null) continue;
                var item = ToReceiptSourceLineLookup(voucher, line);
                _paymentSourceLookups[lineId] = item;
                return item;
            }
        }
        else
        {
            var page = await AccountingService.GetPaymentVouchersPageAsync(new PageRequest { PageNumber = 1, PageSize = PageRequest.MaximumPageSize });
            foreach (var voucher in page.Items)
            {
                var line = voucher.Lines.FirstOrDefault(x => x.Id == lineId);
                if (line is null) continue;
                var item = ToPaymentSourceLineLookup(voucher, line);
                _paymentSourceLookups[lineId] = item;
                return item;
            }
        }
        return null;
    }

    private static UiLookupItem ToReceiptSourceLineLookup(ReceiptVoucherDto voucher, ReceiptVoucherLineDto line) =>
        new(line.Id.ToString("D"), $"{voucher.VoucherNumber} / سطر {line.LineNumber}", $"{line.PartyNameSnapshot ?? "طرف"} · {line.Amount:N4} {line.CurrencyCodeSnapshot}", "fa-solid fa-money-bill-trend-up");

    private static UiLookupItem ToPaymentSourceLineLookup(PaymentVoucherDto voucher, PaymentVoucherLineDto line) =>
        new(line.Id.ToString("D"), $"{voucher.VoucherNumber} / سطر {line.LineNumber}", $"{line.PartyNameSnapshot ?? "طرف"} · {line.Amount:N4} {line.CurrencyCodeSnapshot}", "fa-solid fa-money-bill-transfer");

    private static UiLookupItem ToCustomerLookup(CustomerLookupDto x) =>
        new(x.Id.ToString("D"), x.DisplayText, x.IsActive ? "نشط" : "العميل غير نشط", "fa-solid fa-user-tie", Disabled: !x.IsActive);
    private static UiLookupItem ToSupplierLookup(SupplierLookupDto x) =>
        new(x.Id.ToString("D"), x.DisplayText, x.IsActive ? "نشط" : "المورد غير نشط", "fa-solid fa-truck-field", Disabled: !x.IsActive);
    private static UiLookupItem ToCurrencyLookup(CurrencyDto x) =>
        new(x.Id.ToString("D"), $"{x.Code} - {x.NameAr}", $"{x.Symbol} · {x.DecimalPlaces} منازل", "fa-solid fa-coins");
    private static UiLookupItem ToEmployeeAccountLookup(EmployeeAccountDto x) =>
        new(x.EmployeeId.ToString("D"), $"{x.EmployeeCode} - {x.EmployeeName}",
            x.IsActive ? $"{x.AccountCode} - {x.AccountName}" : "الربط المحاسبي للموظف غير نشط",
            "fa-solid fa-user-gear", Disabled: !x.IsActive);
    private static UiLookupItem ToAccountLookup(AccountDto x) =>
        new(x.Id.ToString("D"), $"{x.Code} - {x.NameAr}", AccountingArabicPresenter.GetAccountTypeText(x.AccountType), "fa-solid fa-folder-tree");
    private static UiLookupItem ToCostCenterLookup(CostCenterDto x) =>
        new(x.Id.ToString("D"), $"{x.Code} - {x.NameAr}", x.NameEn, "fa-solid fa-network-wired");
    private static UiLookupItem ToFiscalYearLookup(FiscalYearDto x) =>
        new(x.Id.ToString("D"), $"{x.Code} - {x.Name}", $"{x.StartDate:yyyy-MM-dd} — {x.EndDate:yyyy-MM-dd}", "fa-solid fa-calendar-days");
    private static UiLookupItem ToFiscalPeriodLookup(FiscalPeriodDto x) =>
        new(x.Id.ToString("D"), $"{x.PeriodNumber} - {x.Name}", AccountingArabicPresenter.GetFiscalPeriodStatusText(x.Status), "fa-solid fa-calendar-week");
    private static UiLookupItem ToCashAccountLookup(CashAccountDto x) =>
        new(x.Id.ToString("D"), $"{x.Code} - {x.Name}", x.IsDefault ? "الصندوق الافتراضي" : null, "fa-solid fa-vault");
    private static UiLookupItem ToBankAccountLookup(BankAccountDto x) =>
        new(x.Id.ToString("D"), $"{x.BankName} - {x.AccountName}", x.AccountNumber, "fa-solid fa-building-columns");
    private static UiLookupItem ToExpenseTypeLookup(ExpenseTypeDto x) =>
        new(x.Id.ToString("D"), $"{x.Code} - {x.NameAr}", x.NameEn, "fa-solid fa-tags");

    private void RememberAccountLookups(IEnumerable<AccountDto> items)
    {
        foreach (var item in items)
        {
            _accountDtos[item.Id] = item;
            _accountLookups[item.Id] = ToAccountLookup(item);
        }
    }
    private void RememberCostCenterLookups(IEnumerable<CostCenterDto> items)
    {
        foreach (var item in items) _costCenterLookups[item.Id] = ToCostCenterLookup(item);
    }
    private void RememberFiscalYearLookups(IEnumerable<FiscalYearDto> items)
    {
        foreach (var item in items) _fiscalYearLookups[item.Id] = ToFiscalYearLookup(item);
    }
    private void RememberFiscalPeriodLookups(IEnumerable<FiscalPeriodDto> items)
    {
        foreach (var item in items) _fiscalPeriodLookups[item.Id] = ToFiscalPeriodLookup(item);
    }
    private async Task RememberCashAccountLookupsAsync(IEnumerable<CashAccountDto> items)
    {
        var rows = items.ToArray();
        foreach (var item in rows) _cashAccountDtos[item.Id] = item;
        foreach (var batch in rows.Chunk(6))
        {
            var lookups = await Task.WhenAll(batch.Select(x => BuildCashAccountLookupAsync(x, null, CancellationToken.None)));
            for (var i = 0; i < batch.Length; i++) _cashAccountLookups[batch[i].Id] = lookups[i];
        }
    }

    private async Task RememberBankAccountLookupsAsync(IEnumerable<BankAccountDto> items)
    {
        var rows = items.ToArray();
        foreach (var item in rows) _bankAccountDtos[item.Id] = item;
        foreach (var batch in rows.Chunk(6))
        {
            var lookups = await Task.WhenAll(batch.Select(x => BuildBankAccountLookupAsync(x, null, CancellationToken.None)));
            for (var i = 0; i < batch.Length; i++) _bankAccountLookups[batch[i].Id] = lookups[i];
        }
    }
    private void RememberExpenseTypeLookups(IEnumerable<ExpenseTypeDto> items)
    {
        foreach (var item in items) _expenseTypeLookups[item.Id] = ToExpenseTypeLookup(item);
    }
    private void RememberPaymentSourceLookups(IEnumerable<ReceiptVoucherDto> items)
    {
        foreach (var voucher in items)
            foreach (var line in voucher.Lines.Where(x => x.CurrencyId.HasValue))
                _paymentSourceLookups[line.Id] = ToReceiptSourceLineLookup(voucher, line);
    }
    private void RememberPaymentSourceLookups(IEnumerable<PaymentVoucherDto> items)
    {
        foreach (var voucher in items)
            foreach (var line in voucher.Lines.Where(x => x.CurrencyId.HasValue))
                _paymentSourceLookups[line.Id] = ToPaymentSourceLineLookup(voucher, line);
    }

    private async Task HydrateListLookupsAsync(AccountingEntityType type)
    {
        switch (type)
        {
            case AccountingEntityType.FiscalPeriods:
                foreach (var x in _fiscalPeriodsPage.Items) await EnsureFiscalYearLookupAsync(x.FiscalYearId);
                break;
            case AccountingEntityType.PostingProfiles:
                // List needs only the server-side rule count. Load account lookup labels
                // only when a particular profile is opened to avoid N+1 requests.
                break;
            case AccountingEntityType.ReceiptVouchers:
                foreach (var x in _receiptsPage.Items)
                    foreach (var line in x.Lines)
                    {
                        await EnsureCashAccountLookupAsync(line.CashAccountId);
                        await EnsureBankAccountLookupAsync(line.BankAccountId);
                        await EnsureCurrencyLookupAsync(line.CurrencyId);
                        // Historical lines may not have a party-name snapshot.
                        // Enrich those rows once and cache lookups for the visible page.
                        if (string.IsNullOrWhiteSpace(line.PartyNameSnapshot))
                        {
                            await EnsureCustomerLookupAsync(line.CustomerId);
                            await EnsureSupplierLookupAsync(line.SupplierId);
                            await EnsureEmployeeAccountLookupAsync(line.EmployeeId);
                            await EnsureAccountLookupAsync(line.CounterpartyAccountId);
                        }
                    }
                break;
            case AccountingEntityType.PaymentVouchers:
                foreach (var x in _paymentsPage.Items)
                    foreach (var line in x.Lines)
                    {
                        await EnsureCashAccountLookupAsync(line.CashAccountId);
                        await EnsureBankAccountLookupAsync(line.BankAccountId);
                        await EnsureCurrencyLookupAsync(line.CurrencyId);
                        // Historical lines may not have a party-name snapshot.
                        // Enrich those rows once and cache lookups for the visible page.
                        if (string.IsNullOrWhiteSpace(line.PartyNameSnapshot))
                        {
                            await EnsureCustomerLookupAsync(line.CustomerId);
                            await EnsureSupplierLookupAsync(line.SupplierId);
                            await EnsureEmployeeAccountLookupAsync(line.EmployeeId);
                            await EnsureAccountLookupAsync(line.CounterpartyAccountId);
                        }
                    }
                break;
            case AccountingEntityType.PaymentAllocations:
                foreach (var x in _allocationsPage.Items)
                {
                    var sourceType = x.ReceiptVoucherLineId.HasValue ? PaymentSourceType.ReceiptVoucher : PaymentSourceType.PaymentVoucher;
                    var sourceId = x.ReceiptVoucherLineId ?? x.PaymentVoucherLineId;
                    if (sourceId.HasValue) await EnsurePaymentSourceLineLookupAsync(sourceType, sourceId.Value);
                }
                break;
            case AccountingEntityType.CashAccounts:
                foreach (var x in _cashBoxGroups.SelectMany(g => g)) await EnsureCurrencyLookupAsync(x.CurrencyId);
                break;
            case AccountingEntityType.BankAccounts:
                foreach (var x in _bankAccountsPage.Items) { await EnsureAccountLookupAsync(x.AccountId); await EnsureCurrencyLookupAsync(x.CurrencyId); }
                break;
            case AccountingEntityType.CashShifts:
                foreach (var x in _cashShiftsPage.Items) await EnsureCashAccountLookupAsync(x.CashAccountId);
                break;
            case AccountingEntityType.Expenses:
                foreach (var x in _expensesPage.Items)
                {
                    await EnsureExpenseTypeLookupAsync(x.ExpenseTypeId);
                    await EnsureAccountLookupAsync(x.ExpenseAccountId);
                    await EnsureCashAccountLookupAsync(x.CashAccountId);
                    await EnsureBankAccountLookupAsync(x.BankAccountId);
                    await EnsureCurrencyLookupAsync(ExpenseCurrencyId(x));
                }
                break;
            case AccountingEntityType.ExpenseTypes:
                foreach (var x in _expenseTypesPage.Items) await EnsureAccountLookupAsync(x.DefaultExpenseAccountId);
                break;
        }
    }

    private IReadOnlyList<AccountingRecordItem> CurrentRecordItems => CurrentListEntity switch
    {
        AccountingEntityType.Accounts => BuildAccountItems(),
        AccountingEntityType.Journals => BuildJournalItems(),
        AccountingEntityType.PostingProfiles => BuildPostingProfileItems(),
        AccountingEntityType.CostCenters => BuildCostCenterItems(),
        AccountingEntityType.ReceiptVouchers => BuildReceiptItems(),
        AccountingEntityType.PaymentVouchers => BuildPaymentItems(),
        AccountingEntityType.PaymentAllocations => BuildAllocationItems(),
        AccountingEntityType.CashShifts => BuildCashShiftItems(),
        _ => []
    };

    private string CurrentEmptyTitle => CurrentListEntity switch
    {
        AccountingEntityType.Accounts => "لا توجد حسابات",
        AccountingEntityType.Journals => "لا توجد قيود يومية",
        AccountingEntityType.PostingProfiles => "لا توجد ملفات ترحيل",
        AccountingEntityType.CostCenters => "لا توجد مراكز تكلفة",
        AccountingEntityType.ReceiptVouchers => "لا توجد سندات قبض",
        AccountingEntityType.PaymentVouchers => "لا توجد سندات صرف",
        AccountingEntityType.CashShifts => "لا توجد ورديات صندوق",
        _ => "لا توجد بيانات"
    };

    private string CurrentEmptyDescription =>
        string.IsNullOrWhiteSpace(CurrentSearch)
            ? "استخدم زر الإضافة لإنشاء أول سجل في هذه الشاشة."
            : "لم تطابق أي سجلات عبارة البحث الحالية.";

    private string CurrentEmptyIcon => CurrentListEntity switch
    {
        AccountingEntityType.Accounts => "fa-solid fa-folder-tree",
        AccountingEntityType.Journals => "fa-solid fa-book-journal-whills",
        AccountingEntityType.PostingProfiles => "fa-solid fa-sliders",
        AccountingEntityType.CostCenters => "fa-solid fa-network-wired",
        AccountingEntityType.ReceiptVouchers => "fa-solid fa-money-bill-trend-up",
        AccountingEntityType.PaymentVouchers => "fa-solid fa-money-bill-transfer",
        AccountingEntityType.CashShifts => "fa-solid fa-cash-register",
        _ => "fa-regular fa-folder-open"
    };

    private int CurrentPageNumber => GetPageInfo(CurrentListEntity).PageNumber;
    private int CurrentTotalPages => GetPageInfo(CurrentListEntity).TotalPages;
    private long CurrentTotalCount => GetPageInfo(CurrentListEntity).TotalCount;

    private (int PageNumber, int TotalPages, long TotalCount) GetPageInfo(AccountingEntityType type) => type switch
    {
        AccountingEntityType.Accounts => (_accountsPage.PageNumber, _accountsPage.TotalPages, _accountsPage.TotalCount),
        AccountingEntityType.FiscalYears => (_fiscalYearsPage.PageNumber, _fiscalYearsPage.TotalPages, _fiscalYearsPage.TotalCount),
        AccountingEntityType.FiscalPeriods => (_fiscalPeriodsPage.PageNumber, _fiscalPeriodsPage.TotalPages, _fiscalPeriodsPage.TotalCount),
        AccountingEntityType.Journals => (_journalsPage.PageNumber, _journalsPage.TotalPages, _journalsPage.TotalCount),
        AccountingEntityType.PostingProfiles => (_postingProfilesPage.PageNumber, _postingProfilesPage.TotalPages, _postingProfilesPage.TotalCount),
        AccountingEntityType.CostCenters => (_costCentersPage.PageNumber, _costCentersPage.TotalPages, _costCentersPage.TotalCount),
        AccountingEntityType.ReceiptVouchers => (_receiptsPage.PageNumber, _receiptsPage.TotalPages, _receiptsPage.TotalCount),
        AccountingEntityType.PaymentVouchers => (_paymentsPage.PageNumber, _paymentsPage.TotalPages, _paymentsPage.TotalCount),
        AccountingEntityType.PaymentAllocations => (_allocationsPage.PageNumber, _allocationsPage.TotalPages, _allocationsPage.TotalCount),
        AccountingEntityType.CashAccounts => (_cashAccountsPage.PageNumber, _cashAccountsPage.TotalPages, _cashAccountsPage.TotalCount),
        AccountingEntityType.BankAccounts => (_bankAccountsPage.PageNumber, _bankAccountsPage.TotalPages, _bankAccountsPage.TotalCount),
        AccountingEntityType.CashShifts => (_cashShiftsPage.PageNumber, _cashShiftsPage.TotalPages, _cashShiftsPage.TotalCount),
        AccountingEntityType.Expenses => (_expensesPage.PageNumber, _expensesPage.TotalPages, _expensesPage.TotalCount),
        AccountingEntityType.ExpenseTypes => (_expenseTypesPage.PageNumber, _expenseTypesPage.TotalPages, _expenseTypesPage.TotalCount),
        _ => (1, 0, 0)
    };

    private Task SetAccountTreeSearch(string? value)
    {
        _accountTreeSearch = value?.Trim() ?? string.Empty;
        return Task.CompletedTask;
    }

    private AccountDto? ResolveAccountDto(Guid? id) => id.HasValue && _accountDtos.TryGetValue(id.Value, out var account) ? account : null;

    private async Task LoadFinancialAncestorsAsync(Guid parentId)
    {
        var seen = new HashSet<Guid>();
        Guid? current = parentId;
        while (current is Guid id && seen.Add(id))
        {
            var account = await AccountingService.GetAccountByIdAsync(id);
            if (account is null) break;
            RememberAccountLookups([account]);
            current = account.ParentAccountId;
        }
    }

    private FinancialStatementCategory? ResolveFinancialCategory(AccountClass cls, FinancialStatementCategory? own, Guid? parentId)
        => FinancialStatementCategories.Resolve(cls, own, parentId, _accountDtos);

    private int ResolveAccountLevel(Guid? parentAccountId)
    {
        if (!parentAccountId.HasValue)
            return 1;

        return _accountDtos.TryGetValue(parentAccountId.Value, out var parent)
            ? Math.Clamp(parent.Level + 1, 1, 255)
            : 2;
    }

    private IReadOnlyList<string> GetAccountBreadcrumb(AccountEditor.FormModel model)
    {
        var result = new List<string>();

        if (model.ParentAccountId.HasValue)
        {
            var visited = new HashSet<Guid>();
            var currentId = model.ParentAccountId;

            while (currentId.HasValue && visited.Add(currentId.Value) && _accountDtos.TryGetValue(currentId.Value, out var account))
            {
                result.Add(account.NameAr);
                currentId = account.ParentAccountId;
            }

            result.Reverse();
        }

        if (!string.IsNullOrWhiteSpace(model.NameAr))
            result.Add(model.NameAr.Trim());
        else if (result.Count == 0)
            result.Add("حساب جديد");

        return result;
    }

    private static IReadOnlyList<AccountTreeNode> FilterAccountTree(
        IReadOnlyList<AccountTreeNode> nodes,
        string search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return nodes;

        var term = search.Trim();
        var result = new List<AccountTreeNode>();

        foreach (var node in nodes)
        {
            var selfMatch =
                node.Code.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                node.NameAr.Contains(term, StringComparison.OrdinalIgnoreCase);

            if (selfMatch)
            {
                result.Add(node);
                continue;
            }

            var children = FilterAccountTree(node.Children, term);
            if (children.Count > 0)
                result.Add(node with { Children = children });
        }

        return result;
    }

    private static string FormatAccountAmount(decimal value) =>
        value.ToString("N2");

    private async Task LoadAccountOverviewAsync(Guid accountId)
    {
        _accountOverviewAccountId = accountId;
        _accountOverviewLoading = true;
        _accountOverview = _accountOverview with
        {
            CurrencyText = await GetBaseCurrencyTextAsync()
        };
        Workspace.NotifyStateChanged();

        try
        {
            var period = await GetCurrentAccountingPeriodAsync();
            var report = await AccountingService.GetGeneralLedgerAsync(
                new GeneralLedgerFilterDto(
                    period.From,
                    period.To,
                    AccountId: accountId,
                    IncludeAccountSubtree: true,
                    IncludeOpeningBalance: true));

            if (_accountOverviewAccountId != accountId)
                return;

            var accounts = report?.Accounts ?? [];
            var selectedNormalBalance = _accountDtos.TryGetValue(accountId, out var selectedAccount)
                ? selectedAccount.NormalBalance
                : NormalBalance.Debit;

            var signedClosingBalance = accounts.Sum(x =>
                x.NormalBalance == NormalBalance.Debit
                    ? x.ClosingBalance
                    : -x.ClosingBalance);

            var naturalClosingBalance = selectedNormalBalance == NormalBalance.Debit
                ? signedClosingBalance
                : -signedClosingBalance;

            var lastMovement = accounts
                .SelectMany(x => x.Lines)
                .OrderByDescending(x => x.PostingDate)
                .ThenByDescending(x => x.LineNumber)
                .FirstOrDefault()?.PostingDate;

            _accountOverview = new AccountOverviewMetrics(
                naturalClosingBalance,
                accounts.Sum(x => x.PeriodDebit),
                accounts.Sum(x => x.PeriodCredit),
                lastMovement,
                _baseCurrencyText ?? string.Empty,
                period.Caption);
        }
        catch (ApiClientException)
        {
            if (_accountOverviewAccountId == accountId)
            {
                _accountOverview = AccountOverviewMetrics.Empty with
                {
                    CurrencyText = _baseCurrencyText ?? string.Empty,
                    PeriodCaption = "تعذر تحميل ملخص الحركة"
                };
            }
        }
        catch (Exception)
        {
            if (_accountOverviewAccountId == accountId)
            {
                _accountOverview = AccountOverviewMetrics.Empty with
                {
                    CurrencyText = _baseCurrencyText ?? string.Empty,
                    PeriodCaption = "تعذر تحميل ملخص الحركة"
                };
            }
        }
        finally
        {
            if (_accountOverviewAccountId == accountId)
            {
                _accountOverviewLoading = false;
                Workspace.NotifyStateChanged();
            }
        }
    }

    private async Task<(DateOnly From, DateOnly To, string Caption)> GetCurrentAccountingPeriodAsync()
    {
        if (_currentAccountingPeriod.HasValue)
            return _currentAccountingPeriod.Value;

        var today = DateOnly.FromDateTime(DateTime.Today);
        FiscalPeriodDto? current = null;

        for (var pageNumber = 1; current is null; pageNumber++)
        {
            var page = await AccountingService.GetFiscalPeriodsPageAsync(new PageRequest
            {
                PageNumber = pageNumber,
                PageSize = PageRequest.MaximumPageSize
            });

            current = page.Items
                .Where(x => x.StartDate <= today && x.EndDate >= today)
                .OrderBy(x => x.StartDate)
                .FirstOrDefault();

            if (current is not null || page.Items.Count < PageRequest.MaximumPageSize)
                break;
        }

        if (current is not null)
        {
            _currentAccountingPeriod = (
                current.StartDate,
                today <= current.EndDate ? today : current.EndDate,
                current.Name);
        }
        else
        {
            _currentAccountingPeriod = (
                new DateOnly(today.Year, 1, 1),
                today,
                $"من بداية {today.Year}");
        }

        return _currentAccountingPeriod.Value;
    }

    private async Task<string> GetBaseCurrencyTextAsync()
    {
        if (_baseCurrencyText is not null)
            return _baseCurrencyText;

        try
        {
            var settings = await AccountingService.GetAccountingSettingsAsync();
            _baseCurrencyText = settings?.BaseCurrencyCode ?? string.Empty;
        }
        catch
        {
            _baseCurrencyText = string.Empty;
        }

        return _baseCurrencyText;
    }

    private sealed record AccountOverviewMetrics(
        decimal Balance,
        decimal PeriodDebit,
        decimal PeriodCredit,
        DateOnly? LastMovementDate,
        string CurrencyText,
        string PeriodCaption)
    {
        public static AccountOverviewMetrics Empty { get; } =
            new(0m, 0m, 0m, null, string.Empty, "الفترة الحالية");
    }

    private IReadOnlyList<AccountTreeNode> BuildAccountTreeNodes()
    {
        if (_accountsPage.Items.Count == 0)
            return [];

        var accounts = _accountsPage.Items
            .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var knownIds = accounts
            .Select(x => x.Id)
            .ToHashSet();

        /*
         * لا نضع ParentAccountId = null داخل Dictionary.
         * الحسابات التي ParentAccountId لها null هي Roots
         * ويتم التعامل معها بشكل مستقل بالأسفل.
         */
        var childrenByParent = accounts
            .Where(x => x.ParentAccountId.HasValue)
            .GroupBy(x => x.ParentAccountId!.Value)
            .ToDictionary(
                g => g.Key,
                g => g
                    .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
                    .ToList());

        IReadOnlyList<AccountTreeNode> BuildChildren(
            Guid parentId,
            HashSet<Guid> path)
        {
            if (!childrenByParent.TryGetValue(
                    parentId,
                    out var children))
            {
                return [];
            }

            var result = new List<AccountTreeNode>();

            foreach (var account in children)
            {
                /*
                 * حماية من بيانات خاطئة تحتوي Cycle:
                 *
                 * A -> B -> A
                 *
                 * حتى لا يحدث StackOverflow.
                 */
                if (path.Contains(account.Id))
                    continue;

                var childPath = new HashSet<Guid>(path)
            {
                account.Id
            };

                result.Add(
                    new AccountTreeNode(
                        account.Id,
                        account.Code,
                        account.NameAr,
                        account.IsActive,
                        BuildChildren(
                            account.Id,
                            childPath)));
            }

            return result;
        }

        /*
         * Root:
         * 1- ليس له ParentAccountId.
         * 2- أو يشير إلى Parent غير موجود ضمن البيانات الحالية.
         *
         * الحالة الثانية مهمة أيضاً عند استخدام البحث.
         */
        var rootAccounts = accounts
            .Where(x =>
                !x.ParentAccountId.HasValue ||
                !knownIds.Contains(x.ParentAccountId.Value))
            .OrderBy(
                x => x.Code,
                StringComparer.OrdinalIgnoreCase)
            .ToList();

        var roots = new List<AccountTreeNode>();

        foreach (var account in rootAccounts)
        {
            var path = new HashSet<Guid>
        {
            account.Id
        };

            roots.Add(
                new AccountTreeNode(
                    account.Id,
                    account.Code,
                    account.NameAr,
                    account.IsActive,
                    BuildChildren(
                        account.Id,
                        path)));
        }

        return roots;
    }

    private IReadOnlyList<AccountingRecordItem> BuildAccountItems() => _accountsPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id,
            $"{x.Code} - {x.NameAr}",
            x.NameEn,
            "fa-solid fa-folder-tree",
            [
                new("التصنيف", AccountingArabicPresenter.GetAccountClassText(x.AccountClass)),
                new("النوع", AccountingArabicPresenter.GetAccountTypeText(x.AccountType)),
                new("المستوى", x.Level.ToString()),
                new("الطبيعة", AccountingArabicPresenter.GetNormalBalanceText(x.NormalBalance), x.NormalBalance == NormalBalance.Debit ? "ui-acc-val--debit" : "ui-acc-val--credit")
            ],
            x.IsActive ? "نشط" : "معطل",
            x.IsActive ? "active" : "inactive")).ToArray();

    private IReadOnlyList<AccountingRecordItem> BuildFiscalYearItems() => _fiscalYearsPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id,
            $"{x.Code} - {x.Name}",
            $"{x.StartDate:yyyy-MM-dd} — {x.EndDate:yyyy-MM-dd}",
            "fa-solid fa-calendar-days",
            [new("البداية", x.StartDate.ToString("yyyy-MM-dd")), new("النهاية", x.EndDate.ToString("yyyy-MM-dd"))],
            AccountingArabicPresenter.GetFiscalYearStatusText(x.Status),
            FiscalYearState(x.Status))).ToArray();

    private IReadOnlyList<AccountingRecordItem> BuildFiscalPeriodItems() => _fiscalPeriodsPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id,
            $"الفترة {x.PeriodNumber} - {x.Name}",
            $"{x.StartDate:yyyy/MM/dd} — {x.EndDate:yyyy/MM/dd}",
            "fa-solid fa-calendar-week",
            [
                new("المبيعات", x.SalesLocked ? "مقفلة" : "مفتوحة"),
                new("المخزون", x.InventoryLocked ? "مقفلة" : "مفتوحة"),
                new("المحاسبة", x.AccountingLocked ? "مقفلة" : "مفتوحة")
            ],
            AccountingArabicPresenter.GetFiscalPeriodStatusText(x.Status),
            FiscalPeriodState(x.Status))).ToArray();

    private IReadOnlyList<AccountingRecordItem> BuildJournalItems() => _journalsPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id,
            x.JournalNumber,
            x.Description,
            "fa-solid fa-book-journal-whills",
            [
                new("تاريخ الترحيل", x.PostingDate.ToString("yyyy-MM-dd")),
                new("تاريخ المستند", x.DocumentDate.ToString("yyyy-MM-dd")),
                new("النوع", AccountingArabicPresenter.GetJournalTypeText(x.JournalType)),
                new("المصدر", string.IsNullOrWhiteSpace(x.SourceModule) ? "يدوي" : x.SourceModule)
            ],
            AccountingArabicPresenter.GetJournalStatusText(x.Status),
            JournalState(x.Status))).ToArray();

    private IReadOnlyList<AccountingRecordItem> BuildPostingProfileItems() => _postingProfilesPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id,
            x.Name,
            x.Code,
            "fa-solid fa-layer-group",
            [
                new("الوحدة", PostingProfileUiCatalog.ModuleText(x.Module)),
                new("المستند", PostingProfileUiCatalog.DocumentText(x.DocumentType)),
                new("القواعد", x.Lines.Count.ToString())
            ],
            x.IsActive ? "نشط" : "معطل",
            x.IsActive ? "active" : "inactive")).ToArray();

    private IReadOnlyList<AccountingRecordItem> BuildCostCenterItems() => _costCentersPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id,
            $"{x.Code} - {x.NameAr}",
            x.NameEn,
            "fa-solid fa-network-wired",
            [new("المركز الأب", x.ParentCostCenterId.HasValue ? GetCostCenterLookup(x.ParentCostCenterId)?.PrimaryText ?? ShortId(x.ParentCostCenterId.Value) : "رئيسي")],
            x.IsActive ? "نشط" : "معطل",
            x.IsActive ? "active" : "inactive")).ToArray();

    private IReadOnlyList<VoucherDocumentsList.VoucherRow> BuildVoucherDocumentRows()
    {
        if (Section == AccountingEntityType.ReceiptVouchers)
            return _receiptsPage.Items.Select(x =>
            {
                return new VoucherDocumentsList.VoucherRow(
                    x.Id, x.VoucherNumber, x.VoucherDate,
                    VoucherPartyText(x.Lines.Select(l => (l.PartyType, l.CustomerId, l.SupplierId,
                        l.EmployeeId, l.PartyNameSnapshot, l.CounterpartyAccountId))),
                    x.Description ?? "—",
                    VoucherCurrencyText(x.Lines.Select(l => l.CurrencyCodeSnapshot)),
                    VoucherAmountText(x.Lines.Select(l => (l.CurrencyCodeSnapshot, l.Amount, l.CurrencyDecimalPlacesSnapshot))),
                    x.BaseTotalAmount is decimal total
                        ? $"{total.ToString($"N{Math.Clamp((int)(x.BaseCurrencyDecimalPlacesSnapshot ?? 2), 0, 6)}")} {x.BaseCurrencyCodeSnapshot ?? "(العملة الأساسية)"}"
                        : "غير متاح",
                    AccountingArabicPresenter.GetReceiptVoucherStatusText(x.Status),
                    VoucherState(x.Status.ToString()), x.Status.ToString(), x.AllocationStatus, x.CanAllocate, x.IsReversed);
            }).ToArray();

        return _paymentsPage.Items.Select(x =>
        {
            return new VoucherDocumentsList.VoucherRow(
                x.Id, x.VoucherNumber, x.VoucherDate,
                VoucherPartyText(x.Lines.Select(l => (l.PartyType, l.CustomerId, l.SupplierId,
                        l.EmployeeId, l.PartyNameSnapshot, l.CounterpartyAccountId))),
                x.Description ?? "—",
                VoucherCurrencyText(x.Lines.Select(l => l.CurrencyCodeSnapshot)),
                VoucherAmountText(x.Lines.Select(l => (l.CurrencyCodeSnapshot, l.Amount, l.CurrencyDecimalPlacesSnapshot))),
                x.BaseTotalAmount is decimal total
                        ? $"{total.ToString($"N{Math.Clamp((int)(x.BaseCurrencyDecimalPlacesSnapshot ?? 2), 0, 6)}")} {x.BaseCurrencyCodeSnapshot ?? "(العملة الأساسية)"}"
                        : "غير متاح",
                AccountingArabicPresenter.GetPaymentVoucherStatusText(x.Status),
                VoucherState(x.Status.ToString()), x.Status.ToString(), x.AllocationStatus, x.CanAllocate, x.IsReversed);
        }).ToArray();
    }

    // Show the actual parties from ALL settlement lines, not just the first line.
    // An accounting counterparty is identified as an account, never invented as a person.
    private string VoucherPartyText(IEnumerable<(SettlementPartyType? PartyType,
        Guid? CustomerId, Guid? SupplierId, Guid? EmployeeId,
        string? PartyNameSnapshot, Guid? CounterpartyAccountId)> lines)
    {
        var parties = lines.Select(x => ResolveVoucherPartyName(x.PartyType,
                x.CustomerId, x.SupplierId, x.EmployeeId,
                x.PartyNameSnapshot, x.CounterpartyAccountId))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (parties.Length == 0) return "لا توجد أسطر";
        return parties.Length == 1
            ? parties[0]
            : $"{parties[0]} (+{parties.Length - 1} أطراف)";
    }

    private string ResolveVoucherPartyName(SettlementPartyType? type,
        Guid? customerId, Guid? supplierId, Guid? employeeId,
        string? snapshot, Guid? counterpartyAccountId)
    {
        if (!string.IsNullOrWhiteSpace(snapshot)) return snapshot.Trim();
        if (customerId.HasValue)
            return GetCustomerLookup(customerId)?.PrimaryText ?? "عميل (الاسم غير متاح)";
        if (supplierId.HasValue)
            return GetSupplierLookup(supplierId)?.PrimaryText ?? "مورد (الاسم غير متاح)";
        if (employeeId.HasValue)
            return GetEmployeeAccountLookup(employeeId)?.PrimaryText ?? "موظف (الاسم غير متاح)";
        if (counterpartyAccountId.HasValue)
        {
            var account = GetAccountLookup(counterpartyAccountId)?.PrimaryText;
            return !string.IsNullOrWhiteSpace(account)
                ? $"حساب مقابل: {account}"
                : "حساب مقابل (الاسم غير متاح)";
        }
        return type == SettlementPartyType.Other ? "طرف آخر غير مسمى" : "طرف غير محدد";
    }

    private static string VoucherCurrencyText(IEnumerable<string?> currencies)
    {
        var codes = currencies.Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return codes.Length == 0 ? "—" : string.Join("، ", codes);
    }

    private static string VoucherAmountText(IEnumerable<(string? CurrencyCodeSnapshot, decimal Amount, byte? CurrencyDecimalPlacesSnapshot)> lines)
    {
        // Never show amounts from different currencies as anonymous adjacent numbers.
        var groups = lines.GroupBy(x => string.IsNullOrWhiteSpace(x.CurrencyCodeSnapshot) ? "عملة غير محددة" : x.CurrencyCodeSnapshot!)
            .Select(g =>
            {
                var digits = Math.Clamp((int)(g.First().CurrencyDecimalPlacesSnapshot ?? 2), 0, 6);
                return $"{g.Sum(x => x.Amount).ToString($"N{digits}")} {g.Key}";
            });
        var amounts = string.Join(" / ", groups);
        return string.IsNullOrWhiteSpace(amounts) ? "لا توجد أسطر" : amounts;
    }

    private IReadOnlyList<AccountingRecordItem> BuildReceiptItems() => _receiptsPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id,
            x.VoucherNumber,
            x.Description ?? $"{x.Lines.Count} سطر تسوية",
            "fa-solid fa-money-bill-trend-up",
            [
                new("التاريخ", x.VoucherDate.ToString("yyyy-MM-dd")),
                new("الأسطر", x.Lines.Count.ToString()),
                new("الإجمالي الأساسي", x.BaseTotalAmount?.ToString($"N{Math.Clamp((int)(x.BaseCurrencyDecimalPlacesSnapshot ?? 2), 0, 6)}") ?? "-", "ui-acc-val--debit"),
                new("العملات", string.Join("، ", x.Lines.Select(l => l.CurrencyCodeSnapshot).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct()))
            ],
            AccountingArabicPresenter.GetReceiptVoucherStatusText(x.Status),
            VoucherState(x.Status.ToString()))).ToArray();

    private IReadOnlyList<AccountingRecordItem> BuildPaymentItems() => _paymentsPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id,
            x.VoucherNumber,
            x.Description ?? $"{x.Lines.Count} سطر تسوية",
            "fa-solid fa-money-bill-transfer",
            [
                new("التاريخ", x.VoucherDate.ToString("yyyy-MM-dd")),
                new("الأسطر", x.Lines.Count.ToString()),
                new("الإجمالي الأساسي", x.BaseTotalAmount?.ToString($"N{Math.Clamp((int)(x.BaseCurrencyDecimalPlacesSnapshot ?? 2), 0, 6)}") ?? "-", "ui-acc-val--credit"),
                new("العملات", string.Join("، ", x.Lines.Select(l => l.CurrencyCodeSnapshot).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct()))
            ],
            AccountingArabicPresenter.GetPaymentVoucherStatusText(x.Status),
            VoucherState(x.Status.ToString()))).ToArray();

    private static string MaskAccountNumber(string? number)
    {
        if (string.IsNullOrWhiteSpace(number)) return "غير متاح";
        var normalized = new string(number.Where(char.IsLetterOrDigit).ToArray());
        return normalized.Length <= 4 ? normalized : $"•••• {normalized[^4..]}";
    }

    private async Task<List<CashAccountDto>> FetchAllCashAccountsAsync()
    {
        var rows = new List<CashAccountDto>();
        for (var p = 1; ; p++)
        {
            var page = await AccountingService.GetCashAccountsPageAsync(new PageRequest { PageNumber = p, PageSize = PageRequest.MaximumPageSize });
            rows.AddRange(page.Items);
            if (!page.HasNextPage || page.Items.Count == 0) break;
        }
        return rows;
    }

    private async Task LoadCashBoxDirectoryAsync(PageRequest request)
    {
        var rows = await FetchAllCashAccountsAsync();
        var search = request.Search?.Trim();
        var groups = rows.GroupBy(x => x.CashBoxId ?? x.Id)
            .Where(g => (request.Status != "active" || g.Any(x => x.IsActive)) &&
                        (request.Status != "inactive" || g.All(x => !x.IsActive)) &&
                        (string.IsNullOrWhiteSpace(search) || g.Any(x => new[] { x.Code, x.Name, x.CashBoxCode, x.CashBoxName }.Any(v => v?.Contains(search, StringComparison.OrdinalIgnoreCase) == true))))
            .OrderBy(g => g.First().CashBoxCode ?? g.First().Code).ThenBy(g => g.Key).ToArray();
        var pageSize = Math.Max(1, request.PageSize);
        var pageNumber = Math.Clamp(request.PageNumber, 1, Math.Max(1, (int)Math.Ceiling(groups.Length / (double)pageSize)));
        _pageByEntity[AccountingEntityType.CashAccounts] = pageNumber;
        _cashBoxGroups = groups.Skip((pageNumber - 1) * pageSize).Take(pageSize).ToArray();
        _cashAccountsPage = new PagedResult<CashAccountDto>
        {
            Items = _cashBoxGroups.Select(g => g.FirstOrDefault(x => x.Id == g.Key) ?? g.First()).ToArray(),
            PageNumber = pageNumber, PageSize = pageSize, TotalCount = groups.Length
        };
        foreach (var member in _cashBoxGroups.SelectMany(g => g)) await EnsureCurrencyLookupAsync(member.CurrencyId);
    }

    private IReadOnlyList<AccountingRecordItem> BuildCashAccountItems() => _cashBoxGroups.Select(g =>
    {
        var root = g.FirstOrDefault(x => x.Id == g.Key) ?? g.First();
        var active = g.Any(x => x.IsActive);
        return new AccountingRecordItem(root.Id, root.CashBoxName ?? root.Name, root.CashBoxCode ?? root.Code,
            "fa-solid fa-vault",
            [new("العملات", string.Join("، ", g.Select(x => GetCurrencyLookup(x.CurrencyId)?.PrimaryText ?? "غير محددة"))),
             new("العملات النشطة", $"{g.Count(x => x.IsActive)} / {g.Count()}"),
             new("يتطلب وردية", root.RequiresOpenShift ? "نعم" : "لا")],
            active ? "نشط" : "غير نشط", active ? "active" : "inactive", g.Count().ToString(), "عدد العملات");
    }).ToArray();

    private IReadOnlyList<AccountingRecordItem> BuildBankAccountItems() => _bankAccountsPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id, x.BankName, x.AccountName,
            "fa-solid fa-building-columns",
            [
                new("الكود", x.Code),
                new("رقم الحساب", MaskAccountNumber(x.AccountNumber)),
                new("الحساب المحاسبي", GetAccountLookup(x.AccountId)?.PrimaryText ?? "الحساب غير متاح")
            ],
            x.IsActive ? "نشط" : "غير نشط",
            x.IsActive ? "active" : "inactive",
            GetCurrencyLookup(x.CurrencyId)?.PrimaryText ?? "غير محددة",
            "عملة الحساب")).ToArray();

    private Dictionary<Guid, CashShiftDto[]> _shiftGroups = new();

    private async Task LoadGroupedShiftDirectoryAsync(PageRequest request)
    {
        var rows = new List<CashShiftDto>();
        // Group before pagination; a currency is never a separate directory record.
        for (var p=1;;p++)
        {
            var page = await AccountingService.GetCashShiftsPageAsync(request with { PageNumber=p, PageSize=PageRequest.MaximumPageSize, Search=null, Status=null });
            rows.AddRange(page.Items);
            if (!page.HasNextPage || page.Items.Count == 0) break;
        }
        var accounts = (await FetchAllCashAccountsAsync()).ToDictionary(x=>x.Id);
        var groups = rows.GroupBy(x=>x.CashBoxShiftId??x.Id).Select(g=>g.OrderBy(x=>x.ShiftNumber).ToArray())
            .Where(g=> (string.IsNullOrWhiteSpace(request.Status) || g.Any(x=>x.Status.ToString().Equals(request.Status,StringComparison.OrdinalIgnoreCase))) &&
                (string.IsNullOrWhiteSpace(request.Search) || g.Any(x=>x.ShiftNumber.Contains(request.Search,StringComparison.OrdinalIgnoreCase) ||
                    (accounts.TryGetValue(x.CashAccountId,out var a) && (a.CashBoxName??a.Name).Contains(request.Search,StringComparison.OrdinalIgnoreCase)))))
            .OrderByDescending(g=>g.Max(x=>x.OpenedAtUtc)).ThenBy(g=>g[0].Id).ToArray();
        var size = Math.Max(1,request.PageSize);
        var number = Math.Clamp(request.PageNumber,1,Math.Max(1,(int)Math.Ceiling(groups.Length/(double)size)));
        _pageByEntity[AccountingEntityType.CashShifts] = number;
        var visible = groups.Skip((number-1)*size).Take(size).ToArray();
        _shiftGroups = visible.ToDictionary(g=>g[0].Id);
        foreach (var member in visible.SelectMany(g=>g))
        {
            if (accounts.TryGetValue(member.CashAccountId,out var cash))
            { _cashAccountDtos[cash.Id]=cash; await EnsureCurrencyLookupAsync(cash.CurrencyId); }
        }
        _cashShiftsPage = new PagedResult<CashShiftDto> { Items=visible.Select(g=>g[0]).ToArray(), PageNumber=number,PageSize=size,TotalCount=groups.Length };
    }

    private async Task<CashShiftEditor.FormModel> BuildShiftEditorModelAsync(CashShiftDto dto)
    {
        var model = CashShiftEditor.FormModel.FromDto(dto);
        if (!dto.CashBoxShiftId.HasValue) return model;
        var cash = await AccountingService.GetCashAccountByIdAsync(dto.CashAccountId) ?? throw NotFound("الصندوق");
        if (cash.CashBoxId is not Guid boxId) throw new InvalidOperationException("تعذر تحديد الصندوق التشغيلي للوردية.");
        model.CashBoxId=boxId; model.CashBoxName=cash.CashBoxName??cash.Name;
        var rows = (await AccountingService.GetCashBoxShiftsAsync(boxId) ?? []).Where(x=>x.CashBoxShiftId==dto.CashBoxShiftId).OrderBy(x=>x.ShiftNumber).ToArray();
        if (rows.Length==0) throw new InvalidOperationException("تعذر تحميل عملات الوردية.");
        model.ShiftNumber=rows[0].ShiftNumber;
        foreach (var row in rows)
        {
            var movements = await AccountingService.GetCashShiftMovementsAsync(row.Id, 1);
            var reconciliation = movements?.Reconciliation ?? throw new InvalidOperationException("تعذر تحميل عملة الوردية وإجماليات حركاتها. حدّث المشروع وأعد المحاولة.");
            decimal? expected = row.Status is CashShiftStatus.Open or CashShiftStatus.Closing
                ? reconciliation.Expected : row.ExpectedClosingBalance;
            var detail = CashShiftEditor.FormModel.FromDto(row);
            detail.ExpectedClosingBalance = expected;
            model.CurrencyLines.Add(new CashShiftEditor.CurrencyLine { AccountId=row.CashAccountId,
                Label=$"{reconciliation.CurrencyCode} - {reconciliation.CurrencyName}",
                Decimals=reconciliation.DecimalPlaces, Book=row.BookOpeningBalance, Actual=row.ActualClosingBalance,
                Received=reconciliation.Received, Paid=reconciliation.Paid,
                Expected=expected, Shift=row, Detail=detail });
        }
        return model;
    }

    private IReadOnlyList<AccountingRecordItem> BuildCashShiftItems() => _cashShiftsPage.Items.Select(x =>
    {
        var members = _shiftGroups.GetValueOrDefault(x.Id) ?? [x];
        _cashAccountDtos.TryGetValue(x.CashAccountId, out var cash);
        var group = x.CashBoxShiftId.HasValue;
        return new AccountingRecordItem(x.Id, $"وردية {x.ShiftNumber}", cash?.CashBoxName ?? cash?.Name ?? "الصندوق غير متاح", "fa-solid fa-cash-register",
            [new("الافتتاح (UTC)", x.OpenedAtUtc.ToUniversalTime().ToString("yyyy/MM/dd HH:mm")),
             new("العملات", string.Join("، ",members.Select(m=>GetShiftCurrencyLabel(m.CashAccountId)))),
             new("الجرد", $"{members.Count(m=>m.ActualClosingBalance.HasValue)} / {members.Length}"),
             new("فروق الجرد", members.Count(m=>m.DifferenceAmount.GetValueOrDefault()!=0).ToString())],
            AccountingArabicPresenter.GetCashShiftStatusText(x.Status), CashShiftState(x.Status),
            members.Length.ToString(), group?"عدد العملات":"وردية سابقة");
    }).ToArray();

    private Guid? ExpenseCurrencyId(ExpenseDto expense)
    {
        if (expense.CashAccountId is Guid cashId && _cashAccountDtos.TryGetValue(cashId, out var cash))
            return cash.CurrencyId;
        if (expense.BankAccountId is Guid bankId && _bankAccountDtos.TryGetValue(bankId, out var bank))
            return bank.CurrencyId;
        return null;
    }

    private string ExpenseAmountText(ExpenseDto expense)
    {
        if (expense.CurrencyCodeSnapshot is string code)
            return $"{expense.Amount.ToString($"N{Math.Clamp((int)(expense.CurrencyDecimalPlacesSnapshot ?? 2), 0, 4)}")} {code}";
        return $"{expense.Amount:N2} · مبلغ قديم (العملة الأساسية عند التسجيل)";
    }

    private IReadOnlyList<AccountingRecordItem> BuildExpenseItems() => _expensesPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id,
            x.ExpenseNumber,
            GetExpenseTypeLookup(x.ExpenseTypeId)?.PrimaryText ?? "نوع المصروف غير متاح",
            "fa-solid fa-receipt",
            [
                new("التاريخ", x.ExpenseDate.ToString("yyyy/MM/dd")),
                new("الدفع", AccountingArabicPresenter.GetPaymentMethodText(x.PaymentMethod)),
                new("من", GetMoneyAccountText(x.PaymentMethod, x.CashAccountId, x.BankAccountId)),
                new("المستفيد", string.IsNullOrWhiteSpace(x.Beneficiary) ? "غير محدد" : x.Beneficiary)
            ],
            AccountingArabicPresenter.GetExpenseStatusText(x.Status),
            ExpenseState(x.Status),
            ExpenseAmountText(x),
            "مبلغ المصروف",
            x.Description)).ToArray();

    private IReadOnlyList<AccountingRecordItem> BuildExpenseTypeItems() => _expenseTypesPage.Items.Select(x =>
        new AccountingRecordItem(
            x.Id,
            x.Code,
            x.NameAr,
            "fa-solid fa-tags",
            [
                new("الحساب الافتراضي", x.DefaultExpenseAccountId.HasValue ? GetAccountLookup(x.DefaultExpenseAccountId)?.PrimaryText ?? "حساب غير متاح" : "غير محدد"),
                new("الاسم الإنجليزي", string.IsNullOrWhiteSpace(x.NameEn) ? "—" : x.NameEn)
            ],
            x.IsActive ? "نشط" : "معطل",
            x.IsActive ? "active" : "inactive")).ToArray();

    private IReadOnlyList<AccountingRecordItem> BuildAllocationItems() => _allocationsPage.Items.Select(x =>
    {
        var sourceType = x.ReceiptVoucherLineId.HasValue ? PaymentSourceType.ReceiptVoucher : PaymentSourceType.PaymentVoucher;
        var sourceId = x.ReceiptVoucherLineId ?? x.PaymentVoucherLineId;
        return new AccountingRecordItem(
            x.Id,
            $"{AccountingArabicPresenter.GetPaymentSourceTypeText(sourceType)} - {(sourceId.HasValue ? GetPaymentSourceLookup(sourceId)?.PrimaryText ?? ShortId(sourceId.Value) : "مصدر تاريخي")}",
            AccountingArabicPresenter.GetAllocationTargetDocumentTypeText(x.TargetDocumentType),
            "fa-solid fa-link",
            [
                new("المستند الهدف", ShortId(x.TargetDocumentId)),
                new("المبلغ", $"{x.AllocatedAmount:N4} {x.CurrencyCodeSnapshot}", "ui-acc-val--debit"),
                new("الأساسي", x.BaseAllocatedAmount?.ToString("N4") ?? "-"),
                new("التاريخ", x.AllocatedAtUtc.LocalDateTime.ToString("yyyy-MM-dd HH:mm"))
            ],
            "مخصص",
            "active");
    }).ToArray();

    private string GetMoneyAccountText(PaymentMethod method, Guid? cashId, Guid? bankId) =>
        method == PaymentMethod.Cash
            ? GetCashAccountLookup(cashId)?.PrimaryText ?? (cashId.HasValue ? ShortId(cashId.Value) : "-")
            : GetBankAccountLookup(bankId)?.PrimaryText ?? (bankId.HasValue ? ShortId(bankId.Value) : "-");

    private static string JournalState(JournalEntryStatus value) => value switch
    {
        JournalEntryStatus.Draft => "draft",
        JournalEntryStatus.PendingApproval => "pending",
        JournalEntryStatus.Approved => "approved",
        JournalEntryStatus.Posted => "posted",
        JournalEntryStatus.Reversed => "cancelled",
        _ => "draft"
    };

    private static string VoucherState(string value) => value switch
    {
        nameof(ReceiptVoucherStatus.Draft) => "draft",
        nameof(ReceiptVoucherStatus.Approved) => "approved",
        nameof(ReceiptVoucherStatus.Posted) => "posted",
        nameof(ReceiptVoucherStatus.Cancelled) => "cancelled",
        _ => "draft"
    };

    private static string ExpenseState(ExpenseStatus value) => value switch
    {
        ExpenseStatus.Draft => "draft",
        ExpenseStatus.Approved => "approved",
        ExpenseStatus.Posted => "posted",
        ExpenseStatus.Cancelled => "cancelled",
        _ => "draft"
    };

    private static string FiscalYearState(FiscalYearStatus value) => value switch
    {
        FiscalYearStatus.Future => "draft",
        FiscalYearStatus.Open => "active",
        FiscalYearStatus.Closing => "pending",
        FiscalYearStatus.Closed => "inactive",
        _ => "draft"
    };

    private static string FiscalPeriodState(FiscalPeriodStatus value) => value switch
    {
        FiscalPeriodStatus.Open => "active",
        FiscalPeriodStatus.SoftClosed => "pending",
        FiscalPeriodStatus.Closed => "inactive",
        _ => "draft"
    };

    private static string CashShiftState(CashShiftStatus value) => value switch
    {
        CashShiftStatus.Open => "active",
        CashShiftStatus.Closing => "pending",
        CashShiftStatus.Closed => "inactive",
        CashShiftStatus.Approved => "approved",
        _ => "draft"
    };

    private void ShowAccountingError(OAS.Contracts.Common.Errors.ApiError error)
    {
        if (AccountingApiErrorPresenter.TryGetMessage(error, out var message))
        {
            Snackbar.Error(message);
            return;
        }

        ApiFeedback.Show(error);
    }

    private static string GetEntityDisplayName(AccountingEntityType type) => type switch
    {
        AccountingEntityType.Accounts => "حساب",
        AccountingEntityType.FiscalYears => "سنة مالية",
        AccountingEntityType.FiscalPeriods => "فترة مالية",
        AccountingEntityType.Journals => "قيد يومية",
        AccountingEntityType.PostingProfiles => "ملف ترحيل",
        AccountingEntityType.CostCenters => "مركز تكلفة",
        AccountingEntityType.ReceiptVouchers => "سند قبض",
        AccountingEntityType.PaymentVouchers => "سند صرف",
        AccountingEntityType.PaymentAllocations => "تخصيص دفعة",
        AccountingEntityType.CashAccounts => "صندوق",
        AccountingEntityType.BankAccounts => "حساب بنكي",
        AccountingEntityType.CashShifts => "وردية صندوق",
        AccountingEntityType.Expenses => "مصروف",
        AccountingEntityType.ExpenseTypes => "نوع مصروف",
        _ => "سجل"
    };
}
