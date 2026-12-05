using OAS.Client.Sales.Common;
using OAS.Contracts.Inventory.Products;
using OAS.Contracts.Sales.CustomerOrders;
using OAS.Contracts.Sales.Enums;
using OAS.Contracts.Sales.Prescriptions;
using OAS.Contracts.Sales.SalesInvoices;
using OAS.UiLib.Core.Models.Sales;

namespace OAS.Client.Sales.Mapping;

public static class SalesUiMapper
{
    public static UiPrescriptionFormModel ToUi(PrescriptionDto dto) => new()
    {
        Id = dto.Id,
        PrescriptionCode = dto.PrescriptionCode,
        CustomerId = dto.CustomerId.ToString(),
        CustomerDisplay = Display(dto.CustomerCode, dto.CustomerName),
        PrescriptionDate = dto.PrescriptionDate,
        Status = dto.Status.ToString(),
        StatusText = SalesArabicPresenter.PrescriptionStatusText(dto.Status),
        PrescribedBy = dto.PrescribedBy,
        ClinicName = dto.ClinicName,
        Notes = dto.Notes,
        IsActive = dto.IsActive,
        RowVersion = dto.RowVersion,
        Revisions = dto.Revisions.Select(ToUi).ToList()
    };

    public static UiPrescriptionRevisionModel ToUi(PrescriptionRevisionDto dto) => new()
    {
        Id = dto.Id,
        RevisionNumber = dto.RevisionNumber,
        IsActive = dto.IsActive, PrescriptionDate = dto.PrescriptionDate,
        PrescribedBy = dto.PrescribedBy, ClinicName = dto.ClinicName, Notes = dto.Notes,
        CancellationReason = dto.CancellationReason, CancelledAtUtc = dto.CancelledAtUtc, CancelledBy = dto.CancelledBy,
        EffectiveDate = dto.EffectiveDate,
        Reason = dto.Reason,
        IsCurrent = dto.IsCurrent,
        RowVersion = dto.RowVersion,
        Eyes = dto.EyeDetails.Select(x => new UiPrescriptionEyeModel
        {
            Eye = x.Eye.ToString(),
            EyeText = SalesArabicPresenter.EyeText(x.Eye),
            SPH = x.SPH,
            CYL = x.CYL,
            Axis = x.Axis,
            ADD = x.ADD,
            Prism = x.Prism,
            PrismBase = (x.PrismBase ?? PrismBaseDirection.None).ToString(),
            PD = x.PD,
            MonocularPD = x.MonocularPD,
            VA = x.VA,
            FittingHeight = x.FittingHeight,
            Notes = x.Notes
        }).ToList()
    };

    public static UiCustomerOrderFormModel ToUi(CustomerOrderDto dto) => new()
    {
        Id = dto.Id,
        OrderCode = dto.OrderCode,
        CustomerId = dto.CustomerId.ToString(),
        CustomerCode = dto.CustomerCode ?? string.Empty,
        CustomerDisplay = Display(dto.CustomerCode, dto.CustomerName),
        PrescriptionRevisionId = dto.PrescriptionRevisionId?.ToString() ?? string.Empty,
        PrescriptionCode = dto.PrescriptionCode ?? string.Empty,
        PrescriptionDisplay = PrescriptionDisplay(dto.PrescriptionCode, dto.PrescriptionRevisionNumber),
        OrderDate = dto.OrderDate,
        RequiredDate = dto.RequiredDate,
        Status = dto.Status.ToString(),
        StatusText = SalesArabicPresenter.OrderStatusText(dto.Status),
        CurrencyId = dto.CurrencyId.ToString(),
        CurrencyCode = dto.CurrencyCodeSnapshot,
        CurrencyDisplay = dto.CurrencyCodeSnapshot,
        CurrencyDecimalPlaces = dto.CurrencyDecimalPlacesSnapshot,
        ExchangeRate = dto.ExchangeRate,
        TaxCalculationMode = dto.TaxCalculationMode.ToString(),
        PaymentTermType = dto.PaymentTermType.ToString(),
        PaymentPlan = dto.PaymentPlan.ToString(),
        PaymentTermDays = dto.PaymentTermDaysSnapshot,
        Subtotal = dto.Subtotal,
        DiscountAmount = dto.DiscountAmount,
        TaxAmount = dto.TaxAmount,
        TotalAmount = dto.TotalAmount,
        HeaderDiscountAmount = dto.HeaderDiscountAmount,
        HeaderDiscountApproved = dto.HeaderDiscountApprovedAtUtc.HasValue,
        HeaderDiscountType = dto.HeaderDiscountType.ToString(),
        HeaderDiscountValue = dto.HeaderDiscountValue,
        Notes = dto.Notes,
        RowVersion = dto.RowVersion,
        Lines = dto.Lines.OrderBy(x => x.LineNumber).Select(ToUi).ToList()
    };

