using MediatR;
using Microsoft.EntityFrameworkCore;
using OAS.Domain.Sales.Entities;
using DomainInvoiceStatus = OAS.Domain.Sales.Enums.SalesInvoiceStatus;
using DomainReturnStatus = OAS.Domain.Sales.Enums.SalesReturnStatus;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using OAS.Application.Common.Exceptions;
using OAS.Application.Sales.PriceOverrides.Commands;
using OAS.Application.Sales.SalesInvoices.Commands;
using OAS.Application.Sales.SalesInvoices.Queries;
using OAS.Domain.Entities.Inventory;
using OAS.Application.Sales.Abstractions;
using OAS.Application.Sales.Authorization;
using OAS.Application.Abstractions.Security;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OAS.Contracts.Common.Pagination;
using OAS.Contracts.Sales.Common;
using OAS.Contracts.Sales.Enums;
using OAS.Contracts.Sales.PriceOverrides;
using OAS.Contracts.Sales.SalesInvoices;
using OAS.Infrastructure.Persistence;

namespace OAS.API.Sales.Controllers;

[ApiController]
[Authorize]
[EnableRateLimiting("api")]
[Route("api/sales/invoices")]
public sealed class SalesInvoicesController(ISender sender, OasDbContext db) : ControllerBase
{
    [HttpPost("lens-variant/resolve")]
    public async Task<ActionResult<InvoiceLensLookupResult>> ResolveInvoiceLens(
        [FromBody] InvoiceLensLookupRequest request, [FromServices] ILensVariantResolver resolver, [FromServices] IPermissionChecker permissions, CancellationToken ct)
    {
        if (!await permissions.HasPermissionAsync(SalesPermissions.Invoices.View, ct) && !await permissions.HasPermissionAsync(SalesPermissions.Orders.View, ct))
            throw new ForbiddenException("لا توجد صلاحية عرض المبيعات.");
        if (request.CreateIfMissing &&
            !await permissions.HasPermissionAsync(SalesPermissions.Invoices.Create, ct) &&
            !await permissions.HasPermissionAsync(SalesPermissions.Invoices.Edit, ct) &&
            !await permissions.HasPermissionAsync(SalesPermissions.Orders.Create, ct) &&
            !await permissions.HasPermissionAsync(SalesPermissions.Orders.Edit, ct))
            throw new ForbiddenException("لا توجد صلاحية إنشاء أو تعديل الفاتورة.");
        if (request.SeedVariantId == Guid.Empty || request.SPH is < -9999.99m or > 9999.99m || request.CYL is < -9999.99m or > 9999.99m ||
            request.ADD is < 0m or > 9999.99m || decimal.Round(request.SPH, 2) != request.SPH ||
            decimal.Round(request.CYL, 2) != request.CYL || (request.ADD is decimal add && decimal.Round(add, 2) != add))
            throw new ConflictException("sales_lens_measurements_invalid", "قياسات العدسة غير صالحة أو تتجاوز دقة التخزين.");

        await using var transaction = request.CreateIfMissing
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct) : null;
        var seed = await db.Set<ProductVariant>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.SeedVariantId && x.IsActive, ct)
            ?? throw new ConflictException("sales_lens_variant_seed_required", "اختر صنف عدسة مرجعيًا فعالًا.");
        var template = await db.Set<LensDetails>().AsNoTracking().SingleOrDefaultAsync(x => x.ProductVariantId == seed.Id && x.IsActive, ct)
            ?? throw new ConflictException("sales_lens_details_required", "الصنف المرجعي لا يحتوي على تفاصيل عدسة فعالة.");
        if (!await db.Set<Product>().AnyAsync(x => x.Id == seed.ProductId && x.IsActive, ct))
            throw new ConflictException("sales_product_inactive", "المنتج غير فعال.");
        if (request.ProductId.HasValue && request.ProductId.Value != seed.ProductId)
            throw new ConflictException("sales_lens_product_mismatch", "الصنف المرجعي لا يتبع المنتج المختار.");
        if (request.ProductId.HasValue)
        {
            var families = await (from d in db.Set<LensDetails>().AsNoTracking()
                join v in db.Set<ProductVariant>().AsNoTracking() on d.ProductVariantId equals v.Id
                where v.ProductId == seed.ProductId && v.IsActive && d.IsActive
                select new { d.Diameter, d.BaseCurve, d.LensType, d.Material, d.Coating, d.RefractiveIndex, d.IsPrescriptionLens }).Distinct().Take(2).ToListAsync(ct);
            if (families.Count > 1)
                throw new ConflictException("sales_lens_product_ambiguous", "المنتج يحتوي على مواصفات عدسات مختلفة. عرّف كل مواصفة مخزنية كمنتج مستقل قبل البيع.");
        }
        var exact = await resolver.TryResolveExactAsync(new LensVariantMatchRequest(seed.Id, request.SPH, request.CYL, request.ADD), ct);
        ProductVariant? variant = null;
        var created = false;
        if (exact is not null)
            variant = await db.Set<ProductVariant>().AsNoTracking().SingleAsync(x => x.Id == exact.ProductVariantId, ct);
        else if (request.CreateIfMissing)
        {
            static string F(decimal? x) => x?.ToString("0.##", CultureInfo.InvariantCulture) ?? "null";
            var identity = System.Text.Json.JsonSerializer.Serialize(new { seed.ProductId, template.LensType, template.Material, template.Coating,
                Index = template.RefractiveIndex?.ToString("0.###", CultureInfo.InvariantCulture),
                SPH = F(request.SPH), CYL = F(request.CYL), ADD = F(request.ADD), Curve = F(template.BaseCurve), Diameter = F(template.Diameter), template.IsPrescriptionLens });
            var sku = "LENS-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..48];
            if (await db.Set<ProductVariant>().AnyAsync(x => x.SKU == sku, ct))
                throw new ConflictException("sales_lens_variant_duplicate", "يوجد صنف مطابق غير فعال أو متعارض؛ راجع تعريفه.");
            var name = $"SPH {F(request.SPH)} / CYL {F(request.CYL)} / ADD {F(request.ADD)} / DIA {F(template.Diameter)}";
            variant = new ProductVariant(seed.ProductId, sku, seed.PurchasePrice, seed.SellingPrice,
                variantName: name, color: seed.Color, size: seed.Size, unitId: seed.UnitId);
            db.Set<ProductVariant>().Add(variant);
            db.Set<LensDetails>().Add(new LensDetails(variant.Id, template.LensType, template.IsPrescriptionLens,
                template.Material, template.Coating, template.RefractiveIndex, request.SPH, request.CYL, request.ADD, template.BaseCurve, template.Diameter));
            await db.SaveChangesAsync(ct);
            created = true;
        }
        decimal available = 0m;
        if (variant is not null && request.WarehouseId is Guid warehouse)
            available = await db.Set<InventoryBalance>().Where(x => x.ProductVariantId == variant.Id && x.WarehouseId == warehouse)
                .SumAsync(x => x.OnHandQuantity - x.ReservedQuantity, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Ok(new InvoiceLensLookupResult(variant?.Id, variant?.SKU, variant?.VariantName, Math.Max(0m, available), created, variant?.SellingPrice));
    }

    [HttpGet]
    public async Task<ActionResult<PagedResult<SalesInvoiceDto>>> Get(
        [FromQuery] PageRequest request, [FromQuery] Guid? customerId, CancellationToken cancellationToken)
        => Ok(await sender.Send(new GetSalesInvoicesQuery(request, customerId), cancellationToken));

    [HttpGet("dashboard-summary")]
    public async Task<ActionResult<SalesInvoicesDashboardSummaryDto>> GetDashboardSummary(CancellationToken cancellationToken)
    {
        // Aggregate over all documents, never over the ten visible rows.
        var invoices = db.Set<SalesInvoice>().AsNoTracking();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var withReturns = await db.Set<SalesReturn>().AsNoTracking()
            .Where(x => x.Status == DomainReturnStatus.Posted)
            .Select(x => x.SalesInvoiceId).Distinct().CountAsync(cancellationToken);
        return Ok(new SalesInvoicesDashboardSummaryDto(
            await invoices.CountAsync(cancellationToken),
            await invoices.CountAsync(x => x.InvoiceDate == today, cancellationToken),
            await invoices.CountAsync(x => x.Status == DomainInvoiceStatus.Draft, cancellationToken),
            await invoices.CountAsync(x => x.Status == DomainInvoiceStatus.Confirmed, cancellationToken),
            await invoices.CountAsync(x => x.Status == DomainInvoiceStatus.Posted, cancellationToken),
            await invoices.CountAsync(x => x.Status == DomainInvoiceStatus.Cancelled, cancellationToken),
            withReturns));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<SalesInvoiceDto>> GetById(Guid id, CancellationToken cancellationToken)
        => Ok(await sender.Send(new GetSalesInvoiceByIdQuery(id), cancellationToken));

    [HttpPost("code/reserve")]
    public async Task<ActionResult<SalesCodeReservationDto>> ReserveCode([FromQuery] DateOnly invoiceDate, CancellationToken cancellationToken)
        => Ok(await sender.Send(new ReserveSalesInvoiceCodeCommand(invoiceDate), cancellationToken));

    [HttpPost]
    public async Task<ActionResult<SalesInvoiceDto>> Create([FromBody] CreateSalesInvoiceRequest request, CancellationToken cancellationToken)
    {

        var entity = await sender.Send(new CreateSalesInvoiceCommand(request), cancellationToken);
        var dto = await sender.Send(new GetSalesInvoiceByIdQuery(entity.Id), cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = entity.Id }, dto);
    }

    [HttpPost("from-order/{orderId:guid}")]
    public async Task<ActionResult<SalesInvoiceDto>> CreateFromOrder(Guid orderId, [FromBody] CreateSalesInvoiceFromOrderRequest request, CancellationToken cancellationToken)
    {
        var dto = await sender.Send(new CreateSalesInvoiceFromOrderCommand(orderId, request), cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<SalesInvoiceDto>> Update(Guid id, [FromBody] UpdateSalesInvoiceRequest request, CancellationToken cancellationToken)
    {

        await sender.Send(new UpdateSalesInvoiceCommand(id, request), cancellationToken);
        return Ok(await sender.Send(new GetSalesInvoiceByIdQuery(id), cancellationToken));
    }

    [HttpPost("{id:guid}/header-discount")]
    public async Task<ActionResult<SalesInvoiceDto>> SetHeaderDiscount(Guid id, [FromBody] SetSalesInvoiceHeaderDiscountRequest request, CancellationToken cancellationToken)
    {
        await sender.Send(new SetSalesInvoiceHeaderDiscountCommand(id, request), cancellationToken);
        return Ok(await sender.Send(new GetSalesInvoiceByIdQuery(id), cancellationToken));
    }

    [HttpPost("{id:guid}/header-discount/approve")]
    public async Task<ActionResult<SalesInvoiceDto>> ApproveHeaderDiscount(Guid id, [FromBody] ApproveSalesInvoiceHeaderDiscountRequest request, CancellationToken cancellationToken)
    {
        await sender.Send(new ApproveSalesInvoiceHeaderDiscountCommand(id, request), cancellationToken);
        return Ok(await sender.Send(new GetSalesInvoiceByIdQuery(id), cancellationToken));
    }

    [HttpGet("{id:guid}/confirmation-prevalidation")]
    public async Task<ActionResult<SalesConfirmationPreValidationDto>> PreValidateConfirmation(Guid id, CancellationToken cancellationToken)
        => Ok(await sender.Send(new PreValidateSalesInvoiceConfirmationQuery(id), cancellationToken));

    [HttpPost("{id:guid}/confirm")]
    public async Task<ActionResult<SalesInvoiceDto>> Confirm(Guid id, [FromBody] ConfirmSalesInvoiceRequest request, CancellationToken cancellationToken)
    {

        return Ok(await sender.Send(new ConfirmSalesInvoiceCommand(id, request), cancellationToken));
    }

    [HttpGet("{id:guid}/posting-prevalidation")]
    public async Task<ActionResult<SalesPostingPreValidationDto>> PreValidatePosting(Guid id, CancellationToken cancellationToken)
        => Ok(await sender.Send(new PreValidateSalesInvoicePostingQuery(id), cancellationToken));

    [HttpPost("{id:guid}/post")]
    public async Task<ActionResult<SalesInvoicePostingResultDto>> Post(Guid id, [FromBody] PostSalesInvoiceRequest request, CancellationToken cancellationToken)
    {

        // Original handler also requires full collection before posting a FullNow invoice.
        return Ok(await sender.Send(new PostSalesInvoiceCommand(id, request), cancellationToken));
    }

    [HttpPost("{id:guid}/collection-preview")]
    public async Task<ActionResult<SalesInvoiceCollectionPreviewDto>> PreviewCollection(
        Guid id, [FromBody] CollectSalesInvoicePaymentRequest request, CancellationToken cancellationToken)
        => Ok(await sender.Send(new PreviewSalesInvoiceCollectionQuery(id, request.PaymentLines), cancellationToken));

    [HttpPost("{id:guid}/collect-payment")]
    public async Task<ActionResult<CollectSalesInvoicePaymentResultDto>> CollectPayment(Guid id, [FromBody] CollectSalesInvoicePaymentRequest request, CancellationToken cancellationToken)
        => Ok(await sender.Send(new CollectSalesInvoicePaymentCommand(id, request), cancellationToken));

    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<SalesInvoiceDto>> Cancel(Guid id, [FromBody] CancelSalesInvoiceRequest request, CancellationToken cancellationToken)
        => Ok(await sender.Send(new CancelSalesInvoiceCommand(id, request), cancellationToken));

    [HttpGet("{id:guid}/payment-summary")]
    public async Task<ActionResult<SalesInvoicePaymentSummaryDto>> GetPaymentSummary(Guid id, CancellationToken cancellationToken)
        => Ok(await sender.Send(new GetSalesInvoicePaymentSummaryQuery(id), cancellationToken));

    [HttpPost("{id:guid}/price-overrides")]
    public async Task<ActionResult<SalesPriceOverrideDto>> RequestPriceOverride(Guid id, [FromBody] RequestSalesPriceOverrideRequest request, CancellationToken cancellationToken)
        => Ok(await sender.Send(new RequestSalesPriceOverrideCommand(id, request), cancellationToken));

    [HttpPost("price-overrides/{overrideId:guid}/approve")]
    public async Task<ActionResult<SalesPriceOverrideDto>> ApprovePriceOverride(Guid overrideId, [FromBody] ApproveSalesPriceOverrideRequest request, CancellationToken cancellationToken)
        => Ok(await sender.Send(new ApproveSalesPriceOverrideCommand(overrideId, request), cancellationToken));

    [HttpPost("price-overrides/{overrideId:guid}/reject")]
    public async Task<ActionResult<SalesPriceOverrideDto>> RejectPriceOverride(Guid overrideId, [FromBody] RejectSalesPriceOverrideRequest request, CancellationToken cancellationToken)
        => Ok(await sender.Send(new RejectSalesPriceOverrideCommand(overrideId, request), cancellationToken));

    [HttpPost("price-overrides/{overrideId:guid}/cancel")]
    public async Task<ActionResult<SalesPriceOverrideDto>> CancelPriceOverride(Guid overrideId, [FromBody] CancelSalesPriceOverrideRequest request, CancellationToken cancellationToken)
        => Ok(await sender.Send(new CancelSalesPriceOverrideCommand(overrideId, request), cancellationToken));
}
