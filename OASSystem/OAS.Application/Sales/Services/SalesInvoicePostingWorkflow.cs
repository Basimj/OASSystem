using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Security;
using OAS.Application.Common.Exceptions;
using OAS.Application.Sales.Abstractions;
using OAS.Application.Sales.Common;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Sales.Entities;
using OAS.Domain.Sales.Enums;

namespace OAS.Application.Sales.Services;

public sealed class SalesInvoicePostingWorkflow(
    IReadRepository<Customer, Guid> customers,
    ISalesPostingPeriodService periods,
    ISalesStockReservationService stock,
    ISalesCreditExposureService credit,
    ISalesInventoryPostingService inventory,
    ISalesInvoiceAccountingPostingService accounting,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider) : ISalesInvoicePostingWorkflow
{
    public async Task<SalesInvoicePostingOutcome> PostAsync(
        SalesInvoice invoice,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        if (invoice.Status == SalesInvoiceStatus.Posted)
            return new SalesInvoicePostingOutcome(
                invoice.JournalEntryId ?? throw new ConflictException(SalesErrorCodes.InvoiceAlreadyPosted, "الفاتورة مرحلة بدون مرجع قيد صالح."),
                []);
        if (invoice.Status != SalesInvoiceStatus.Confirmed)
            throw new ConflictException(SalesErrorCodes.InvoiceInvalidStatus, "يجب أن تكون الفاتورة مؤكدة قبل الترحيل.");
        if (!Guid.TryParse(currentUser.UserId, out var userId))
            throw new ForbiddenException();

        var hasProduction = invoice.Lines.Any(x => x.IsActive && x.RequiresProduction);
        if (hasProduction && !invoice.CustomerOrderId.HasValue)
            throw new ConflictException("sales_production_order_required", "بنود التصنيع يجب أن ترتبط بطلب عميل قبل ترحيل الفاتورة.");
        var directIds = invoice.Lines.Where(x => x.IsActive && x.RequiresInventory && !x.RequiresProduction).Select(x => x.Id).ToArray();
        var deferInventory = hasProduction || (invoice.CustomerOrderId.HasValue && !await stock.HasSufficientStockForInvoiceAsync(invoice, cancellationToken));
        var requiresInventory = hasProduction ? directIds.Length > 0 : !deferInventory && invoice.Lines.Any(x => x.IsActive && x.RequiresInventory);
        await periods.GetOpenPostingPeriodAsync(invoice.PostingDate, requiresInventory, cancellationToken);

        var customer = await customers.GetByIdAsync(invoice.CustomerId, cancellationToken)
            ?? throw new NotFoundException(nameof(Customer), invoice.CustomerId);
        if (!customer.IsActive)
            throw new ConflictException(SalesErrorCodes.CustomerInactive, "العميل غير فعال.");

        await credit.ValidateAsync(customer, invoice, cancellationToken);
        if (hasProduction && directIds.Length > 0)
            await stock.ValidateInvoiceReservationsForLinesAsync(invoice, directIds, cancellationToken);
        else if (!deferInventory) await stock.ValidateInvoiceReservationsAsync(invoice, cancellationToken);

        var now = timeProvider.GetUtcNow();
        var inventoryResult = hasProduction && directIds.Length > 0
            ? await inventory.PostLinesAsync(invoice, directIds, currentUser.UserId!, now, cancellationToken)
            : deferInventory ? new SalesInventoryPostingResult([], []) : await inventory.PostAsync(invoice, currentUser.UserId!, now, cancellationToken);
        foreach (var cost in inventoryResult.LineCosts)
            invoice.SetLineCostSnapshot(cost.SalesInvoiceLineId, cost.UnitCost, cost.TotalCost);

        var journalId = hasProduction && directIds.Length > 0
            ? await accounting.PostWithDeferredLinesAsync(invoice, userId, now.UtcDateTime, cancellationToken)
            : deferInventory ? await accounting.PostFinancialOnlyAsync(invoice, userId, now.UtcDateTime, cancellationToken)
            : await accounting.PostAsync(invoice, userId, now.UtcDateTime, cancellationToken);
        invoice.SetJournalEntry(journalId);
        invoice.Post(now, currentUser.UserId, deferInventory);

        // Allocation validation reads the posted invoice back through the repository. SaveChanges
        // remains inside the outer command transaction, so later settlement failures still rollback.
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return new SalesInvoicePostingOutcome(journalId, inventoryResult.InventoryTransactionIds);
    }

    public async Task CompleteDeferredInventoryAsync(SalesInvoice invoice, CancellationToken cancellationToken = default, string? receiptPostedBy = null, bool atProductionStart = false)
    {
        if (invoice.Status != SalesInvoiceStatus.Posted || !invoice.CustomerOrderId.HasValue)
            throw new ConflictException("sales_fulfillment_invoice_invalid", "تنفيذ المخزون المؤجل يتطلب فاتورة مرحلة مرتبطة بطلب.");
        var pendingIds = invoice.Lines.Where(x => x.IsActive && x.RequiresInventory && !x.TotalCostSnapshot.HasValue).Select(x => x.Id).ToArray();
        if (pendingIds.Length == 0) return;
        if (!atProductionStart && invoice.Lines.Any(x => x.IsActive && x.RequiresProduction))
            throw new ConflictException("sales_production_issue_at_start", "مواد التصنيع تصرف عند بدء العمل في المعمل فقط.");
        var actor = currentUser.UserId;
        // The trusted receipt worker uses a non-GUID system identity. The source receipt
        // records the authenticated user who initiated this deferred inventory movement.
        if (actor == "system:receipt-followup") actor = receiptPostedBy;
        if (!Guid.TryParse(actor, out var userId) || userId == Guid.Empty) throw new ForbiddenException();
        await stock.ValidateInvoiceReservationsForLinesAsync(invoice, pendingIds, cancellationToken);
        var now = timeProvider.GetUtcNow();
        await periods.GetOpenPostingPeriodAsync(DateOnly.FromDateTime(now.UtcDateTime), true, cancellationToken);
        var result = await inventory.PostLinesAsync(invoice, pendingIds, actor!, now, cancellationToken);
        await accounting.PostDeferredCostAsync(invoice, result.LineCosts, userId, now.UtcDateTime, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        // The posted invoice and its original journal are intentionally not updated.
    }
}