    public static UiSalesInvoiceFormModel ToUi(SalesInvoiceDto dto) => new()
    {
        Id = dto.Id,
        InvoiceCode = dto.InvoiceCode,
        CustomerId = dto.CustomerId.ToString(),
        CustomerCode = dto.CustomerCode ?? string.Empty,
        CustomerDisplay = Display(dto.CustomerCode, dto.CustomerName),
        SalesEmployeeId = dto.SalesEmployeeId?.ToString() ?? string.Empty,
        SalesEmployeeDisplay = dto.SalesEmployeeName ?? (dto.SalesEmployeeId.HasValue ? "موظف المبيعات المحدد" : null),
        CustomerOrderId = dto.CustomerOrderId?.ToString() ?? string.Empty,
        CustomerOrderDisplay = dto.CustomerOrderCode,
        PrescriptionRevisionId = dto.PrescriptionRevisionId?.ToString() ?? string.Empty,
        PrescriptionCode = dto.PrescriptionCode ?? string.Empty,
        PrescriptionDisplay = PrescriptionDisplay(dto.PrescriptionCode, dto.PrescriptionRevisionNumber),
        InvoiceDate = dto.InvoiceDate,
        PostingDate = dto.PostingDate,
        DueDate = dto.DueDate,
        Status = dto.Status.ToString(),
        StatusText = SalesArabicPresenter.InvoiceStatusText(dto.Status),
        CurrencyId = dto.CurrencyId.ToString(),
        CurrencyCode = dto.CurrencyCodeSnapshot,
        CurrencyDisplay = dto.CurrencyCodeSnapshot,
        CurrencyDecimalPlaces = dto.CurrencyDecimalPlacesSnapshot,
        BaseCurrencyDecimalPlaces = dto.BaseCurrencyDecimalPlacesSnapshot,
        ExchangeRate = dto.ExchangeRate,
        TaxCalculationMode = dto.TaxCalculationMode.ToString(),
        PaymentTermType = dto.PaymentTermType.ToString(),
        PaymentPlan = dto.PaymentPlan.ToString(),
        PaymentTermDays = dto.PaymentTermDaysSnapshot,
        Subtotal = dto.Subtotal,
        DiscountAmount = dto.DiscountAmount,
        HeaderDiscountAmount = dto.HeaderDiscountAmount,
        HeaderDiscountType = dto.HeaderDiscountType.ToString(),
        HeaderDiscountValue = dto.HeaderDiscountValue,
        TaxAmount = dto.TaxAmount,
        TotalAmount = dto.TotalAmount,
        PaidAmount = dto.PaymentSummary.PaidAmount,
        ReturnedAmount = dto.PaymentSummary.ReturnedAmount,
        OutstandingAmount = dto.PaymentSummary.OutstandingAmount,
        JournalEntryId = dto.JournalEntryId,
        JournalEntryNumber = dto.JournalEntryNumber,
        Description = dto.Description,
        RowVersion = dto.RowVersion,
        Lines = dto.Lines.OrderBy(x => x.LineNumber).Select(ToUi).ToList()
    };

