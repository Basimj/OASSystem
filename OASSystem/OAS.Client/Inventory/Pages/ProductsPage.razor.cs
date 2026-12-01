using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Rendering;
using System.Linq.Expressions;
using System.Globalization;
using OAS.Client.Common.Feedback.Services;
using OAS.Client.Inventory.Common;
using OAS.Client.Inventory.Services;
using OAS.Client.Services.Browser;
using OAS.Client.Services.Http;
using OAS.Contracts.Common.Pagination;
using OAS.Contracts.Inventory;
using OAS.Contracts.Inventory.Products;
using OAS.Contracts.Inventory.Stock;
using OAS.Contracts.Inventory.Warehouses;
using OAS.UiLib.Core.Enums;
using OAS.UiLib.Core.Models;
using OAS.UiLib.Services.Feedback;

namespace OAS.Client.Inventory.Pages;

public partial class ProductsPage
{
    private enum ProductSection { Categories, Brands, ProductTypes, Units, Products, Variants }
    private enum EditorMode { Empty, View, Create, Edit }

    private const string FrameModelField = "الموديل";
    private const string FrameMaterialField = "الخامة";
    private const string FrameRimField = "نوع الإطار / Rim";
    private const string FrameGenderField = "الجنس";
    private const string FrameShapeField = "الشكل";
    private const string TempleLengthField = "طول الذراع";
    private const string BridgeSizeField = "مقاس الجسر";
    private const string LensWidthField = "عرض العدسة";
    private const string LensTypeField = "نوع العدسة";
    private const string LensMaterialField = "خامة العدسة";
    private const string LensCoatingField = "الطلاء / Coating";
    private const string RefractiveIndexField = "معامل الانكسار";
    private const string SphField = "SPH";
    private const string BaseCurveField = "Base Curve";
    private const string CylField = "CYL";
    private const string DiameterField = "Diameter";
    private const string AddField = "ADD";
    private const string InitialSkuField = "SKU الأول";
    private const string InitialBarcodeField = "باركود الصنف الأول";
    private const string InitialPurchasePriceField = "سعر شراء الصنف الأول";
    private const string InitialSellingPriceField = "سعر بيع الصنف الأول";
    private const string ActiveAvailabilityField = "متاح للاستخدام";
    private const string LastStockVariantActivationError =
        "لا يمكن تعطيل آخر صنف نشط لمنتج مخزني. لتعطيل الصنف وحده، فعّل صنفًا آخر للمنتج أولًا. ولإيقاف المنتج كاملًا، غيّر حالته من صفحة «المنتجات».";

    [Inject] private IInventoryClientService Inventory { get; set; } = default!;
    [Inject] private InventorySpreadsheetClient SpreadsheetClient { get; set; } = default!;
    [Inject] private BrowserFileDownloadService SpreadsheetDownload { get; set; } = default!;
    [Inject] private IApiFeedbackService ApiFeedback { get; set; } = default!;
    [Inject] private IUiSnackbarService Snackbar { get; set; } = default!;

    [Parameter, SupplyParameterFromQuery(Name = "productId")]
    public Guid? ProductIdFromQuery { get; set; }

    private ProductSection _section = ProductSection.Products;
    private EditorMode _mode = EditorMode.Empty;
    private bool _loading = true;
    private bool _saving;
    private bool _exporting;
    private bool _spreadsheetBusy;
    private bool _spreadsheetImportOpen;
    private string? _search;
    private readonly Dictionary<string, string> _fieldErrors = new(StringComparer.Ordinal);

    private IReadOnlyList<ProductCategoryDto> _categories = [];
    private IReadOnlyList<BrandDto> _brands = [];
    private IReadOnlyList<ProductTypeDto> _productTypes = [];
    private IReadOnlyList<UnitDto> _units = [];
    private IReadOnlyList<ProductDto> _products = [];
    private IReadOnlyList<ProductVariantDto> _variants = [];
    private IReadOnlyList<FrameDetailsDto> _frameDetails = [];
    private IReadOnlyList<LensDetailsDto> _lensDetails = [];
    private IReadOnlyList<WarehouseDto> _warehouses = [];
    private IReadOnlyList<InventoryBalanceDto> _balances = [];

    private Guid? _selectedId;

    // Shared/edit fields
    private string _code = string.Empty;
    private string _name = string.Empty;
    private bool _isActive = true;

    // Category

    // Brand
    private string _brandName = string.Empty;

    // Product
    private string? _categoryId;
    private string? _brandId;
    private string? _productTypeId;
    private string? _description;
    private bool _isStockItem = true;

    // Frame details
    private string _frameModel = string.Empty;
    private string? _frameMaterial;
    private string? _frameRimType;
    private string? _frameGender;
    private string? _frameShape;
    private string? _templeLength;
    private string? _bridgeSize;
    private string? _lensWidth;

    // Lens details (owned by the SKU, not the product).
    private string? _lensVariantId;
    private string _lensType = string.Empty;
    private string? _lensMaterial;
    private string? _lensCoating;
    private string? _refractiveIndex;
    private string? _sph;
    private string? _baseCurve;
    private string? _cyl;
    private string? _diameter;
    private string? _add;
    private bool _isPrescriptionLens;

    // Variant
    private string? _productId;
    private string? _barcode;
    private string? _variantName;
    private string? _color;
    private string? _size;
    private string? _unitId;
    private string _purchasePrice = "0";
    private string _sellingPrice = "0";

    // The initial variant is catalog data only; receipts supply actual stock.
    private string _initialSku = string.Empty;
    private string? _initialBarcode;
    private string? _initialVariantName;
    private string? _initialColor;
    private string? _initialSize;
    private string? _initialUnitId;
    private string _initialPurchasePrice = "0";
    private string _initialSellingPrice = "0";
    private string? _saveSuccessMessage;

    private bool IsEditing => _mode is EditorMode.Create or EditorMode.Edit;
    private bool CanEdit => _mode == EditorMode.View && _selectedId.HasValue;
    private bool CanSave => IsEditing && !_saving && !_loading;
    private ProductTypeDto? CurrentProductType =>
        Guid.TryParse(_productTypeId, out var id) ? _productTypes.FirstOrDefault(x => x.Id == id) : null;
    private bool ShowsFrameDetails =>
        _section == ProductSection.Products &&
        CurrentProductType?.SystemKey is ProductTypeSystemKeys.Frame or ProductTypeSystemKeys.Sunglasses;
    private bool ShowsLensSection =>
        CurrentProductType?.SystemKey == ProductTypeSystemKeys.Lens &&
        (_section == ProductSection.Products || _section == ProductSection.Variants);

    private Guid? LensDetailsVariantId => _section switch
    {
        ProductSection.Products when _selectedId.HasValue && Guid.TryParse(_lensVariantId, out var variantId)
            && _variants.Any(x => x.Id == variantId && x.ProductId == _selectedId.Value) => variantId,
        ProductSection.Variants => _selectedId,
        _ => null
    };

    private bool ShowsLensDetails => ShowsLensSection &&
        (_section == ProductSection.Variants ||
         (_mode == EditorMode.Create ? ShowInitialVariantSection : LensDetailsVariantId.HasValue));

    private IReadOnlyList<UiSelectOption> LensVariantOptions => _variants
        .Where(x => _selectedId.HasValue && x.ProductId == _selectedId.Value)
        .OrderBy(x => x.SKU, StringComparer.OrdinalIgnoreCase)
        .Select(x => new UiSelectOption(x.Id.ToString("D"),
            x.SKU + (string.IsNullOrWhiteSpace(x.VariantName) ? string.Empty : " - " + x.VariantName)))
        .ToArray();

    private string SectionTitle => _section switch
    {
        ProductSection.Categories => "تصنيفات المنتجات",
        ProductSection.Brands => "العلامات التجارية",
        ProductSection.ProductTypes => "أنواع المنتجات",
        ProductSection.Units => "وحدات القياس",
        ProductSection.Products => "المنتجات",
        ProductSection.Variants => "الأصناف",
        _ => "المنتجات"
    };

    private string SectionSubtitle => $"{VisibleCount} سجل";

    private string CurrentSpreadsheetSection => _section switch
    {
        ProductSection.Categories => "product-categories",
        ProductSection.Brands => "brands",
        ProductSection.ProductTypes => "product-types",
        ProductSection.Units => "units",
        ProductSection.Products => "products",
        ProductSection.Variants => "product-variants",
        _ => "products"
    };

    private static readonly IReadOnlyList<string> SimpleHeaders = ["الكود", "الاسم", "الحالة"];
    private static readonly IReadOnlyList<string> ProductHeaders = ["الكود", "المنتج", "النوع", "مخزني", "عدد الأصناف", "حالة المخزون", "الحالة"];
    private static readonly IReadOnlyList<string> VariantHeaders = ["رمز الصنف", "الصنف", "الباركود", "سعر البيع", "الحالة"];


