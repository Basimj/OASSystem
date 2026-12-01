namespace OAS.Client.Inventory.Pages;

public partial class ProductsPage
{
    private enum ProductDialog { None, InitialVariant, Frame, Lens }
    private ProductDialog _productDialog;
    private Action? _restoreProductDialog;

    private static readonly string[] InitialDialogFields = [InitialSkuField, InitialBarcodeField, InitialPurchasePriceField, InitialSellingPriceField];
    private static readonly string[] FrameDialogFields = [FrameModelField, FrameMaterialField, FrameRimField, FrameGenderField, FrameShapeField, TempleLengthField, BridgeSizeField, LensWidthField];
    private static readonly string[] LensDialogFields = [LensTypeField, LensMaterialField, LensCoatingField, RefractiveIndexField, SphField, CylField, AddField, BaseCurveField, DiameterField];

    private string ProductDialogTitle => _productDialog switch
    {
        ProductDialog.InitialVariant => "بيانات الصنف الأول",
        ProductDialog.Frame => "مواصفات الإطار",
        ProductDialog.Lens => "مواصفات العدسة",
        _ => string.Empty
    };
    private string ProductDialogIcon => _productDialog switch
    {
        ProductDialog.InitialVariant => "fa-solid fa-barcode",
        ProductDialog.Frame => "fa-solid fa-glasses",
        _ => "fa-solid fa-eye"
    };

    private void OpenProductDialog(ProductDialog dialog)
    {
        if (_section != ProductSection.Products || _saving || _loading || _productDialog != ProductDialog.None ||
            _mode == EditorMode.Empty ||
            (dialog == ProductDialog.InitialVariant && !ShowInitialVariantSection) ||
            (dialog == ProductDialog.Frame && !ShowsFrameDetails) ||
            (dialog == ProductDialog.Lens && !ShowsLensSection)) return;

        // The dialog edits the existing unsaved editor fields; cancel restores the exact snapshot.
        var initial = (_initialSku, _initialBarcode, _initialVariantName, _initialColor, _initialSize, _initialUnitId, _initialPurchasePrice, _initialSellingPrice);
        var frame = (_frameModel, _frameMaterial, _frameRimType, _frameGender, _frameShape, _templeLength, _bridgeSize, _lensWidth);
        var lens = (_lensVariantId, _lensType, _lensMaterial, _lensCoating, _refractiveIndex, _sph, _cyl, _add, _baseCurve, _diameter, _isPrescriptionLens);
        var errors = _fieldErrors.ToArray();
        _restoreProductDialog = () =>
        {
            (_initialSku, _initialBarcode, _initialVariantName, _initialColor, _initialSize, _initialUnitId, _initialPurchasePrice, _initialSellingPrice) = initial;
            (_frameModel, _frameMaterial, _frameRimType, _frameGender, _frameShape, _templeLength, _bridgeSize, _lensWidth) = frame;
            (_lensVariantId, _lensType, _lensMaterial, _lensCoating, _refractiveIndex, _sph, _cyl, _add, _baseCurve, _diameter, _isPrescriptionLens) = lens;
            _fieldErrors.Clear();
            foreach (var error in errors) _fieldErrors.Add(error.Key, error.Value);
        };
        _productDialog = dialog;
    }

    private void ApplyProductDialog()
    {
        if (!IsEditing) { ResetProductDialog(); return; }
        var fields = _productDialog switch
        {
            ProductDialog.InitialVariant => InitialDialogFields,
            ProductDialog.Frame => FrameDialogFields,
            ProductDialog.Lens => LensDialogFields,
            _ => Array.Empty<string>()
        };
        foreach (var field in fields) ClearFieldError(field);
        var missing = false;
        if (_productDialog == ProductDialog.InitialVariant) ValidateInitialVariant(ref missing);
        else ValidateSpecializedProductFields(ref missing);
        if (fields.Any(_fieldErrors.ContainsKey)) return;
        ResetProductDialog();
    }

    private void CancelProductDialog()
    {
        // Browsing a different lens SKU in view mode is not an edit; keep that selection.
        if (IsEditing) _restoreProductDialog?.Invoke();
        ResetProductDialog();
    }

    private void ResetProductDialog()
    {
        _productDialog = ProductDialog.None;
        _restoreProductDialog = null;
    }

    private void OpenProductDialogForErrors()
    {
        if (_section != ProductSection.Products) return;
        if (ShowInitialVariantSection && InitialDialogFields.Any(_fieldErrors.ContainsKey)) OpenProductDialog(ProductDialog.InitialVariant);
        else if (ShowsFrameDetails && FrameDialogFields.Any(_fieldErrors.ContainsKey)) OpenProductDialog(ProductDialog.Frame);
        else if (ShowsLensDetails && LensDialogFields.Any(_fieldErrors.ContainsKey)) OpenProductDialog(ProductDialog.Lens);
    }
}