    private static UiSalesLineModel ToUi(CustomerOrderLineDto x) => new()
    {
        Id = x.Id,
        GroupId = x.GroupId,
        LineNumber = x.LineNumber,
        LineType = x.LineType.ToString(),
        ProductTypeId = ResolveProductTypeId(x.ProductTypeId, x.LineType),
        ProductTypeDisplay = ResolveProductTypeDisplay(x.ProductTypeCode, x.ProductTypeName, x.LineType),
        ProductTypeSystemKey = ResolveProductTypeSystemKey(x.ProductTypeSystemKey, x.LineType),
        ProductIsStockItem = x.ProductIsStockItem,
        ProductIsPrescriptionLens = x.ProductIsPrescriptionLens,
        ProductCategoryId = x.ProductCategoryId?.ToString() ?? string.Empty,
        ProductCategoryDisplay = Display(x.ProductCategoryCode, x.ProductCategoryName),
        ProductVariantId = x.ProductVariantId?.ToString() ?? string.Empty,
        InvoiceProductId = x.ProductId?.ToString() ?? string.Empty,
        ProductDisplay = x.LineType == SalesLineType.Lens ? x.ProductDefinitionName ?? x.ProductName ?? x.DescriptionSnapshot : Display(x.ProductCode, x.ProductName) ?? x.DescriptionSnapshot,
        ProductCodeSnapshot = x.ProductCode,
        ProductNameSnapshot = x.ProductName,
        WarehouseId = x.WarehouseId?.ToString() ?? string.Empty,
        WarehouseDisplay = Display(x.WarehouseCode, x.WarehouseName),
        Description = x.DescriptionSnapshot,
        Quantity = x.Quantity,
        BaseUnitPrice = x.BaseUnitPrice,
        ActualUnitPrice = x.ActualUnitPrice,
        DiscountType = x.DiscountType.ToString(),
        DiscountValue = x.DiscountValue,
        DiscountAmount = x.DiscountAmount,
        TaxRate = x.TaxRate,
        TaxAmount = x.TaxAmount,
        NetAmount = x.NetAmount,
        FinalAmount = x.FinalAmount,
        PrescriptionRevisionId = x.PrescriptionRevisionId?.ToString() ?? string.Empty,
        PrescriptionRevisionDisplay = PrescriptionDisplay(x.PrescriptionCode, x.PrescriptionRevisionNumber),
        PrescriptionEye = x.OpticalSnapshot?.Eye.ToString() ?? x.PrescriptionEye?.ToString() ?? string.Empty,
        PrescriptionRequired = x.ProductIsPrescriptionLens ?? (x.PrescriptionRevisionId.HasValue || x.PrescriptionEye.HasValue || x.OpticalSnapshot is not null),
        OpticalMeasurementSource = x.OpticalSnapshot?.MeasurementSource.ToString() ?? "StoredPrescription",
        SPH = x.OpticalSnapshot?.SPH,
        CYL = x.OpticalSnapshot?.CYL,
        Axis = x.OpticalSnapshot?.Axis,
        ADD = x.OpticalSnapshot?.ADD,
        Prism = x.OpticalSnapshot?.Prism,
        PrismBase = x.OpticalSnapshot?.PrismBase?.ToString() ?? "None",
        PD = x.OpticalSnapshot?.PD,
        MonocularPD = x.OpticalSnapshot?.MonocularPD,
        VA = x.OpticalSnapshot?.VA,
        FittingHeight = x.OpticalSnapshot?.FittingHeight,
        LensSPH = x.LensSPH,
        LensCYL = x.LensCYL,
        LensADD = x.LensADD,
        LensTypeSnapshot = x.OpticalSnapshot?.LensTypeSnapshot,
        LensMaterialSnapshot = x.OpticalSnapshot?.MaterialSnapshot,
        LensCoatingSnapshot = x.OpticalSnapshot?.CoatingSnapshot,
        LensRefractiveIndexSnapshot = x.OpticalSnapshot?.RefractiveIndexSnapshot,
        RequiresProduction = x.RequiresProduction,
        Notes = x.Notes,
        RowVersion = x.RowVersion
    };

    private static UiSalesLineModel ToInvoiceDraftLineFromOrder(CustomerOrderLineDto x)
    {
        var line = ToUi(x);
        line.Id = null;
        line.CustomerOrderLineId = x.Id;
        line.RowVersion = string.Empty;
        return line;
    }

