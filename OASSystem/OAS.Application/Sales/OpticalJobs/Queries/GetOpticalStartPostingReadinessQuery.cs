using MediatR;
using OAS.Application.Abstractions.Messaging;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Accounting.PostingProfiles;
using OAS.Application.Inventory.Repositories;
using OAS.Application.Sales.Abstractions;
using OAS.Application.Sales.Authorization;
using OAS.Contracts.Sales.OpticalJobs;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;
using OAS.Domain.Entities.Inventory;
using OAS.Domain.Enums.Inventory;
using OAS.Domain.Sales;
using OAS.Domain.Sales.Entities;
using OAS.Domain.Sales.Enums;

namespace OAS.Application.Sales.OpticalJobs.Queries;

public sealed record GetOpticalStartPostingReadinessQuery(Guid JobId) : IQuery<OpticalPostingReadinessDto>, IAuthorizedRequest
{
    public IReadOnlyCollection<string> RequiredPermissions { get; } = [SalesPermissions.OpticalJobs.Start];
}

/// <summary>Read-only preflight. Expected business blockers are results, not exceptions.</summary>
public sealed class GetOpticalStartPostingReadinessQueryHandler(
    IReadRepository<OpticalJob, Guid> jobs,
    ICustomerOrderAggregateRepository orders,
    ISalesInvoiceAggregateRepository invoices,
    IReadRepository<StockReservation, Guid> reservations,
    IReadRepository<Warehouse, Guid> warehouses,
    IInventoryBalanceRepository balances,
    IReadRepository<JournalEntry, Guid> journals,
    IReadRepository<FiscalPeriod, Guid> periods,
    IReadRepository<PostingProfile, Guid> profiles,
    IReadRepository<PostingProfileLine, Guid> profileLines,
    IReadRepository<Account, Guid> accounts,
    PostingRoleMappingGuard mappingGuard,
    TimeProvider timeProvider) : IRequestHandler<GetOpticalStartPostingReadinessQuery, OpticalPostingReadinessDto>
{
    private static OpticalPostingReadinessDto Block(string code, string message) => new(false, code, message);

    public async Task<OpticalPostingReadinessDto> Handle(GetOpticalStartPostingReadinessQuery request, CancellationToken ct)
    {
        var job = await jobs.GetByIdAsync(request.JobId, ct);
        if (job is null || job.Status is not (OpticalJobStatus.MaterialsAvailable or OpticalJobStatus.MaterialsIssued) || !job.AssignedTechnicianId.HasValue)
            return Block("optical_start_state", "تحقق من توفر المواد وتعيين الفني قبل بدء العمل.");
        var order = await orders.GetAggregateAsync(job.CustomerOrderId, false, ct);
        if (order?.Status != CustomerOrderStatus.ReadyForProduction)
            return Block("optical_order_not_ready_to_start", "طلب العميل ليس جاهزًا لبدء التصنيع.");
        var invoice = job.SalesInvoiceId is Guid invoiceId ? await invoices.GetAggregateAsync(invoiceId, false, ct) : null;
        if (invoice is null || invoice.CustomerOrderId != order.Id || invoice.Status != SalesInvoiceStatus.Posted)
            return Block("optical_job_invoice_required", "يجب ترحيل فاتورة طلب العميل قبل صرف مواد المعمل.");
        var pending = invoice.Lines.Where(x => x.IsActive && x.RequiresInventory && !x.TotalCostSnapshot.HasValue).ToArray();
        if (pending.Length == 0 || await journals.CountAsync(new Specification<JournalEntry>().Where(x =>
            x.SourceModule == SalesSourceReferences.Module && x.SourceDocumentType == SalesSourceReferences.SalesInvoiceFulfillment &&
            x.SourceDocumentId == invoice.Id && x.Status == JournalEntryStatus.Posted), ct) > 0) return new(true);

        var date = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var period = (await periods.ListAsync(new Specification<FiscalPeriod>().Where(x => x.StartDate <= date && x.EndDate >= date), ct))
            .OrderBy(x => x.StartDate).FirstOrDefault();
        if (period is null || period.Status == FiscalPeriodStatus.Closed || period.SalesLocked || period.AccountingLocked || period.InventoryLocked)
            return Block("sales_start_period_closed", "تأكد من وجود فترة مفتوحة للمبيعات والمحاسبة والمخزون قبل صرف المواد.");

        foreach (var line in pending)
        {
            if (line.CustomerOrderLineId is not Guid sourceLine || line.ProductVariantId is not Guid variant || line.WarehouseId is not Guid warehouseId)
                return Block("sales_reservation_conflict", "بيانات بند الفاتورة المرتبط بحجز الطلب غير مكتملة.");
            var warehouse = await warehouses.GetByIdAsync(warehouseId, ct);
            if (warehouse is not { IsActive: true, AllowsSalesAllocation: true })
                return Block("sales_warehouse_not_sellable", "مخزن أحد بنود التصنيع غير فعال أو غير متاح للصرف.");
            var active = await reservations.ListAsync(new Specification<StockReservation>().Where(x =>
                x.SourceModule == SalesSourceReferences.Module && x.SourceDocumentType == SalesSourceReferences.CustomerOrder &&
                x.SourceDocumentId == order.Id && x.SourceLineId == sourceLine && x.Status == StockReservationStatus.Active && x.IsActive), ct);
            if (active.Count != 1 || active[0].Quantity != line.Quantity || active[0].WarehouseId != warehouseId || active[0].ProductVariantId != variant)
                return Block("sales_reservation_conflict", "حجز أحد بنود التصنيع غير مطابق. راجع توفر المواد في الطلب.");
        }
        foreach (var group in pending.GroupBy(x => (Warehouse: x.WarehouseId!.Value, Variant: x.ProductVariantId!.Value)))
        {
            var balance = await balances.GetByWarehouseAndVariantAsync(group.Key.Warehouse, group.Key.Variant, ct);
            var quantity = group.Sum(x => x.Quantity);
            if (balance is null || balance.ReservedQuantity < quantity || balance.OnHandQuantity < quantity)
                return Block("sales_reservation_conflict", "الرصيد المحجوز أو الفعلي لمواد التصنيع غير كافٍ.");
            if (balance.AverageUnitCost <= 0m)
                return Block("sales_fulfillment_cost_required", "يجب تحديد تكلفة موجبة للمواد قبل صرفها وترحيل تكلفتها.");
        }
        var profile = await profiles.ListAsync(new Specification<PostingProfile>().Where(x =>
            x.Module == SalesSourceReferences.Module && x.DocumentType == SalesSourceReferences.SalesInvoice && x.IsActive), ct);
        if (profile.Count != 1) return Block("sales_posting_profile_invalid", "يجب تعريف ملف ترحيل مبيعات فعال واحد.");
        var mappings = await profileLines.ListAsync(new Specification<PostingProfileLine>().Where(x => x.PostingProfileId == profile[0].Id), ct);
        foreach (var role in new[] { "Inventory", "COGS" })
        {
            var matches = mappings.Where(x => string.Equals(x.AccountRole, role, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) return Block("sales_posting_role_invalid", $"حدد حساب {AccountingRoleAccountPolicy.Label(role)} في ملف ترحيل المبيعات.");
            var account = await accounts.GetByIdAsync(matches[0].AccountId, ct);
            if (account is null) return Block("sales_posting_account_missing", "حساب الترحيل غير موجود.");
            var issue = AccountingRoleAccountPolicy.Check(role, account) ?? await mappingGuard.CheckConfiguredAsync(role, account.Id, ct);
            if (issue is not null) return Block(issue.Value.Code, issue.Value.Message);
        }
        return new(true);
    }
}