    private int VisibleCount => _section switch
    {
        ProductSection.Categories => FilterCategories().Count,
        ProductSection.Brands => FilterBrands().Count,
        ProductSection.ProductTypes => FilterProductTypes().Count,
        ProductSection.Units => FilterUnits().Count,
        ProductSection.Products => FilterProducts().Count,
        ProductSection.Variants => FilterVariants().Count,
        _ => 0
    };

    private string EditorTitle => _mode switch
    {
        EditorMode.Create => $"{SectionSingular} جديد",
        EditorMode.Edit => $"تعديل {SectionSingular}",
        EditorMode.View => $"تفاصيل {SectionSingular}",
        _ => $"تفاصيل {SectionSingular}"
    };

    private string SectionSingular => _section switch
    {
        ProductSection.Categories => "تصنيف",
        ProductSection.Brands => "علامة تجارية",
        ProductSection.ProductTypes => "نوع منتج",
        ProductSection.Units => "وحدة",
        ProductSection.Products => "منتج",
        ProductSection.Variants => "صنف",
        _ => "سجل"
    };

    private string? EditorSubtitle => _selectedId.HasValue ? _code : null;

    // Reuse values already entered in this business, and suggest common optical-industry values.
    // Suggestions are never a closed enumeration: the operator can keep any existing value.
    private IReadOnlyList<string> SuggestedValues(IEnumerable<string?> existing, params string[] common) =>
        common.Concat(existing.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()))
            .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToArray();

    private IReadOnlyList<string> FrameMaterialSuggestions => SuggestedValues(_frameDetails.Select(x => x.Material), "معدن", "بلاستيك", "أسيتات", "تيتانيوم", "مختلط");
    private IReadOnlyList<string> FrameRimSuggestions => SuggestedValues(_frameDetails.Select(x => x.RimType), "إطار كامل", "نصف إطار", "بدون إطار");
    private IReadOnlyList<string> FrameGenderSuggestions => SuggestedValues(_frameDetails.Select(x => x.Gender), "رجالي", "نسائي", "للجميع", "أطفال");
    private IReadOnlyList<string> FrameShapeSuggestions => SuggestedValues(_frameDetails.Select(x => x.Shape), "دائري", "مربع", "مستطيل", "بيضاوي", "طيار", "عين القطة");
    private IReadOnlyList<string> LensTypeSuggestions => SuggestedValues(_lensDetails.Select(x => x.LensType), "أحادية البؤرة", "ثنائية البؤرة", "متدرجة", "للقراءة", "للشمس");
    private IReadOnlyList<string> LensMaterialSuggestions => SuggestedValues(_lensDetails.Select(x => x.Material), "بلاستيك", "بولي كربونات", "زجاج", "ترايفكس");
    private IReadOnlyList<string> LensCoatingSuggestions => SuggestedValues(_lensDetails.Select(x => x.Coating), "مضاد للانعكاس", "حماية من الخدش", "حماية من الضوء الأزرق", "فوتوكروميك", "بدون طلاء");
    private bool ShowsSpecializedInput => _mode != EditorMode.View;
    private IReadOnlyList<string> ColorSuggestions => SuggestedValues(_variants.Select(x => x.Color), "أسود", "بني", "ذهبي", "فضي", "شفاف", "أزرق", "رمادي");
    private IReadOnlyList<string> SizeSuggestions => SuggestedValues(_variants.Select(x => x.Size), "صغير", "متوسط", "كبير");
    private string? PreferredUnitId => _units.FirstOrDefault(x => x.IsActive && (x.Name.Contains("قطعة", StringComparison.OrdinalIgnoreCase) || x.Code.Equals("PCS", StringComparison.OrdinalIgnoreCase)))?.Id.ToString("D")
        ?? (_units.Count(x => x.IsActive) == 1 ? _units.First(x => x.IsActive).Id.ToString("D") : null);


    private IReadOnlyList<UiSelectOption> CategoryOptions =>
        [
            new UiSelectOption(string.Empty, "— بدون —"),
            .. _categories
                .Where(x => (string.IsNullOrWhiteSpace(_productTypeId) || x.ProductTypeId.ToString("D") == _productTypeId) &&
                            (x.IsActive || string.Equals(x.Id.ToString("D"), _categoryId, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(x => new UiSelectOption(x.Id.ToString("D"), x.Name))
        ];

    private IReadOnlyList<UiSelectOption> BrandOptions =>
        [new UiSelectOption(string.Empty, "— بدون —"), .. _brands.Where(x => x.IsActive || x.Id.ToString("D") == _brandId).Select(x => new UiSelectOption(x.Id.ToString("D"), x.Name))];

    private IReadOnlyList<UiSelectOption> ProductTypeOptions =>
        _productTypes
            .Where(x => x.IsActive || string.Equals(x.Id.ToString("D"), _productTypeId, StringComparison.OrdinalIgnoreCase))
            .Select(x => new UiSelectOption(x.Id.ToString("D"), x.Name))
            .ToArray();

    private IReadOnlyList<UiSelectOption> UnitOptions =>
        [new UiSelectOption(string.Empty, "— بدون —"), .. _units.Where(x => x.IsActive || x.Id.ToString("D") == _unitId || x.Id.ToString("D") == _initialUnitId).Select(x => new UiSelectOption(x.Id.ToString("D"), x.Name))];

    // A variant belongs to a product, not to a manually preselected category.
    // Offer all active products immediately; choosing one fills in its type/category.
    // Keep the existing parent visible when inspecting/editing an older variant,
    // even when that product was subsequently deactivated.
    private IReadOnlyList<UiSelectOption> ProductOptions =>
        _products
            .Where(x => x.IsActive || (_mode != EditorMode.Create &&
                         string.Equals(x.Id.ToString("D"), _productId, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.ProductCode, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new UiSelectOption(x.Id.ToString("D"), $"{x.ProductCode} - {x.Name}"))
            .ToArray();

    private bool IsServiceProductType => CurrentProductType?.SystemKey == ProductTypeSystemKeys.Service;
    private bool ShowInitialVariantSection => _section == ProductSection.Products && _mode == EditorMode.Create && _isStockItem && !IsServiceProductType;

    private async Task LoadAsync()
    {
        _loading = true;
        try
        {
            var categoriesTask = LoadAllPagesAsync(page => Inventory.GetProductCategoriesAsync(page));
            var brandsTask = LoadAllPagesAsync(page => Inventory.GetBrandsAsync(page));
            var productTypesTask = LoadAllPagesAsync(page => Inventory.GetProductTypesAsync(page));
            var unitsTask = LoadAllPagesAsync(page => Inventory.GetUnitsAsync(page));
            var productsTask = LoadAllPagesAsync(page => Inventory.GetProductsAsync(page));
            var variantsTask = LoadAllPagesAsync(page => Inventory.GetProductVariantsAsync(page));
            var frameDetailsTask = LoadAllPagesAsync(page => Inventory.GetFrameDetailsAsync(page));
            var lensDetailsTask = LoadAllPagesAsync(page => Inventory.GetLensDetailsAsync(page));
            var warehousesTask = LoadAllPagesAsync(page => Inventory.GetWarehousesAsync(page));
            var balancesTask = LoadAllPagesAsync(page => Inventory.GetInventoryBalancesAsync(page));
            await Task.WhenAll(categoriesTask, brandsTask, productTypesTask, unitsTask, productsTask, variantsTask, frameDetailsTask, lensDetailsTask, warehousesTask, balancesTask);

            _categories = categoriesTask.Result;
            _brands = brandsTask.Result;
            _productTypes = productTypesTask.Result;
            _units = unitsTask.Result;
            _products = productsTask.Result;
            _variants = variantsTask.Result;
            _frameDetails = frameDetailsTask.Result;
            _lensDetails = lensDetailsTask.Result;
            _warehouses = warehousesTask.Result;
            _balances = balancesTask.Result;

            if (_selectedId.HasValue && !SelectionExists(_selectedId.Value))
            {
                _selectedId = null;
                _mode = EditorMode.Empty;
                ClearForm();
            }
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
            _loading = false;
        }
    }


    private static async Task<IReadOnlyList<T>> LoadAllPagesAsync<T>(Func<PageRequest, Task<PagedResult<T>>> loader)
    {
        var items = new List<T>();
        for (var pageNumber = 1; ; pageNumber++)
        {
            var page = await loader(new PageRequest
            {
                PageNumber = pageNumber,
                PageSize = PageRequest.MaximumPageSize
            });

            items.AddRange(page.Items);
            if (!page.HasNextPage)
                return items;
        }
    }

    private async Task RefreshAsync(MouseEventArgs args)
    {
        await LoadAsync();
        if (_selectedId is { } id && SelectionExists(id)) LoadSelectedIntoForm(id);
        else if (VisibleIds.FirstOrDefault() is var first && first != Guid.Empty) Select(first);
        RevealSelected();
    }
    private Task SearchChangedAsync(string? _)
    {
        _page = 1;
        return Task.CompletedTask;
    }


    private async Task BeginCreateAsync(MouseEventArgs args)
    {
        if (IsEditing) return;
        _selectedId = null;
        _mode = EditorMode.Create;
        ClearForm();
        _isActive = true;
        _isStockItem = !IsServiceProductType;

        var kind = CodeKindForSection(_section);
        if (kind is not null)
            _code = await GetGeneratedCodeAsync(kind) ?? _code;

        if (_section == ProductSection.Products)
            _initialSku = await GetGeneratedCodeAsync(InventoryCodeKinds.ProductVariant) ?? _initialSku;
        if (_section == ProductSection.Products && _categories.Count(x => x.IsActive && x.ProductTypeId.ToString("D") == _productTypeId) == 1)
            _categoryId = _categories.First(x => x.IsActive && x.ProductTypeId.ToString("D") == _productTypeId).Id.ToString("D");
    }

    private Task BeginEditAsync(MouseEventArgs args)
    {
        if (!CanEdit) return Task.CompletedTask;
        ClearValidation();
        _mode = EditorMode.Edit;
        return Task.CompletedTask;
    }

    private Task CancelEditAsync(MouseEventArgs args)
    {
        if (_saving) return Task.CompletedTask;
        ClearValidation();
        if (_selectedId.HasValue)
        {
            _mode = EditorMode.View;
            LoadSelectedIntoForm(_selectedId.Value);
        }
        else
        {
            _mode = EditorMode.Empty;
            ClearForm();
        }
        return Task.CompletedTask;
    }

    private async Task SaveAsync(MouseEventArgs args)
    {
        if (!CanSave) return;
        if (!ValidateForm())
        {
            OpenProductDialogForErrors();
            return;
        }

        _saving = true;
        try
        {
            Guid? savedId = _section switch
            {
                ProductSection.Categories => await SaveCategoryAsync(),
                ProductSection.Brands => await SaveBrandAsync(),
                ProductSection.ProductTypes => await SaveProductTypeAsync(),
                ProductSection.Units => await SaveUnitAsync(),
                ProductSection.Products => await SaveProductAsync(),
                ProductSection.Variants => await SaveVariantAsync(),
                _ => null
            };

            if (!savedId.HasValue) return;

            _selectedId = savedId;
            _mode = EditorMode.View;
            await LoadAsync();
            LoadSelectedIntoForm(savedId.Value);
            Snackbar.Success(_saveSuccessMessage ?? "تم حفظ البيانات بنجاح.");
            _search = null;
            RevealSelected();
            _saveSuccessMessage = null;
        }
        catch (ApiClientException ex)
        {
            if (string.Equals(ex.Error.Code, "inventory_product_code_exists", StringComparison.OrdinalIgnoreCase))
            {
                SetError("كود المنتج", "كود المنتج مستخدم مسبقًا.");
                Snackbar.Error("كود المنتج مستخدم مسبقًا.");
            }
            else if (string.Equals(ex.Error.Code, "inventory_variant_sku_exists", StringComparison.OrdinalIgnoreCase))
            {
                var key = _section == ProductSection.Products ? InitialSkuField : "SKU";
                SetError(key, "SKU مستخدم مسبقًا.");
                Snackbar.Error("SKU مستخدم مسبقًا.");
            }
            else if (string.Equals(ex.Error.Code, "inventory_variant_barcode_exists", StringComparison.OrdinalIgnoreCase))
            {
                var key = _section == ProductSection.Products ? InitialBarcodeField : "الباركود";
                SetError(key, "الباركود مستخدم مسبقًا.");
                Snackbar.Error("الباركود مستخدم مسبقًا.");
            }
            else if (_section == ProductSection.Variants &&
                     string.Equals(ex.Error.Code, "validation_failed", StringComparison.OrdinalIgnoreCase) &&
                     ex.Error.Errors.TryGetValue("is_active", out var activeErrors) &&
                     activeErrors.Any(error => error.Contains("stock_product_requires_active_variant", StringComparison.OrdinalIgnoreCase)))
            {
                // Preserve the backend invariant, but explain the reason beside the checkbox.
                SetError(ActiveAvailabilityField, LastStockVariantActivationError);
                Snackbar.Error(LastStockVariantActivationError);
            }
            else if (string.Equals(ex.Error.Code, "unique_constraint_conflict", StringComparison.OrdinalIgnoreCase))
            {
                Snackbar.Error("توجد قيمة مستخدمة مسبقًا. حدّث البيانات وحاول مرة أخرى.");
            }
            else
            {
                ApiFeedback.Show(ex.Error);
            }
        }
        catch
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            _saving = false;
            if (IsEditing) OpenProductDialogForErrors();
        }
    }

    private async Task<Guid?> SaveCategoryAsync()
    {
        if (!Guid.TryParse(_productTypeId, out var productTypeId)) return null;
        ProductCategoryDto? result;
                if (_mode == EditorMode.Create)
            result = await Inventory.CreateProductCategoryAsync(new(_code.Trim(), _name.Trim(), productTypeId));
        else
            result = await Inventory.UpdateProductCategoryAsync(_selectedId!.Value, new(_code.Trim(), _name.Trim(), productTypeId, _isActive));
        return result?.Id;
    }

    private async Task<Guid?> SaveBrandAsync()
    {
        BrandDto? result;
        if (_mode == EditorMode.Create)
            result = await Inventory.CreateBrandAsync(new(_code.Trim(), _brandName.Trim()));
        else
            result = await Inventory.UpdateBrandAsync(_selectedId!.Value, new(_code.Trim(), _brandName.Trim(), _isActive));
        return result?.Id;
    }

    private async Task<Guid?> SaveProductTypeAsync()
    {
        ProductTypeDto? result;
        if (_mode == EditorMode.Create)
            result = await Inventory.CreateProductTypeAsync(new(_code.Trim(), _name.Trim()));
        else
            result = await Inventory.UpdateProductTypeAsync(_selectedId!.Value, new(_code.Trim(), _name.Trim(), _isActive));
        return result?.Id;
    }

    private async Task<Guid?> SaveUnitAsync()
    {
        UnitDto? result;
        if (_mode == EditorMode.Create)
            result = await Inventory.CreateUnitAsync(new(_code.Trim(), _name.Trim()));
        else
            result = await Inventory.UpdateUnitAsync(_selectedId!.Value, new(_code.Trim(), _name.Trim(), _isActive));
        return result?.Id;
    }

    private async Task<Guid?> SaveProductAsync()
    {
        if (!Guid.TryParse(_categoryId, out var categoryId)) return null;
        var brandId = ParseGuid(_brandId);

        if (_mode == EditorMode.Create)
        {
            InitialProductVariantRequest? variantRequest = null;
            if (_isStockItem)
            {
                if (!TryParseDecimalInput(_initialPurchasePrice, out var purchasePrice) ||
                    !TryParseDecimalInput(_initialSellingPrice, out var sellingPrice)) return null;

                variantRequest = new InitialProductVariantRequest(
                    _initialSku.Trim(),
                    NullIfBlank(_initialBarcode),
                    NullIfBlank(_initialVariantName),
                    NullIfBlank(_initialColor),
                    NullIfBlank(_initialSize),
                    ParseGuid(_initialUnitId),
                    purchasePrice,
                    sellingPrice);
            }

            InitialFrameDetailsRequest? frameDetailsRequest = null;
            if (ShowsFrameDetails && HasFrameDetailsInput() && !string.IsNullOrWhiteSpace(_frameModel))
            {
                frameDetailsRequest = new InitialFrameDetailsRequest(
                    _frameModel.Trim(),
                    NullIfBlank(_frameMaterial),
                    NullIfBlank(_frameRimType),
                    NullIfBlank(_frameGender),
                    NullIfBlank(_frameShape),
                    ParseNullableDecimal(_templeLength),
                    ParseNullableDecimal(_bridgeSize),
                    ParseNullableDecimal(_lensWidth));
            }

            InitialLensDetailsRequest? lensDetailsRequest = null;
            if (ShowsLensDetails && HasLensDetailsInput() && !string.IsNullOrWhiteSpace(_lensType))
            {
                lensDetailsRequest = new InitialLensDetailsRequest(
                    _lensType.Trim(),
                    NullIfBlank(_lensMaterial),
                    NullIfBlank(_lensCoating),
                    ParseNullableDecimal(_refractiveIndex),
                    ParseNullableDecimal(_sph),
                    ParseNullableDecimal(_cyl),
                    ParseNullableDecimal(_add),
                    ParseNullableDecimal(_baseCurve),
                    ParseNullableDecimal(_diameter),
                    _isPrescriptionLens);
            }

            var request = new CreateStockProductRequest(
                new CreateProductRequest(_code.Trim(), _name.Trim(), categoryId, brandId, NullIfBlank(_description), _isStockItem),
                variantRequest,
                null, // No inventory creation from product catalog.
                frameDetailsRequest,
                lensDetailsRequest);

            var result = await Inventory.CreateStockProductAsync(request);
            if (result is null) return null;

            _saveSuccessMessage = _isStockItem
                ? "تم تعريف المنتج والصنف دون إضافة كمية. يمكن إدخال الكمية من استلام المشتريات."
                : "تم إنشاء المنتج بنجاح.";
            return result.ProductId;
        }

        var updated = await Inventory.UpdateProductAsync(
            _selectedId!.Value,
            new UpdateProductRequest(_code.Trim(), _name.Trim(), categoryId, brandId, NullIfBlank(_description), _isStockItem, _isActive));

        if (updated is not null)
            await SaveSpecializedDetailsAsync(updated.Id);
        return updated?.Id;
    }

    private async Task SaveSpecializedDetailsAsync(Guid productId)
    {
        if (ShowsFrameDetails)
        {
            var existingFrame = _frameDetails.FirstOrDefault(x => x.ProductId == productId);
            var hasFrameValues = existingFrame is not null || HasFrameDetailsInput();
            if (hasFrameValues && !string.IsNullOrWhiteSpace(_frameModel))
            {
                if (existingFrame is null)
                    await Inventory.CreateFrameDetailsAsync(new CreateFrameDetailsRequest(productId, _frameModel.Trim(), NullIfBlank(_frameMaterial), NullIfBlank(_frameRimType), NullIfBlank(_frameGender), NullIfBlank(_frameShape), ParseNullableDecimal(_templeLength), ParseNullableDecimal(_bridgeSize), ParseNullableDecimal(_lensWidth)));
                else
                    await Inventory.UpdateFrameDetailsAsync(existingFrame.Id, new UpdateFrameDetailsRequest(_frameModel.Trim(), NullIfBlank(_frameMaterial), NullIfBlank(_frameRimType), NullIfBlank(_frameGender), NullIfBlank(_frameShape), ParseNullableDecimal(_templeLength), ParseNullableDecimal(_bridgeSize), ParseNullableDecimal(_lensWidth)));
            }
        }

        if (ShowsLensDetails && LensDetailsVariantId is { } variantId)
            await SaveLensDetailsForVariantAsync(variantId);
    }

    private async Task<Guid?> SaveVariantAsync()
    {
        if (!Guid.TryParse(_productId, out var productId)) return null;
        var unitId = ParseGuid(_unitId);
        if (!TryParseDecimalInput(_purchasePrice, out var purchasePrice) || !TryParseDecimalInput(_sellingPrice, out var sellingPrice)) return null;
        ProductVariantDto? result;
        if (_mode == EditorMode.Create)
            result = await Inventory.CreateProductVariantAsync(new(productId, _code.Trim(), NullIfBlank(_barcode), NullIfBlank(_variantName), NullIfBlank(_color), NullIfBlank(_size), unitId, purchasePrice, sellingPrice));
        else
            result = await Inventory.UpdateProductVariantAsync(_selectedId!.Value, new(_code.Trim(), NullIfBlank(_barcode), NullIfBlank(_variantName), NullIfBlank(_color), NullIfBlank(_size), unitId, purchasePrice, sellingPrice, _isActive));

        if (result is not null && ShowsLensDetails)
            await SaveLensDetailsForVariantAsync(result.Id);
        return result?.Id;
    }

    private async Task SaveLensDetailsForVariantAsync(Guid variantId)
    {
        if (!HasLensDetailsInput() || string.IsNullOrWhiteSpace(_lensType)) return;

        var existingLens = _lensDetails.FirstOrDefault(x => x.ProductVariantId == variantId);
        if (existingLens is null)
        {
            await Inventory.CreateLensDetailsAsync(new CreateLensDetailsRequest(variantId, _lensType.Trim(), NullIfBlank(_lensMaterial), NullIfBlank(_lensCoating), ParseNullableDecimal(_refractiveIndex), ParseNullableDecimal(_sph), ParseNullableDecimal(_cyl), ParseNullableDecimal(_add), ParseNullableDecimal(_baseCurve), ParseNullableDecimal(_diameter), _isPrescriptionLens));
            return;
        }

        var request = new UpdateLensDetailsRequest(_lensType.Trim(), NullIfBlank(_lensMaterial), NullIfBlank(_lensCoating), ParseNullableDecimal(_refractiveIndex), ParseNullableDecimal(_sph), ParseNullableDecimal(_cyl), ParseNullableDecimal(_add), ParseNullableDecimal(_baseCurve), ParseNullableDecimal(_diameter), _isPrescriptionLens, existingLens.IsActive);
        var original = new UpdateLensDetailsRequest(existingLens.LensType, existingLens.Material, existingLens.Coating, existingLens.RefractiveIndex, existingLens.SPH, existingLens.CYL, existingLens.ADD, existingLens.BaseCurve, existingLens.Diameter, existingLens.IsPrescriptionLens, existingLens.IsActive);
        if (request != original)
            await Inventory.UpdateLensDetailsAsync(existingLens.Id, request);
    }

    private bool ValidateForm()
    {
        ClearValidation();
        var missingRequired = false;

        void Required(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) return;
            SetError(key, "هذا الحقل إجباري.");
            missingRequired = true;
        }

        void MaxLength(string key, string? value, int max)
        {
            if (!string.IsNullOrEmpty(value) && value.Length > max)
                SetError(key, $"الحد الأقصى {max} حرفًا.");
        }

        switch (_section)
        {
            case ProductSection.Categories:
                Required("الكود", _code);
                Required("الاسم", _name);
                Required("نوع المنتج", _productTypeId);
                MaxLength("الكود", _code, 32);
                MaxLength("الاسم", _name, 100);
                if (_categories.Any(x => x.Id != _selectedId && string.Equals(x.Code, _code.Trim(), StringComparison.OrdinalIgnoreCase)))
                    SetError("الكود", "هذا الكود مستخدم مسبقًا.");
                if (!string.IsNullOrWhiteSpace(_productTypeId) &&
                    (!Guid.TryParse(_productTypeId, out var categoryTypeId) || !_productTypes.Any(x => x.Id == categoryTypeId)))
                    SetError("نوع المنتج", "قيمة نوع المنتج غير صحيحة.");
                break;

            case ProductSection.Brands:
                Required("الكود", _code);
                Required("اسم العلامة", _brandName);
                MaxLength("الكود", _code, 32);
                MaxLength("اسم العلامة", _brandName, 100);
                if (_brands.Any(x => x.Id != _selectedId && string.Equals(x.Code, _code.Trim(), StringComparison.OrdinalIgnoreCase)))
                    SetError("الكود", "هذا الكود مستخدم مسبقًا.");
                if (_brands.Any(x => x.Id != _selectedId && string.Equals(x.Name, _brandName.Trim(), StringComparison.CurrentCultureIgnoreCase)))
                    SetError("اسم العلامة", "اسم العلامة مستخدم مسبقًا.");
                break;

            case ProductSection.ProductTypes:
                Required("الكود", _code);
                Required("الاسم", _name);
                MaxLength("الكود", _code, 32);
                MaxLength("الاسم", _name, 100);
                if (_productTypes.Any(x => x.Id != _selectedId && string.Equals(x.Code, _code.Trim(), StringComparison.OrdinalIgnoreCase)))
                    SetError("الكود", "هذا الكود مستخدم مسبقًا.");
                break;

            case ProductSection.Units:
                Required("الكود", _code);
                Required("الاسم", _name);
                MaxLength("الكود", _code, 32);
                MaxLength("الاسم", _name, 100);
                if (_units.Any(x => x.Id != _selectedId && string.Equals(x.Code, _code.Trim(), StringComparison.OrdinalIgnoreCase)))
                    SetError("الكود", "هذا الكود مستخدم مسبقًا.");
                break;

            case ProductSection.Products:
                Required("كود المنتج", _code);
                Required("الاسم", _name);
                Required("التصنيف", _categoryId);
                Required("نوع المنتج", _productTypeId);
                MaxLength("كود المنتج", _code, 32);
                MaxLength("الاسم", _name, 200);
                MaxLength("الوصف", _description, 1000);

                if (_products.Any(x => x.Id != _selectedId && string.Equals(x.ProductCode, _code.Trim(), StringComparison.OrdinalIgnoreCase)))
                    SetError("كود المنتج", "كود المنتج مستخدم مسبقًا.");
                if (!string.IsNullOrWhiteSpace(_categoryId) && !Guid.TryParse(_categoryId, out _))
                    SetError("التصنيف", "قيمة التصنيف غير صحيحة.");
                if (!string.IsNullOrWhiteSpace(_productTypeId) &&
                    (!Guid.TryParse(_productTypeId, out var productTypeId) || !_productTypes.Any(x => x.Id == productTypeId)))
                    SetError("نوع المنتج", "قيمة نوع المنتج غير صحيحة.");
                if (Guid.TryParse(_categoryId, out var selectedProductCategoryId) && Guid.TryParse(_productTypeId, out var selectedProductTypeId))
                {
                    var selectedCategory = _categories.FirstOrDefault(x => x.Id == selectedProductCategoryId);
                    if (selectedCategory is not null && selectedCategory.ProductTypeId != selectedProductTypeId)
                        SetError("التصنيف", "التصنيف المحدد لا يتبع نوع المنتج المختار.");
                }

                if (IsServiceProductType && _isStockItem)
                    SetError("صنف مخزني", "الخدمة لا يمكن أن تكون صنفًا مخزنيًا.");

                if (_mode == EditorMode.Create && _isStockItem)
                    ValidateInitialVariant(ref missingRequired);

                ValidateSpecializedProductFields(ref missingRequired);
                break;

            case ProductSection.Variants:
                // The selected product supplies its category and type automatically.
                Required("المنتج", _productId);
                Required("SKU", _code);
                Required("سعر الشراء", _purchasePrice);
                Required("سعر البيع", _sellingPrice);
                MaxLength("SKU", _code, 64);
                MaxLength("الباركود", _barcode, 64);
                MaxLength("اسم الصنف عند البيع", _variantName, 100);
                MaxLength("اللون", _color, 50);
                MaxLength("المقاس", _size, 50);

                if (!string.IsNullOrWhiteSpace(_productId))
                {
                    if (!Guid.TryParse(_productId, out var variantProductId))
                    {
                        SetError("المنتج", "قيمة المنتج غير صحيحة. اختر منتجًا من القائمة.");
                    }
                    else
                    {
                        var product = _products.FirstOrDefault(x => x.Id == variantProductId);
                        var category = product is null ? null : _categories.FirstOrDefault(x => x.Id == product.CategoryId);
                        if (product is null)
                            SetError("المنتج", "المنتج المحدد غير موجود. حدّث الصفحة واختر منتجًا متاحًا.");
                        else if (_mode == EditorMode.Create && !product.IsActive)
                            SetError("المنتج", "هذا المنتج غير نشط. اختر منتجًا متاحًا للاستخدام.");
                        else if (category is null ||
                                 !string.Equals(_categoryId, product.CategoryId.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                                 !string.Equals(_productTypeId, category.ProductTypeId.ToString("D"), StringComparison.OrdinalIgnoreCase))
                            SetError("المنتج", "تعذر تحديد تصنيف المنتج ونوعه. أعد اختيار المنتج من القائمة.");
                    }
                }
                if (_variants.Any(x => x.Id != _selectedId && string.Equals(x.SKU, _code.Trim(), StringComparison.OrdinalIgnoreCase)))
                    SetError("SKU", "SKU مستخدم مسبقًا.");
                if (!string.IsNullOrWhiteSpace(_barcode) && _variants.Any(x => x.Id != _selectedId && string.Equals(x.Barcode, _barcode.Trim(), StringComparison.OrdinalIgnoreCase)))
                    SetError("الباركود", "الباركود مستخدم مسبقًا.");

                ValidateDecimalField("سعر الشراء", _purchasePrice, required: true, precision: 18, scale: 2, nonNegative: true, ref missingRequired);
                ValidateDecimalField("سعر البيع", _sellingPrice, required: true, precision: 18, scale: 2, nonNegative: true, ref missingRequired);

                // An inventory item must retain at least one active variant. Check before
                // saving so users see a helpful message rather than an API exception.
                if (_mode == EditorMode.Edit && !_isActive && _selectedId.HasValue)
                {
                    var selectedVariant = _variants.FirstOrDefault(x => x.Id == _selectedId.Value);
                    if (selectedVariant is { IsActive: true } &&
                        _products.Any(x => x.Id == selectedVariant.ProductId && x.IsStockItem) &&
                        !_variants.Any(x => x.ProductId == selectedVariant.ProductId &&
                                            x.Id != selectedVariant.Id && x.IsActive))
                    {
                        SetError(ActiveAvailabilityField, LastStockVariantActivationError);
                    }
                }
                ValidateSpecializedProductFields(ref missingRequired);
                break;
        }

        if (_fieldErrors.Count == 0) return true;

        Snackbar.Error(_fieldErrors.ContainsKey(ActiveAvailabilityField)
            ? LastStockVariantActivationError
            : missingRequired
                ? "هناك بيانات إجبارية لم يتم إدخالها."
                : "توجد بيانات غير صحيحة. راجع الحقول المميزة باللون الأحمر.");
        return false;
    }

    private void ValidateSpecializedProductFields(ref bool missingRequired)
    {
        if (ShowsFrameDetails)
        {
            var hasValues = HasFrameDetailsInput();
            if (hasValues && string.IsNullOrWhiteSpace(_frameModel))
            {
                SetError("الموديل", "هذا الحقل إجباري عند إدخال تفاصيل الإطار.");
                missingRequired = true;
            }
            ValidateMaxLength("الموديل", _frameModel, 100);
            ValidateMaxLength("الخامة", _frameMaterial, 50);
            ValidateMaxLength("نوع الإطار / Rim", _frameRimType, 50);
            ValidateMaxLength("الجنس", _frameGender, 20);
            ValidateMaxLength("الشكل", _frameShape, 50);
            ValidateDecimalField("طول الذراع", _templeLength, false, 6, 2, false, ref missingRequired);
            ValidateDecimalField("مقاس الجسر", _bridgeSize, false, 6, 2, false, ref missingRequired);
            ValidateDecimalField("عرض العدسة", _lensWidth, false, 6, 2, false, ref missingRequired);
        }
        if (ShowsLensDetails)
        {
            var hasValues = HasLensDetailsInput();
            if (hasValues && string.IsNullOrWhiteSpace(_lensType))
            {
                SetError("نوع العدسة", "هذا الحقل إجباري عند إدخال تفاصيل العدسة.");
                missingRequired = true;
            }
            ValidateMaxLength("نوع العدسة", _lensType, 100);
            ValidateMaxLength("خامة العدسة", _lensMaterial, 100);
            ValidateMaxLength("الطلاء / Coating", _lensCoating, 100);
            ValidateDecimalField("معامل الانكسار", _refractiveIndex, false, 5, 3, false, ref missingRequired);
            ValidateDecimalField("SPH", _sph, false, 6, 2, false, ref missingRequired);
            ValidateDecimalField("Base Curve", _baseCurve, false, 6, 2, true, ref missingRequired);
            ValidateDecimalField("CYL", _cyl, false, 6, 2, false, ref missingRequired);
            ValidateDecimalField("Diameter", _diameter, false, 6, 2, true, ref missingRequired);
            ValidateDecimalField("ADD", _add, false, 6, 2, true, ref missingRequired);
        }
    }

    private void ValidateMaxLength(string key, string? value, int max)
    {
        if (!string.IsNullOrEmpty(value) && value.Length > max)
            SetError(key, $"الحد الأقصى {max} حرفًا.");
    }

    private void ValidateDecimalField(string key, string? value, bool required, int precision, int scale, bool nonNegative, ref bool missingRequired)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (required)
            {
                SetError(key, "هذا الحقل إجباري.");
                missingRequired = true;
            }
            return;
        }

        if (!TryParseDecimalInput(value, out var parsed))
        {
            SetError(key, "يجب إدخال قيمة رقمية صحيحة.");
            return;
        }

        if (nonNegative && parsed < 0)
        {
            SetError(key, "يجب أن تكون القيمة صفرًا أو أكبر.");
            return;
        }

        if (decimal.Round(parsed, scale, MidpointRounding.ToEven) != parsed)
        {
            SetError(key, $"يسمح بحد أقصى {scale} منازل عشرية.");
            return;
        }

        var integerDigits = precision - scale;
        var maxAbs = Pow10(integerDigits);
        if (parsed <= -maxAbs || parsed >= maxAbs)
            SetError(key, $"القيمة أكبر من الحد المسموح ({integerDigits} أرقام قبل الفاصلة)." );
    }

    private static decimal Pow10(int power)
    {
        decimal value = 1;
        for (var i = 0; i < power; i++) value *= 10;
        return value;
    }

    private bool HasFrameDetailsInput() =>
        _frameDetails.Any(x => x.ProductId == _selectedId) ||
        !string.IsNullOrWhiteSpace(_frameModel) || !string.IsNullOrWhiteSpace(_frameMaterial) ||
        !string.IsNullOrWhiteSpace(_frameRimType) || !string.IsNullOrWhiteSpace(_frameGender) ||
        !string.IsNullOrWhiteSpace(_frameShape) || !string.IsNullOrWhiteSpace(_templeLength) ||
        !string.IsNullOrWhiteSpace(_bridgeSize) || !string.IsNullOrWhiteSpace(_lensWidth);

    private bool HasLensDetailsInput() =>
        (LensDetailsVariantId is { } variantId && _lensDetails.Any(x => x.ProductVariantId == variantId)) ||
        !string.IsNullOrWhiteSpace(_lensType) || !string.IsNullOrWhiteSpace(_lensMaterial) ||
        !string.IsNullOrWhiteSpace(_lensCoating) || !string.IsNullOrWhiteSpace(_refractiveIndex) ||
        !string.IsNullOrWhiteSpace(_sph) || !string.IsNullOrWhiteSpace(_cyl) || !string.IsNullOrWhiteSpace(_add) ||
        !string.IsNullOrWhiteSpace(_baseCurve) || !string.IsNullOrWhiteSpace(_diameter) || _isPrescriptionLens;

    private string? ErrorFor(string key) => _fieldErrors.TryGetValue(key, out var error) ? error : null;
    private static string? OptionalPlaceholder(bool required) => required ? null : "(اختياري)";
    private void SetError(string key, string message) => _fieldErrors.TryAdd(key, message);
    private void ClearFieldError(string key) => _fieldErrors.Remove(key);
    private void ClearValidation() => _fieldErrors.Clear();

    private void SetField(string key, Action setter)
    {
        setter();
        ClearFieldError(key);
    }

    private void Select(Guid id)
    {
        if (IsEditing || _saving || _loading) return;
        ClearValidation();
        _selectedId = id;
        _mode = EditorMode.View;
        LoadSelectedIntoForm(id);
    }

    private void LoadSelectedIntoForm(Guid id)
    {
        var previousLensVariantId = _lensVariantId;
        ClearForm();
        switch (_section)
        {
            case ProductSection.Categories:
                if (_categories.FirstOrDefault(x => x.Id == id) is { } category)
                {
                    _code = category.Code; _name = category.Name;
                    _productTypeId = category.ProductTypeId.ToString("D"); _isActive = category.IsActive;
                }
                break;
            case ProductSection.Brands:
                if (_brands.FirstOrDefault(x => x.Id == id) is { } brand)
                {
                    _code = brand.Code; _brandName = brand.Name; _isActive = brand.IsActive;
                }
                break;
            case ProductSection.ProductTypes:
                if (_productTypes.FirstOrDefault(x => x.Id == id) is { } productType)
                {
                    _code = productType.Code; _name = productType.Name; _isActive = productType.IsActive;
                }
                break;
            case ProductSection.Units:
                if (_units.FirstOrDefault(x => x.Id == id) is { } unit)
                {
                    _code = unit.Code; _name = unit.Name; _isActive = unit.IsActive;
                }
                break;
            case ProductSection.Products:
                if (_products.FirstOrDefault(x => x.Id == id) is { } product)
                {
                    _code = product.ProductCode; _name = product.Name;
                    _categoryId = product.CategoryId.ToString("D"); _brandId = product.BrandId?.ToString("D");
                    _productTypeId = _categories.FirstOrDefault(x => x.Id == product.CategoryId)?.ProductTypeId.ToString("D");
                    _description = product.Description;
                    _isStockItem = product.IsStockItem; _isActive = product.IsActive;
                    LoadSpecializedDetails(product.Id);
                    // Preserve the inspected SKU on refresh/save; otherwise select a
                    // deterministic default, preferring an active SKU with specifications.
                    var lensVariant = _variants.Where(x => x.ProductId == product.Id)
                        .OrderByDescending(x => x.Id.ToString("D") == previousLensVariantId)
                        .ThenByDescending(x => x.IsActive && _lensDetails.Any(l => l.ProductVariantId == x.Id))
                        .ThenByDescending(x => _lensDetails.Any(l => l.ProductVariantId == x.Id))
                        .ThenByDescending(x => x.IsActive)
                        .ThenBy(x => x.SKU, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(x => x.Id)
                        .FirstOrDefault();
                    _lensVariantId = lensVariant?.Id.ToString("D");
                    if (lensVariant is not null)
                        LoadLensDetailsForVariant(lensVariant.Id);
                }
                break;
            case ProductSection.Variants:
                if (_variants.FirstOrDefault(x => x.Id == id) is { } variant)
                {
                    _code = variant.SKU; _productId = variant.ProductId.ToString("D"); _barcode = variant.Barcode;
                    if (_products.FirstOrDefault(x => x.Id == variant.ProductId) is { } variantProduct)
                    {
                        _categoryId = variantProduct.CategoryId.ToString("D");
                        _productTypeId = _categories.FirstOrDefault(x => x.Id == variantProduct.CategoryId)?.ProductTypeId.ToString("D");
                    }
                    _variantName = variant.VariantName; _color = variant.Color; _size = variant.Size;
                    _unitId = variant.UnitId?.ToString("D");
                    _purchasePrice = InventoryDisplayFormat.InputNumber(variant.PurchasePrice);
                    _sellingPrice = InventoryDisplayFormat.InputNumber(variant.SellingPrice);
                    _isActive = variant.IsActive;
                    LoadLensDetailsForVariant(variant.Id);
                }
                break;
        }
    }

    private void ClearForm()
    {
        ResetProductDialog();
        ClearValidation();
        _code = string.Empty; _name = string.Empty; _isActive = true;
        _brandName = string.Empty;
        _categoryId = null; _brandId = null;
        _productTypeId = _section == ProductSection.Variants
            ? null // Do not suggest a type until the operator chooses the parent product.
            : _productTypes.FirstOrDefault(x => x.IsActive && x.SystemKey == ProductTypeSystemKeys.Frame)?.Id.ToString("D")
              ?? _productTypes.FirstOrDefault(x => x.IsActive)?.Id.ToString("D");
        _description = null; _isStockItem = !IsServiceProductType;
        _frameModel = string.Empty; _frameMaterial = null; _frameRimType = null; _frameGender = null; _frameShape = null;
        _templeLength = null; _bridgeSize = null; _lensWidth = null;
        _lensVariantId = null;
        ClearLensFields();
        _productId = null; _barcode = null; _variantName = null; _color = null; _size = null; _unitId = PreferredUnitId;
        _purchasePrice = "0"; _sellingPrice = "0";
        _initialSku = string.Empty; _initialBarcode = null; _initialVariantName = null; _initialColor = null; _initialSize = null; _initialUnitId = PreferredUnitId;
        _initialPurchasePrice = "0"; _initialSellingPrice = "0";
    }

    private void LoadSpecializedDetails(Guid productId)
    {
        if (_frameDetails.FirstOrDefault(x => x.ProductId == productId) is { } frame)
        {
            _frameModel = frame.Model;
            _frameMaterial = frame.Material;
            _frameRimType = frame.RimType;
            _frameGender = frame.Gender;
            _frameShape = frame.Shape;
            _templeLength = FormatNullableDecimal(frame.TempleLength);
            _bridgeSize = FormatNullableDecimal(frame.BridgeSize);
            _lensWidth = FormatNullableDecimal(frame.LensWidth);
        }

    }

    private void ClearLensFields()
    {
        _lensType = string.Empty; _lensMaterial = null; _lensCoating = null; _refractiveIndex = null;
        _sph = null; _cyl = null; _add = null; _baseCurve = null; _diameter = null; _isPrescriptionLens = false;
    }

    private void SelectLensVariant(string? value)
    {
        if (_section != ProductSection.Products || _mode != EditorMode.View || _loading || _saving ||
            !_selectedId.HasValue || !Guid.TryParse(value, out var variantId) ||
            !_variants.Any(x => x.Id == variantId && x.ProductId == _selectedId.Value)) return;

        _lensVariantId = variantId.ToString("D");
        LoadLensDetailsForVariant(variantId);
    }

    private void LoadLensDetailsForVariant(Guid productVariantId)
    {
        ClearLensFields();
        if (_lensDetails.FirstOrDefault(x => x.ProductVariantId == productVariantId) is not { } lens) return;
        _lensType = lens.LensType;
        _lensMaterial = lens.Material;
        _lensCoating = lens.Coating;
        _refractiveIndex = FormatNullableDecimal(lens.RefractiveIndex);
        _sph = FormatNullableDecimal(lens.SPH);
        _cyl = FormatNullableDecimal(lens.CYL);
        _add = FormatNullableDecimal(lens.ADD);
        _baseCurve = FormatNullableDecimal(lens.BaseCurve);
        _diameter = FormatNullableDecimal(lens.Diameter);
        _isPrescriptionLens = lens.IsPrescriptionLens;
    }

    private bool SelectionExists(Guid id) => _section switch
    {
        ProductSection.Categories => _categories.Any(x => x.Id == id),
        ProductSection.Brands => _brands.Any(x => x.Id == id),
        ProductSection.ProductTypes => _productTypes.Any(x => x.Id == id),
        ProductSection.Units => _units.Any(x => x.Id == id),
        ProductSection.Products => _products.Any(x => x.Id == id),
        ProductSection.Variants => _variants.Any(x => x.Id == id),
        _ => false
    };

    private static string? CodeKindForSection(ProductSection section) => section switch
    {
        ProductSection.Categories => InventoryCodeKinds.ProductCategory,
        ProductSection.Brands => InventoryCodeKinds.Brand,
        ProductSection.ProductTypes => InventoryCodeKinds.ProductType,
        ProductSection.Units => InventoryCodeKinds.Unit,
        ProductSection.Products => InventoryCodeKinds.Product,
        ProductSection.Variants => InventoryCodeKinds.ProductVariant,
        _ => null
    };

    private async Task<string?> GetGeneratedCodeAsync(string kind)
    {
        try
        {
            return (await Inventory.GetNextCodeAsync(kind))?.Code;
        }
        catch (ApiClientException ex)
        {
            ApiFeedback.Show(ex.Error);
            return null;
        }
        catch
        {
            ApiFeedback.ShowUnexpected();
            return null;
        }
    }

    private Task OpenSpreadsheetImportAsync()
    {
        _spreadsheetImportOpen = true;
        return Task.CompletedTask;
    }

    private Task CloseSpreadsheetImportAsync()
    {
        _spreadsheetImportOpen = false;
        return Task.CompletedTask;
    }

    private async Task ReloadAfterSpreadsheetImportAsync()
    {
        _selectedId = null;
        _mode = EditorMode.Empty;
        ClearForm();
        await LoadAsync();
        if (VisibleIds.FirstOrDefault() is var first && first != Guid.Empty) Select(first);
        _page = 1;
    }

    private async Task DownloadTemplateAsync()
    {
        if (_spreadsheetBusy) return;
        _spreadsheetBusy = true;
        try
        {
            var section = CurrentSpreadsheetSection;
            var bytes = await SpreadsheetClient.TemplateAsync(section);
            await SpreadsheetDownload.SaveAsync(bytes, $"inventory-{section}-template.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        }
        catch (ApiClientException ex)
        {
            ApiFeedback.Show(ex.Error);
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            _spreadsheetBusy = false;
        }
    }

    private async Task ExportAsync()
    {
        if (_exporting) return;
        _exporting = true;
        try
        {
            var section = _section switch
            {
                ProductSection.Categories => "product-categories",
                ProductSection.Brands => "brands",
                ProductSection.ProductTypes => "product-types",
                ProductSection.Units => "units",
                ProductSection.Products => "products",
                ProductSection.Variants => "product-variants",
                _ => "products"
            };
            var bytes = await SpreadsheetClient.ExportAsync(section, new PageRequest { Search = _search });
            await SpreadsheetDownload.SaveAsync(bytes, $"inventory-{section}.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        }
        catch (ApiClientException ex)
        {
            ApiFeedback.Show(ex.Error);
        }
        catch (Exception)
        {
            ApiFeedback.ShowUnexpected();
        }
        finally
        {
            _exporting = false;
        }
    }

    private IReadOnlyList<ProductCategoryDto> FilterCategories() => _categories.Where(x => Match(_search, x.Code, x.Name)).ToArray();
    private IReadOnlyList<BrandDto> FilterBrands() => _brands.Where(x => Match(_search, x.Code, x.Name)).ToArray();
    private IReadOnlyList<ProductTypeDto> FilterProductTypes() => _productTypes.Where(x => Match(_search, x.Code, x.Name)).ToArray();
    private IReadOnlyList<UnitDto> FilterUnits() => _units.Where(x => Match(_search, x.Code, x.Name)).ToArray();
    private IReadOnlyList<ProductDto> FilterProducts() => _products.Where(x => Match(_search, x.ProductCode, x.Name, x.Description, ProductTypeNameForCategory(x.CategoryId))).ToArray();
    private IReadOnlyList<ProductVariantDto> FilterVariants() => _variants.Where(x => Match(_search, x.SKU, x.Barcode, x.VariantName, x.Color, x.Size)).ToArray();

    private static bool Match(string? search, params string?[] values)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;
        var term = search.Trim();
        return values.Any(x => x?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true);
    }

    private RenderFragment RenderEditor() => builder =>
    {
        var seq = 0;
        builder.OpenElement(seq++, "div"); builder.AddAttribute(seq++, "class", "inv-form-grid");
        switch (_section)
        {
            case ProductSection.Categories: RenderCategoryEditor(builder, ref seq); break;
            case ProductSection.Brands: RenderBrandEditor(builder, ref seq); break;
            case ProductSection.ProductTypes: RenderProductTypeEditor(builder, ref seq); break;
            case ProductSection.Units: RenderUnitEditor(builder, ref seq); break;
            case ProductSection.Products: RenderProductEditor(builder, ref seq); break;
            case ProductSection.Variants: RenderVariantEditor(builder, ref seq); break;
        }
        builder.CloseElement();
    };

    private void RenderCategoryEditor(RenderTreeBuilder b, ref int s)
    {
        AddText(b, ref s, "الكود", _code, v => _code = v, () => _code, (!IsEditing || _saving), true, 32);
        AddText(b, ref s, "الاسم", _name, v => _name = v, () => _name, (!IsEditing || _saving), true, 100);
        AddSelect(b, ref s, "نوع المنتج", _productTypeId, SetProductType, () => _productTypeId, ProductTypeOptions, true);
        AddActive(b, ref s);
    }

    private void RenderBrandEditor(RenderTreeBuilder b, ref int s)
    {
        AddText(b, ref s, "الكود", _code, v => _code = v, () => _code, (!IsEditing || _saving), true, 32);
        AddText(b, ref s, "اسم العلامة", _brandName, v => _brandName = v, () => _brandName, (!IsEditing || _saving), true, 100);
        AddActive(b, ref s);
    }

    private void RenderProductTypeEditor(RenderTreeBuilder b, ref int s)
    {
        AddText(b, ref s, "الكود", _code, v => _code = v.ToUpperInvariant(), () => _code, (!IsEditing || _saving), true, 32);
        AddText(b, ref s, "الاسم", _name, v => _name = v, () => _name, (!IsEditing || _saving), true, 100);
        AddActive(b, ref s);
    }

    private void RenderUnitEditor(RenderTreeBuilder b, ref int s)
    {
        AddText(b, ref s, "كود الوحدة", _code, v => _code = v, () => _code, (!IsEditing || _saving), true, 32);
        AddText(b, ref s, "اسم الوحدة", _name, v => _name = v, () => _name, (!IsEditing || _saving), true, 100);
        AddActive(b, ref s);
    }

    private void RenderProductEditor(RenderTreeBuilder b, ref int s)
    {
        AddText(b, ref s, "كود المنتج", _code, v => _code = v, () => _code, (!IsEditing || _saving), true, 32);
        AddText(b, ref s, "اسم المنتج", _name, v => _name = v, () => _name, (!IsEditing || _saving), true, 200);
        AddSelect(b, ref s, "نوع المنتج", _productTypeId, SetProductType, () => _productTypeId, ProductTypeOptions, true);
        AddSelect(b, ref s, "التصنيف", _categoryId, SetProductCategory, () => _categoryId, CategoryOptions.Where(x => !string.IsNullOrEmpty(x.Value)).ToArray(), true);
        AddSelect(b, ref s, "العلامة التجارية", _brandId, v => _brandId = v, () => _brandId, BrandOptions);
        AddText(b, ref s, "الوصف", _description, v => _description = v, () => _description, (!IsEditing || _saving), false, 1000);
    }

    private RenderFragment RenderProductOptions() => b =>
    {
        var s = 0;
        AddCheckbox(b, ref s, "يُخزَّن هذا المنتج", _isStockItem, SetStockItem, forceDisabled: IsServiceProductType, asSwitch: true);
        AddActive(b, ref s, asSwitch: true);
    };

    private void RenderVariantEditor(RenderTreeBuilder b, ref int s)
    {
        // Choose the parent first. Type and category are read-only context derived
        // from that product; they must not block or empty the product picker.
        AddSelect(b, ref s, "المنتج", _productId, SetVariantProduct, () => _productId,
            ProductOptions, true, _mode != EditorMode.Create);
        AddText(b, ref s, "رمز الصنف (SKU)", _code, v => _code = v, () => _code, (!IsEditing || _saving), true, 64);
        AddText(b, ref s, "الباركود", _barcode, v => _barcode = v, () => _barcode, (!IsEditing || _saving), false, 64);
        AddText(b, ref s, "اسم الصنف عند البيع", _variantName, v => _variantName = v, () => _variantName, (!IsEditing || _saving), false, 100);
        AddSuggestion(b, ref s, "اللون", _color, v => _color = v, ColorSuggestions, 50);
        AddSuggestion(b, ref s, "المقاس", _size, v => _size = v, SizeSuggestions, 50);
        AddSelect(b, ref s, "الوحدة", _unitId, v => _unitId = v, () => _unitId, UnitOptions);
        AddText(b, ref s, "سعر الشراء", _purchasePrice, v => _purchasePrice = v, () => _purchasePrice, (!IsEditing || _saving), true);
        AddText(b, ref s, "سعر البيع", _sellingPrice, v => _sellingPrice = v, () => _sellingPrice, (!IsEditing || _saving), true);
        AddActive(b, ref s);
    }

    private void SetProductType(string? value)
    {
        if (!string.Equals(_productTypeId, value, StringComparison.OrdinalIgnoreCase))
        {
            _categoryId = null;
            _productId = null;
        }
        _productTypeId = value;
        var availableCategories = _categories.Where(x => x.IsActive && x.ProductTypeId.ToString("D") == value).ToArray();
        if (_mode == EditorMode.Create && availableCategories.Length == 1)
            _categoryId = availableCategories[0].Id.ToString("D");
        if (IsServiceProductType)
        {
            _isStockItem = false;
        }
    }

    private void SetProductCategory(string? value)
    {
        if (!string.Equals(_categoryId, value, StringComparison.OrdinalIgnoreCase))
            _productId = null;

        _categoryId = value;
        if (Guid.TryParse(value, out var categoryId))
            _productTypeId = _categories.FirstOrDefault(x => x.Id == categoryId)?.ProductTypeId.ToString("D") ?? _productTypeId;
    }

    private void SetVariantProduct(string? value)
    {
        _productId = value;
        if (!Guid.TryParse(value, out var productId))
            return;

        var product = _products.FirstOrDefault(x => x.Id == productId);
        if (product is null)
            return;

        _categoryId = product.CategoryId.ToString("D");
        _productTypeId = _categories.FirstOrDefault(x => x.Id == product.CategoryId)?.ProductTypeId.ToString("D") ?? _productTypeId;
        if (_mode == EditorMode.Create && string.IsNullOrWhiteSpace(_unitId))
            _unitId = _variants.FirstOrDefault(x => x.ProductId == productId && x.UnitId.HasValue)?.UnitId?.ToString("D") ?? PreferredUnitId;
    }

    private void SetStockItem(bool value)
    {
        if (IsServiceProductType)
        {
            _isStockItem = false;
            return;
        }
        _isStockItem = value;
    }

    private void ValidateInitialVariant(ref bool missingRequired)
    {
        if (string.IsNullOrWhiteSpace(_initialSku))
        {
            SetError(InitialSkuField, "هذا الحقل إجباري للمنتج المخزني.");
            missingRequired = true;
        }
        else if (_initialSku.Length > 64) SetError(InitialSkuField, "الحد الأقصى 64 حرفًا.");
        else if (_variants.Any(x => string.Equals(x.SKU, _initialSku.Trim(), StringComparison.OrdinalIgnoreCase))) SetError(InitialSkuField, "SKU مستخدم مسبقًا.");

        if (!string.IsNullOrWhiteSpace(_initialBarcode) && _variants.Any(x => string.Equals(x.Barcode, _initialBarcode.Trim(), StringComparison.OrdinalIgnoreCase)))
            SetError(InitialBarcodeField, "الباركود مستخدم مسبقًا.");

        ValidateDecimalField(InitialPurchasePriceField, _initialPurchasePrice, true, 18, 2, true, ref missingRequired);
        ValidateDecimalField(InitialSellingPriceField, _initialSellingPrice, true, 18, 2, true, ref missingRequired);
    }

    private int ProductVariantCount(Guid productId) => _variants.Count(x => x.ProductId == productId);
    private string ProductInventoryStatus(ProductDto product)
    {
        if (!product.IsStockItem) return "غير مخزني";

        var variants = _variants.Where(x => x.ProductId == product.Id).ToArray();
        if (variants.Length == 0) return "بدون صنف قابل للتخزين";

        var activeVariantIds = variants.Where(x => x.IsActive).Select(x => x.Id).ToHashSet();
        if (activeVariantIds.Count == 0) return "بدون صنف فعال";

        var balances = _balances.Where(x => activeVariantIds.Contains(x.ProductVariantId)).ToArray();
        if (balances.Length == 0) return "بدون حركة مخزنية";
        return balances.Any(x => x.OnHandQuantity > 0m) ? "يوجد مخزون" : "رصيد صفري";
    }

    private void AddActive(RenderTreeBuilder b, ref int s, bool asSwitch = false) =>
        AddCheckbox(b, ref s, ActiveAvailabilityField, _isActive,
            v => SetField(ActiveAvailabilityField, () => _isActive = v),
            _mode == EditorMode.Create, ActiveAvailabilityField, asSwitch);

    private void AddText(RenderTreeBuilder b, ref int s, string label, string? value, Action<string> changed, Expression<Func<string?>> expression, bool disabled, bool required = false, int? maxLength = null)
    {
        b.OpenComponent<OAS.UiLib.Components.Inputs.UiInputText>(s++);
        b.AddAttribute(s++, "Label", label); b.AddAttribute(s++, "Value", value ?? string.Empty);
        var validationKey = label switch { "رمز الصنف (SKU)" => "SKU", "اسم المنتج" or "اسم الوحدة" => "الاسم", "كود الوحدة" => "الكود", _ => label };
        b.AddAttribute(s++, "ValueChanged", EventCallback.Factory.Create<string?>(this, v => SetField(validationKey, () => changed(v ?? string.Empty))));
        b.AddAttribute(s++, "ValueExpression", expression);
        b.AddAttribute(s++, "Disabled", disabled); b.AddAttribute(s++, "Required", required); b.AddAttribute(s++, "Size", ControlSize.Small);
        b.AddAttribute(s++, "ErrorText", ErrorFor(validationKey));
        if (!required) b.AddAttribute(s++, "Placeholder", "(اختياري)");
        if (maxLength.HasValue) b.AddAttribute(s++, "MaxLength", maxLength.Value);
        b.CloseComponent();
    }

    private void AddSuggestion(RenderTreeBuilder b, ref int s, string label, string? value, Action<string?> changed, IReadOnlyList<string> suggestions, int maxLength)
    {
        b.OpenComponent<OAS.Client.Inventory.Components.InventorySuggestedInput>(s++);
        b.AddAttribute(s++, "UseAngleDownIcon", true);
        b.AddAttribute(s++, "Label", label);
        b.AddAttribute(s++, "Value", value);
        b.AddAttribute(s++, "Suggestions", suggestions);
        b.AddAttribute(s++, "MaxLength", maxLength);
        b.AddAttribute(s++, "Disabled", !IsEditing || _saving);
        b.AddAttribute(s++, "ValueChanged", EventCallback.Factory.Create<string?>(this, v => SetField(label, () => changed(v))));
        b.CloseComponent();
    }

    private void AddSelect(RenderTreeBuilder b, ref int s, string label, string? value, Action<string?> changed, Expression<Func<string?>> expression, IReadOnlyList<UiSelectOption> options, bool required = false, bool forceDisabled = false)
    {
        b.OpenComponent<OAS.UiLib.Components.Inputs.UiSearchableSelect>(s++);
        b.AddAttribute(s++, "InlineDropdown", true);
        b.AddAttribute(s++, "UseAngleDownIcon", true);
        b.AddAttribute(s++, "Label", label); b.AddAttribute(s++, "Value", value ?? string.Empty);
        b.AddAttribute(s++, "ValueChanged", EventCallback.Factory.Create<string?>(this, v => SetField(label, () => changed(v))));
        b.AddAttribute(s++, "ValueExpression", expression);
        b.AddAttribute(s++, "Options", options.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToArray());
        b.AddAttribute(s++, "Placeholder", required ? "اختر..." : "(اختياري)");
        b.AddAttribute(s++, "Disabled", (!IsEditing || _saving) || forceDisabled);
        b.AddAttribute(s++, "Required", required); b.AddAttribute(s++, "Size", ControlSize.Small);
        b.AddAttribute(s++, "ErrorText", ErrorFor(label));
        if (_section == ProductSection.Variants && label == "المنتج")
            b.AddAttribute(s++, "EmptyText", _products.Any(x => x.IsActive)
                ? "لا توجد منتجات مطابقة للبحث."
                : "لا توجد منتجات نشطة. أضف منتجًا أو فعّل منتجًا من صفحة «المنتجات».");
        b.CloseComponent();
    }

    private void AddCheckbox(RenderTreeBuilder b, ref int s, string label, bool value, Action<bool> changed,
        bool forceDisabled = false, string? errorKey = null, bool asSwitch = false)
    {
        b.OpenComponent(s++, asSwitch
            ? typeof(OAS.UiLib.Components.Inputs.UiSwitch)
            : typeof(OAS.UiLib.Components.Inputs.UiCheckbox));
        b.AddAttribute(s++, "Label", label); b.AddAttribute(s++, "Value", value);
        b.AddAttribute(s++, "ValueChanged", EventCallback.Factory.Create<bool>(this, changed));
        b.AddAttribute(s++, "Disabled", (!IsEditing || _saving) || forceDisabled);
        if (errorKey is not null) b.AddAttribute(s++, "ErrorText", ErrorFor(errorKey));
        b.CloseComponent();
    }

    private string ProductName(Guid id) => _products.FirstOrDefault(x => x.Id == id)?.Name ?? "—";
    private string ProductTypeName(Guid id) => _productTypes.FirstOrDefault(x => x.Id == id)?.Name ?? "—";
    private string ProductTypeNameForCategory(Guid categoryId)
    {
        var category = _categories.FirstOrDefault(x => x.Id == categoryId);
        return category is null ? "—" : ProductTypeName(category.ProductTypeId);
    }
    private static string StatusText(bool active) => active ? "نشط" : "غير نشط";
    private static Guid? ParseGuid(string? value) => Guid.TryParse(value, out var id) ? id : null;
    private static decimal? ParseNullableDecimal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return TryParseDecimalInput(value, out var parsed) ? parsed : null;
    }

    private static bool TryParseDecimalInput(string? value, out decimal parsed)
    {
        if (decimal.TryParse(value, NumberStyles.Number, CultureInfo.CurrentCulture, out parsed)) return true;
        return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed);
    }

    private static string? FormatNullableDecimal(decimal? value) => value.HasValue ? InventoryDisplayFormat.InputNumber(value.Value) : null;
    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