    private static UiSalesLineModel ToUi(SalesInvoiceLineDto x) => new()
    {
        Id = x.Id,
        CustomerOrderLineId = x.CustomerOrderLineId,
        GroupId = x.GroupId,
        LineNumber = x.LineNumber,
        LineType = x.LineType.ToString(),
        ProductTypeId = ResolveProductTypeId(x.ProductTypeId, x.LineType),
        ProductTypeDisplay = x.ProductTypeName ?? ResolveProductTypeDisplay(x.ProductTypeCode, x.ProductTypeName, x.LineType),
        ProductTypeSystemKey = ResolveProductTypeSystemKey(x.ProductTypeSystemKey, x.LineType),
        ProductIsStockItem = x.ProductIsStockItem,
        ProductIsPrescriptionLens = x.ProductIsPrescriptionLens,
        ProductCategoryId = x.ProductCategoryId?.ToString() ?? string.Empty,
        ProductCategoryDisplay = Display(x.ProductCategoryCode, x.ProductCategoryName),
        ProductVariantId = x.ProductVariantId?.ToString() ?? string.Empty,
        InvoiceProductId = x.ProductId?.ToString() ?? string.Empty,
        InvoiceResolvedVariantId = x.LineType == SalesLineType.Lens ? x.ProductVariantId?.ToString() ?? string.Empty : string.Empty,
        ProductDisplay = x.LineType == SalesLineType.Lens ? x.ProductName ?? x.ProductNameSnapshot : Display(x.ProductCodeSnapshot, x.ProductNameSnapshot) ?? x.ProductNameSnapshot,
        WarehouseId = x.WarehouseId?.ToString() ?? string.Empty,
        WarehouseDisplay = x.WarehouseName ?? x.WarehouseCode,
        ProductCodeSnapshot = x.ProductCodeSnapshot,
        ProductNameSnapshot = x.ProductNameSnapshot,
        UnitSnapshot = x.UnitSnapshot,
        Description = x.DescriptionSnapshot,
        Quantity = x.Quantity,
        BaseUnitPrice = x.BaseUnitPrice,
        ActualUnitPrice = x.ActualUnitPrice,
        DiscountType = x.DiscountType.ToString(),
        DiscountValue = x.DiscountValue,
        DiscountAmount = x.DiscountAmount,
        TaxRate = x.TaxRate,
        TaxAmount = x.TaxAmount,
        NetAmount = x.NetAmount,
        FinalAmount = x.FinalAmount,
        UnitCostSnapshot = x.UnitCostSnapshot,
        TotalCostSnapshot = x.TotalCostSnapshot,
        PrescriptionRevisionId = x.PrescriptionRevisionId?.ToString() ?? string.Empty,
        PrescriptionRevisionDisplay = PrescriptionDisplay(x.PrescriptionCode, x.PrescriptionRevisionNumber),
        PrescriptionEye = x.PrescriptionSnapshot?.Eye.ToString() ?? x.PrescriptionEye?.ToString() ?? string.Empty,
        PrescriptionRequired = x.ProductIsPrescriptionLens ?? (x.PrescriptionRevisionId.HasValue || x.PrescriptionEye.HasValue || x.PrescriptionSnapshot is not null),
        OpticalMeasurementSource = x.PrescriptionSnapshot is { PrescriptionRevisionId: null } ? "Manual" : "StoredPrescription",
        SPH = x.PrescriptionSnapshot?.SPH,
        CYL = x.PrescriptionSnapshot?.CYL,
        Axis = x.PrescriptionSnapshot?.Axis,
        ADD = x.PrescriptionSnapshot?.ADD,
        Prism = x.PrescriptionSnapshot?.Prism,
        PrismBase = x.PrescriptionSnapshot?.PrismBase?.ToString() ?? "None",
        PD = x.PrescriptionSnapshot?.PD,
        MonocularPD = x.PrescriptionSnapshot?.MonocularPD,
        VA = x.PrescriptionSnapshot?.VA,
        FittingHeight = x.PrescriptionSnapshot?.FittingHeight,
        LensSPH = x.LensSPH,
        LensCYL = x.LensCYL,
        LensADD = x.LensADD,
        RequiresProduction = x.RequiresProduction,
        Notes = x.Notes,
        RowVersion = x.RowVersion
    };

    public static CreatePrescriptionRequest ToCreate(
        UiPrescriptionFormModel m,
        UiPrescriptionRevisionModel initialRevision) =>
        new(
            m.PrescriptionCode,
            Guid.Parse(m.CustomerId),
            m.PrescriptionDate ?? DateOnly.FromDateTime(DateTime.Today),
            m.PrescribedBy,
            m.ClinicName,
            m.Notes,
            new CreatePrescriptionInitialRevisionRequest(
                initialRevision.EffectiveDate ?? DateOnly.FromDateTime(DateTime.Today),
                initialRevision.Reason,
                initialRevision.Eyes.Select(ToEyeRequest).ToArray()));

    public static UpdatePrescriptionRequest ToUpdate(UiPrescriptionFormModel m) =>
        new(m.PrescriptionDate ?? DateOnly.FromDateTime(DateTime.Today), m.PrescribedBy, m.ClinicName, m.Notes, m.RowVersion);

    public static CreatePrescriptionRevisionRequest ToRevisionRequest(
        UiPrescriptionRevisionModel m,
        string prescriptionRowVersion) =>
        new(
            m.EffectiveDate ?? DateOnly.FromDateTime(DateTime.Today),
            m.Reason,
            m.Eyes.Select(ToEyeRequest).ToArray(),
            prescriptionRowVersion)
        {
            PrescriptionDate = m.PrescriptionDate, PrescribedBy = m.PrescribedBy,
            ClinicName = m.ClinicName, Notes = m.Notes
        };

    private static PrescriptionEyeDetailRequest ToEyeRequest(UiPrescriptionEyeModel x) =>
        new(
            Parse<EyeSide>(x.Eye, EyeSide.RightOD),
            x.SPH,
            x.CYL,
            x.Axis,
            x.ADD,
            x.Prism,
            ParseNullable<PrismBaseDirection>(x.PrismBase),
            x.PD,
            x.MonocularPD,
            x.VA,
            x.FittingHeight,
            x.Notes);

    public static CreateCustomerOrderRequest ToCreate(UiCustomerOrderFormModel m) =>
        new(m.OrderCode, Guid.Parse(m.CustomerId), ParseGuid(m.PrescriptionRevisionId), m.OrderDate ?? DateOnly.FromDateTime(DateTime.Today), m.RequiredDate, Guid.Parse(m.CurrencyId), Parse<TaxCalculationMode>(m.TaxCalculationMode, TaxCalculationMode.Exclusive), Parse<SalesPaymentTermType>(m.PaymentTermType, SalesPaymentTermType.Immediate), m.Notes, m.Lines.Select(ToOrderLineRequest).ToArray())
        { PaymentPlan = ResolveOrderPaymentPlan(m) };

    // A human-facing SO code is reserved by the normal sequence service. The operation
    // identity is independent and must never be displayed as the customer order number.
    public static CreateCustomerOrderRequest ToOperationalOrder(UiSalesInvoiceFormModel m, string orderCode) =>
        new(orderCode, Guid.Parse(m.CustomerId), ParseGuid(m.PrescriptionRevisionId),
            m.InvoiceDate ?? DateOnly.FromDateTime(DateTime.Today), m.RequiredDate,
            Guid.Parse(m.CurrencyId), Parse<TaxCalculationMode>(m.TaxCalculationMode, TaxCalculationMode.Exclusive),
            PaymentTermForPlan(m.PaymentPlan), m.Description, m.Lines.Select(ToOrderLineRequest).ToArray())
        { PaymentPlan = Parse<SalesPaymentPlan>(m.PaymentPlan, SalesPaymentPlan.FullNow) };

    public static bool RequiresOperationalOrder(UiSalesLineModel line) =>
        string.Equals(line.LineType, "Lens", StringComparison.OrdinalIgnoreCase) ||
        line.RequiresProduction ||
        (string.Equals(line.LineType, "Frame", StringComparison.OrdinalIgnoreCase) && line.GroupId.HasValue);

    public static UpdateCustomerOrderRequest ToUpdate(UiCustomerOrderFormModel m) =>
        new(Guid.Parse(m.CustomerId), ParseGuid(m.PrescriptionRevisionId), m.OrderDate ?? DateOnly.FromDateTime(DateTime.Today), m.RequiredDate, Guid.Parse(m.CurrencyId), Parse<TaxCalculationMode>(m.TaxCalculationMode, TaxCalculationMode.Exclusive), Parse<SalesPaymentTermType>(m.PaymentTermType, SalesPaymentTermType.Immediate), m.Notes, m.Lines.Select(ToOrderLineRequest).ToArray(), m.RowVersion)
        { PaymentPlan = ResolveOrderPaymentPlan(m) };

    public static CreateSalesInvoiceRequest ToCreate(UiSalesInvoiceFormModel m) =>
        new(m.InvoiceCode, Guid.Parse(m.CustomerId), ParseGuid(m.PrescriptionRevisionId), m.InvoiceDate ?? DateOnly.FromDateTime(DateTime.Today), m.PostingDate ?? DateOnly.FromDateTime(DateTime.Today), Guid.Parse(m.CurrencyId), Parse<TaxCalculationMode>(m.TaxCalculationMode, TaxCalculationMode.Exclusive), PaymentTermForPlan(m.PaymentPlan), m.Description, m.Lines.Select(ToInvoiceLineRequest).ToArray(), ParseGuid(m.SalesEmployeeId))
        { PaymentPlan = Parse<SalesPaymentPlan>(m.PaymentPlan, SalesPaymentPlan.FullNow) };

    public static UpdateSalesInvoiceRequest ToUpdate(UiSalesInvoiceFormModel m) =>
        new(Guid.Parse(m.CustomerId), ParseGuid(m.PrescriptionRevisionId), m.InvoiceDate ?? DateOnly.FromDateTime(DateTime.Today), m.PostingDate ?? DateOnly.FromDateTime(DateTime.Today), Guid.Parse(m.CurrencyId), Parse<TaxCalculationMode>(m.TaxCalculationMode, TaxCalculationMode.Exclusive), PaymentTermForPlan(m.PaymentPlan), m.Description, m.Lines.Select(ToInvoiceLineRequest).ToArray(), m.RowVersion, ParseGuid(m.SalesEmployeeId))
        { PaymentPlan = Parse<SalesPaymentPlan>(m.PaymentPlan, SalesPaymentPlan.FullNow) };

    private static SalesPaymentPlan ResolveOrderPaymentPlan(UiCustomerOrderFormModel model)
    {
        if (Parse<SalesPaymentTermType>(model.PaymentTermType, SalesPaymentTermType.Immediate) == SalesPaymentTermType.Credit)
            return SalesPaymentPlan.AccountCredit;
        var current = Parse<SalesPaymentPlan>(model.PaymentPlan, SalesPaymentPlan.FullNow);
        return current == SalesPaymentPlan.AccountCredit ? SalesPaymentPlan.FullNow : current;
    }

    private static SalesPaymentTermType PaymentTermForPlan(string? paymentPlan) =>
        Parse<SalesPaymentPlan>(paymentPlan, SalesPaymentPlan.FullNow) == SalesPaymentPlan.AccountCredit
            ? SalesPaymentTermType.Credit
            : SalesPaymentTermType.Immediate;

    private static CustomerOrderLineRequest ToOrderLineRequest(UiSalesLineModel x) =>
        new(x.Id, x.GroupId, Parse<SalesLineType>(x.LineType, SalesLineType.Frame), ParseGuid(x.ProductVariantId), ParseGuid(x.WarehouseId), x.Description, x.Quantity, x.ActualUnitPrice, Parse<SalesDiscountType>(x.DiscountType, SalesDiscountType.None), x.DiscountValue, x.TaxRate, ParseGuid(x.PrescriptionRevisionId), ParseNullable<EyeSide>(x.PrescriptionEye), x.RequiresProduction, x.Notes, string.IsNullOrWhiteSpace(x.RowVersion) ? null : x.RowVersion, BuildOpticalSnapshotRequest(x));

    private static SalesInvoiceLineRequest ToInvoiceLineRequest(UiSalesLineModel x) =>
        new(x.Id, x.CustomerOrderLineId, x.GroupId, Parse<SalesLineType>(x.LineType, SalesLineType.Frame), ParseGuid(x.ProductVariantId), ParseGuid(x.WarehouseId), x.Description, x.Quantity, x.ActualUnitPrice, Parse<SalesDiscountType>(x.DiscountType, SalesDiscountType.None), x.DiscountValue, x.TaxRate, ParseGuid(x.PrescriptionRevisionId), ParseNullable<EyeSide>(x.PrescriptionEye), x.RequiresProduction, x.Notes, string.IsNullOrWhiteSpace(x.RowVersion) ? null : x.RowVersion, BuildOpticalSnapshotRequest(x));

    private static CustomerOrderLineOpticalSnapshotRequest? BuildOpticalSnapshotRequest(UiSalesLineModel x)
    {
        if (!string.Equals(x.LineType, SalesLineType.Lens.ToString(), StringComparison.OrdinalIgnoreCase) || !x.PrescriptionRequired)
            return null;

        var eye = ParseNullable<EyeSide>(x.PrescriptionEye);
        if (!eye.HasValue)
            return null;

        var source = Parse<OpticalMeasurementSource>(x.OpticalMeasurementSource, OpticalMeasurementSource.StoredPrescription);
        return new CustomerOrderLineOpticalSnapshotRequest(
            source,
            source == OpticalMeasurementSource.StoredPrescription ? ParseGuid(x.PrescriptionRevisionId) : null,
            eye.Value,
            x.SPH,
            x.CYL,
            x.Axis,
            x.ADD,
            x.Prism,
            ParseNullable<PrismBaseDirection>(x.PrismBase),
            x.PD,
            x.MonocularPD,
            x.VA,
            x.FittingHeight,
            x.LensTypeSnapshot,
            x.LensMaterialSnapshot,
            x.LensCoatingSnapshot,
            x.LensRefractiveIndexSnapshot);
    }


    private static string ResolveProductTypeId(Guid? productTypeId, SalesLineType lineType)
    {
        if (productTypeId.HasValue && productTypeId.Value != Guid.Empty)
            return productTypeId.Value.ToString();

        return lineType switch
        {
            SalesLineType.Service => ProductTypeSystemIds.Service.ToString(),
            SalesLineType.Other => ProductTypeSystemIds.Other.ToString(),
            _ => string.Empty
        };
    }

    private static string? ResolveProductTypeDisplay(string? code, string? name, SalesLineType lineType)
    {
        var display = Display(code, name);
        if (!string.IsNullOrWhiteSpace(display))
            return display;

        return lineType switch
        {
            SalesLineType.Service => $"{ProductTypeSystemKeys.Service} - خدمة",
            SalesLineType.Other => $"{ProductTypeSystemKeys.Other} - أخرى",
            _ => null
        };
    }

    private static string? ResolveProductTypeSystemKey(string? systemKey, SalesLineType lineType)
    {
        if (!string.IsNullOrWhiteSpace(systemKey))
            return systemKey;

        return lineType switch
        {
            SalesLineType.Service => ProductTypeSystemKeys.Service,
            SalesLineType.Other => ProductTypeSystemKeys.Other,
            _ => null
        };
    }

    private static string? Display(string? code, string? name)
    {
        if (string.IsNullOrWhiteSpace(code))
            return string.IsNullOrWhiteSpace(name) ? null : name;
        if (string.IsNullOrWhiteSpace(name))
            return code;
        return $"{code} - {name}";
    }

    private static string? PrescriptionDisplay(string? code, int? revisionNumber)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;
        return revisionNumber.HasValue
            ? $"{code} / إصدار {revisionNumber.Value}"
            : code;
    }

    private static Guid? ParseGuid(string? value) =>
        Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    private static T Parse<T>(string? value, T fallback) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var parsed) ? parsed : fallback;

    private static T? ParseNullable<T>(string? value) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var parsed) ? parsed : null;
}
