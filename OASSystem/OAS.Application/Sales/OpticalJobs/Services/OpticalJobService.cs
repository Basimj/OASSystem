using OAS.Application.Abstractions.Numbering;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Abstractions.Security;
using OAS.Application.Common.Exceptions;
using OAS.Application.Sales.Abstractions;
using OAS.Application.Sales.Common;
using OAS.Contracts.Common.Pagination;
using OAS.Contracts.Sales.OpticalJobs;
using OAS.Domain.Features.Employees.Entities;
using OAS.Domain.Sales.Entities;
using OAS.Domain.Sales.Enums;

namespace OAS.Application.Sales.OpticalJobs.Services;

public sealed class OpticalJobService(
    IRepository<OpticalJob, Guid> jobs,
    IRepository<OpticalJobLine, Guid> jobLines,
    IRepository<OpticalJobStatusHistory, Guid> statusHistory,
    IRepository<OpticalQualityCheck, Guid> qualityChecks,
    IRepository<OpticalQualityCheckItem, Guid> qualityCheckItems,
    IRepository<OpticalJobBreakage, Guid> breakages,
    IRepository<OpticalJobRemake, Guid> remakes,
    IReadRepository<CustomerOrderLineOpticalSnapshot, Guid> opticalSnapshots,
    ICustomerOrderAggregateRepository orders,
    IReadRepository<SalesInvoice, Guid> invoices,
    IReadRepository<Employee, Guid> employees,
    ISequenceNumberGenerator sequences,
    IOpticalJobInventoryPort inventory,
    IOpticalJobAccountingPort accounting,
    IOpticalJobPurchasingPort purchasing,
    IOpticalJobSalesPort sales,
    IOpticalJobQueryService queryService,
    ICurrentUser currentUser,
    TimeProvider timeProvider) : IOpticalJobService
{
    private static readonly (string Code, string Name)[] DefaultQcChecklist =
    [
        ("POWER", "القوة البصرية"),
        ("PD", "PD"),
        ("FITTING_HEIGHT", "ارتفاع التركيب"),
        ("FRAME", "سلامة الإطار"),
        ("ALIGNMENT", "المحاذاة"),
        ("COSMETIC_CONDITION", "المظهر الخارجي")
    ];

    public async Task<Guid> CreateAsync(CreateOpticalJobRequest request, CancellationToken cancellationToken = default)
    {
        var order = await orders.GetAggregateAsync(request.CustomerOrderId, true, cancellationToken)
            ?? throw new NotFoundException(nameof(CustomerOrder), request.CustomerOrderId);
        if (order.Status != CustomerOrderStatus.ReadyForProduction)
            throw new ConflictException("optical_job_order_not_ready", "لا يمكن إنشاء أمر معمل قبل اكتمال توفر وحجز المواد للطلب.");

        var duplicate = new Specification<OpticalJob>().Where(x => x.CustomerOrderId == order.Id && x.IsActive);
        if (await jobs.CountAsync(duplicate, cancellationToken) > 0)
            throw new ConflictException("optical_job_duplicate_order", "يوجد أمر معمل فعال لهذا الطلب بالفعل.");

        if (request.SalesInvoiceId.HasValue)
        {
            var invoice = await invoices.GetByIdAsync(request.SalesInvoiceId.Value, cancellationToken)
                ?? throw new NotFoundException(nameof(SalesInvoice), request.SalesInvoiceId.Value);
            if (invoice.CustomerOrderId != order.Id || invoice.CustomerId != order.CustomerId)
                throw new ConflictException("optical_job_invoice_mismatch", "الفاتورة المحددة لا ترتبط بطلب العميل نفسه.");
        }

        var now = timeProvider.GetUtcNow();
        var sequence = await sequences.NextAsync($"OpticalJob-{now.Year}", cancellationToken);
        var job = OpticalJob.Create(
            Guid.NewGuid(),
            $"OJ-{now.Year:0000}-{sequence:000000}",
            order.Id,
            request.SalesInvoiceId,
            order.CustomerId,
            request.RequiredDate ?? order.RequiredDate,
            request.Notes);

        // Carry every explicitly requested line; when no lines are supplied, production lines are selected.
        // Grouped frames are marked as RequiresProduction by the sales policy and therefore travel with OD/OS
        // into the job as fitting context.
        var requestedIds = request.Lines.Count == 0
            ? order.Lines.Where(x => x.IsActive && x.RequiresProduction).Select(x => x.Id).ToHashSet()
            : request.Lines.Select(x => x.CustomerOrderLineId).ToHashSet();
        var sourceLines = order.Lines.Where(x => requestedIds.Contains(x.Id) && x.IsActive).OrderBy(x => x.LineNumber).ToArray();
        if (sourceLines.Length == 0)
            throw new ConflictException("optical_job_lines_required", "يجب أن يحتوي أمر المعمل على سطر تشغيلي واحد على الأقل.");
        if (sourceLines.Any(x => !x.RequiresProduction))
            throw new ConflictException("optical_job_line_not_production", "لا يمكن إضافة سطر لا يحتاج تجهيزًا إلى أمر المعمل.");
        if (sourceLines.Length != requestedIds.Count)
            throw new ConflictException("optical_job_order_line_missing", "أحد أسطر أمر المعمل لا ينتمي إلى طلب العميل.");

        if (sourceLines.Length != order.Lines.Count(x => x.IsActive && x.RequiresProduction))
            throw new ConflictException("optical_job_all_lines_required", "يجب تضمين جميع بنود التصنيع في أمر المعمل الواحد.");
        var lineNumber = 1;
        foreach (var source in sourceLines)
        {
            var snapshot = (await opticalSnapshots.ListAsync(
                new Specification<CustomerOrderLineOpticalSnapshot>().Where(x => x.CustomerOrderLineId == source.Id && x.IsActive),
                cancellationToken)).SingleOrDefault();
            var eye = snapshot?.Eye ?? source.PrescriptionEye;
            var line = OpticalJobLine.Create(
                Guid.NewGuid(),
                job.Id,
                source.Id,
                source.ProductVariantId,
                lineNumber++,
                MapLineType(source.LineType),
                eye,
                source.GroupId,
                source.DescriptionSnapshot,
                source.Quantity,
                source.RequiresProduction,
                source.Notes);
            job.AddLine(line);
        }

        await jobs.AddAsync(job, cancellationToken);
        await AddHistoryAsync(job, null, OpticalJobStatus.Approved, "تم إنشاء أمر المعمل من طلب العميل.", cancellationToken);

        // ReadyForProduction means the sale-side stock requirement has already been satisfied/reserved.
        // Do not issue it again here: this is the explicit no-double-consumption boundary.
        var from = job.Status;
        job.MarkMaterialsAvailable();
        await AddHistoryAsync(job, from, job.Status, "مواد الطلب الأساسية متاحة من مسار المبيعات.", cancellationToken);
        return job.Id;
    }

    public async Task AssignAsync(Guid id, AssignOpticalJobRequest request, CancellationToken cancellationToken = default)
    {
        var job = await GetForUpdateAsync(id, request.RowVersion, cancellationToken);
        if (request.TechnicianId.HasValue)
        {
            var technician = await employees.GetByIdAsync(request.TechnicianId.Value, cancellationToken)
                ?? throw new NotFoundException(nameof(Employee), request.TechnicianId.Value);
            if (!technician.IsActive || !technician.IsTechnician)
                throw new ConflictException("optical_job_technician_invalid", "الموظف المحدد غير فعال أو غير معرف كفني.");
        }
        var previousTechnicianId = job.AssignedTechnicianId;
        var now = timeProvider.GetUtcNow();
        job.AssignTechnician(request.TechnicianId, now);
        jobs.Update(job);
        var action = !previousTechnicianId.HasValue && request.TechnicianId.HasValue
            ? "تعيين الفني"
            : previousTechnicianId.HasValue && request.TechnicianId.HasValue && previousTechnicianId != request.TechnicianId
                ? "إعادة تعيين الفني"
                : request.TechnicianId.HasValue ? "تأكيد تعيين الفني" : "إلغاء تعيين الفني";
        await AddHistoryAsync(job, job.Status, job.Status, action, cancellationToken);
    }

    // Additional consumables have no accounting posting in this version. Do not allow unbalanced stock issues.
    public Task IssueMaterialsAsync(Guid id, IssueOpticalJobMaterialsRequest request, CancellationToken cancellationToken = default) =>
        throw new ConflictException("optical_extra_materials_disabled", "صرف مواد المعمل الإضافية غير متاح حتى اكتمال الترحيل المحاسبي.");

    public async Task StartAsync(Guid id, OpticalJobActionRequest request, CancellationToken cancellationToken = default)
    {
        var job = await GetForUpdateAsync(id, request.RowVersion, cancellationToken);
        if (job.Status is not (OpticalJobStatus.MaterialsAvailable or OpticalJobStatus.MaterialsIssued))
            throw new ConflictException("optical_job_materials_not_available", "لا يمكن بدء العمل قبل توفر المواد المطلوبة.");
        if (!job.AssignedTechnicianId.HasValue)
            throw new ConflictException("optical_job_technician_required", "يجب تعيين فني قبل بدء العمل.");
        if (await HasOpenBlockingBreakageAsync(job.Id, cancellationToken) || await HasAwaitingMaterialRemakeAsync(job.Id, cancellationToken))
            throw new ConflictException("optical_job_blocked", "لا يمكن بدء العمل مع وجود كسر أو إعادة تصنيع بانتظار مواد.");

        var order = await orders.GetAggregateAsync(job.CustomerOrderId, true, cancellationToken)
            ?? throw new NotFoundException(nameof(CustomerOrder), job.CustomerOrderId);
        if (order.Status != CustomerOrderStatus.ReadyForProduction)
            throw new ConflictException("optical_order_not_ready_to_start", "طلب العميل ليس جاهزًا لبدء التصنيع.");
        await sales.IssueInitialMaterialsAsync(job, cancellationToken);
        var from = job.Status;
        job.Start(timeProvider.GetUtcNow());
        await AddHistoryAsync(job, from, job.Status, "تم بدء الإنتاج.", cancellationToken);
        order.StartProduction();
        jobs.Update(job);
        orders.Update(order);
    }

    public async Task SendToQualityControlAsync(Guid id, OpticalJobActionRequest request, CancellationToken cancellationToken = default)
    {
        var job = await GetForUpdateAsync(id, request.RowVersion, cancellationToken);
        if (job.Status != OpticalJobStatus.InProduction)
            throw new ConflictException("optical_job_not_in_production", "يمكن إرسال أمر المعمل لفحص الجودة من حالة قيد الإنتاج فقط.");
        await PrepareRemakesForQcAsync(job.Id, cancellationToken);

        var attempts = await qualityChecks.CountAsync(new Specification<OpticalQualityCheck>().Where(x => x.OpticalJobId == job.Id), cancellationToken);
        var check = OpticalQualityCheck.Create(Guid.NewGuid(), job.Id, checked((int)attempts + 1));
        var sequence = 1;
        foreach (var template in DefaultQcChecklist)
        {
            var item = OpticalQualityCheckItem.Create(Guid.NewGuid(), check.Id, template.Code, template.Name, sequence++);
            check.AddItem(item);
        }
        await qualityChecks.AddAsync(check, cancellationToken);

        var from = job.Status;
        job.SendToQualityControl();
        await AddHistoryAsync(job, from, job.Status, $"إرسال إلى فحص الجودة - المحاولة {check.AttemptNumber}.", cancellationToken);
        jobs.Update(job);
    }

    public async Task CompleteQualityControlAsync(Guid id, Guid qualityCheckId, CompleteOpticalQualityCheckRequest request, CancellationToken cancellationToken = default)
    {
        var job = await GetForUpdateAsync(id, request.RowVersion, cancellationToken);
        if (job.Status != OpticalJobStatus.AwaitingQC)
            throw new ConflictException("optical_job_not_awaiting_qc", "أمر المعمل ليس بانتظار فحص الجودة.");

        var check = await qualityChecks.GetForUpdateAsync(qualityCheckId, cancellationToken)
            ?? throw new NotFoundException(nameof(OpticalQualityCheck), qualityCheckId);
        if (check.OpticalJobId != job.Id || check.Result != OpticalQualityCheckResult.Pending)
            throw new ConflictException("optical_qc_invalid", "جلسة فحص الجودة غير صالحة لهذا الأمر.");
        SalesConcurrency.Ensure(request.QualityCheckRowVersion, check.RowVersion, "فحص الجودة");

        var items = await qualityCheckItems.ListAsync(
            new Specification<OpticalQualityCheckItem>().Where(x => x.QualityCheckId == check.Id).Tracking(), cancellationToken);
        if (items.Count == 0)
            throw new ConflictException("optical_qc_items_missing", "قائمة فحص الجودة غير موجودة.");
        var groupedIncoming = request.Items.GroupBy(x => x.CheckCode, StringComparer.OrdinalIgnoreCase).ToArray();
        if (groupedIncoming.Any(x => x.Count() != 1))
            throw new ConflictException("optical_qc_duplicate_check", "لا يمكن إرسال بند فحص الجودة نفسه أكثر من مرة.");
        var incoming = groupedIncoming.ToDictionary(x => x.Key, x => x.Single(), StringComparer.OrdinalIgnoreCase);
        if (incoming.Count != items.Count || request.Items.Any(x => !Enum.IsDefined(x.Result)))
            throw new ConflictException("optical_qc_items_invalid", "يجب تقييم قائمة الفحوص المحددة فقط.");
        var productionLines = await jobLines.ListAsync(new Specification<OpticalJobLine>().Where(x => x.OpticalJobId == job.Id), cancellationToken);
        var hasLens = productionLines.Any(l => l.LineType == OpticalJobLineType.Lens || l.LineType == OpticalJobLineType.ContactLens);
        var hasFrame = productionLines.Any(l => l.LineType == OpticalJobLineType.Frame);
        foreach (var item in items)
        {
            if (!incoming.TryGetValue(item.CheckCode, out var value))
                throw new ConflictException("optical_qc_incomplete", $"يجب تقييم بند الجودة '{item.CheckName}'.");
            if (value.Result == OAS.Contracts.Sales.Enums.OpticalQualityCheckItemResult.NotChecked)
                throw new ConflictException("optical_qc_incomplete", $"يجب تقييم بند الجودة '{item.CheckName}'.");
            var required = item.CheckCode switch { "POWER" => hasLens, "FRAME" => hasFrame, "ALIGNMENT" => hasFrame, "COSMETIC_CONDITION" => hasLens || hasFrame, _ => false };
            if (required && value.Result == OAS.Contracts.Sales.Enums.OpticalQualityCheckItemResult.NotApplicable)
                throw new ConflictException("optical_qc_required_check", $"فحص '{item.CheckName}' إلزامي لهذا الأمر.");
            item.SetResult((OpticalQualityCheckItemResult)(byte)value.Result, value.Notes);
            qualityCheckItems.Update(item);
        }

        var hasFail = items.Any(x => x.Result == OpticalQualityCheckItemResult.Fail);
        var actor = CurrentUserGuid();
        var now = timeProvider.GetUtcNow();
        var from = job.Status;
        if (request.AcceptWithRemarks && !hasFail)
            throw new ConflictException("optical_qc_acceptance_requires_failure", "القبول بتحفظ يتطلب وجود ملاحظة غير ناجحة.");
        if (!hasFail)
        {
            if (!items.Any(x => x.Result == OpticalQualityCheckItemResult.Pass))
                throw new ConflictException("optical_qc_no_pass", "يجب أن ينجح فحص واحد على الأقل؛ لا يمكن استثناء جميع الفحوص.");
            await EnsureQcCanPassAsync(job.Id, cancellationToken);
            check.CompletePassed(actor, now, true, request.Notes);
            job.PassQualityControl();
            await CompleteEvaluatedRemakesAndBreakagesAsync(job.Id, check.Id, now, cancellationToken);
            await AddHistoryAsync(job, from, job.Status, $"اجتاز فحص الجودة - المحاولة {check.AttemptNumber}.", cancellationToken);
            job.MarkReadyForDelivery(now);
            await sales.MarkReadyForDeliveryAsync(job, cancellationToken);
            await AddHistoryAsync(job, OpticalJobStatus.QCPassed, job.Status, "تم اعتماد الجاهزية تلقائيًا بعد نجاح الجودة.", cancellationToken);
        }
        else if (request.AcceptWithRemarks)
        {
            // Only non-safety cosmetic observations may be accepted; no false pass is stored.
            if (items.Any(x => x.Result == OpticalQualityCheckItemResult.Fail && x.CheckCode != "COSMETIC_CONDITION"))
                throw new ConflictException("optical_qc_unsafe_acceptance", "القبول بتحفظ متاح للملاحظات الشكلية غير المؤثرة على السلامة والوصفة فقط.");
            if (string.IsNullOrWhiteSpace(request.AcceptanceReason) || request.AcceptanceReason.Length > 1000 || (request.Treatments is { Count: > 0 } || request.FailureAction.HasValue || request.RemakeLineId.HasValue))
                throw new ConflictException("optical_qc_acceptance_reason", "وثّق سبب القبول وموافقة العميل عند الحاجة، دون إنشاء معالجة جديدة.");
            await EnsureQcCanPassAsync(job.Id, cancellationToken);
            var reason = request.AcceptanceReason.Trim();
            var notes = string.IsNullOrWhiteSpace(request.Notes) ? reason : reason + " — ملاحظات الفحص: " + request.Notes.Trim();
            check.CompleteAcceptedWithRemarks(actor, now, notes[..Math.Min(notes.Length, 2000)], true);
            // All executed treatments are operationally closed, not marked as a passed inspection.
            // The result check is AcceptedWithRemarks and retains the failed inspection items.
            await CompleteEvaluatedRemakesAndBreakagesAsync(job.Id, check.Id, now, cancellationToken);
            job.AcceptQualityWithRemarks(now);
            await sales.MarkReadyForDeliveryAsync(job, cancellationToken);
            await AddHistoryAsync(job, from, job.Status, "اعتماد الجاهزية بتحفظ: " + reason[..Math.Min(reason.Length, 900)], cancellationToken);
        }
        else
        {
            var requested = request.Treatments is { Count: > 0 } ? request.Treatments.ToArray() :
                request.FailureAction.HasValue && request.RemakeLineId.HasValue && !string.IsNullOrWhiteSpace(request.Reason)
                    ? new[] { new OpticalQualityTreatmentRequest(request.RemakeLineId.Value, request.FailureAction.Value, request.RemakeQuantity, request.Reason!, request.WarehouseId) }
                    : Array.Empty<OpticalQualityTreatmentRequest>();
            if (requested.Length == 0 || requested.Select(x => x.LineId).Distinct().Count() != requested.Length ||
                requested.Any(x => x.LineId == Guid.Empty || x.Quantity <= 0m || string.IsNullOrWhiteSpace(x.Reason) || x.Reason.Length > 1000 || !Enum.IsDefined(x.Action)))
                throw new ConflictException("optical_qc_failure_action_required", "حدد معالجة واحدة صحيحة لكل بند متضرر وسببها.");
            var action = requested.Any(x => x.Action == OAS.Contracts.Sales.Enums.OpticalQcFailureAction.Remake) ? OpticalQcFailureAction.Remake : OpticalQcFailureAction.Rework;
            // A failed job-level checklist does not prove unrelated prior treatments failed. Only mark the affected lines.
            var affectedIds = requested.Select(x => x.LineId).ToArray();
            var previousTreatments = await remakes.ListAsync(new Specification<OpticalJobRemake>().Where(x => x.OpticalJobId == job.Id && affectedIds.Contains(x.OpticalJobLineId) && x.Status == OpticalRemakeStatus.AwaitingQC).Tracking(), cancellationToken);
            foreach (var treatment in previousTreatments)
            {
                treatment.FailQualityControl(check.Id, now);
                remakes.Update(treatment);
                if (treatment.SourceBreakageId is Guid breakageId)
                {
                    var breakage = await breakages.GetForUpdateAsync(breakageId, cancellationToken);
                    if (breakage is not null && breakage.InventoryTransactionId.HasValue && breakage.Status is not (OpticalBreakageStatus.Closed or OpticalBreakageStatus.Cancelled))
                    { breakage.Close(now); breakages.Update(breakage); }
                }
                await AddHistoryAsync(job, job.Status, job.Status, "فشلت معالجة سابقة في فحص الجودة؛ تم حفظ تكلفتها ونتيجتها.", cancellationToken);
            }
            var reason = string.Join("؛ ", requested.Select(x => x.Reason));
            check.CompleteFailed(actor, now, action, reason[..Math.Min(reason.Length, 2000)], true);
            job.FailQualityControl(action);
            await AddHistoryAsync(job, from, job.Status, $"فشل فحص الجودة: {reason[..Math.Min(reason.Length, 900)]}", cancellationToken);
            foreach (var treatment in requested)
            {
                await EnsureNoPendingTreatmentAsync(job.Id, treatment.LineId, cancellationToken);
                await CreateRemakeInternalAsync(job, treatment.LineId, check.Id, null, null,
                    treatment.Quantity, treatment.Reason, treatment.WarehouseId, cancellationToken,
                    isRework: treatment.Action == OAS.Contracts.Sales.Enums.OpticalQcFailureAction.Rework);
            }
        }
        qualityChecks.Update(check);
        jobs.Update(job);
    }

    // Older clients must use the evaluated checklist, not bypass it.
    public Task PassQualityControlAsync(Guid id, OpticalJobActionRequest request, CancellationToken cancellationToken = default) =>
        throw new ConflictException("optical_qc_checklist_required", "اعتمد نتيجة قائمة فحص الجودة كاملة.");

    public async Task<Guid> RecordBreakageAsync(Guid id, RecordOpticalJobBreakageRequest request, CancellationToken cancellationToken = default)
    {
        var job = await GetForUpdateAsync(id, request.RowVersion, cancellationToken);
        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            var existing = await breakages.ListAsync(new Specification<OpticalJobBreakage>()
                .Where(x => x.OpticalJobId == job.Id && x.IdempotencyKey == request.IdempotencyKey), cancellationToken);
            if (existing.Count > 0) return existing[0].Id;
        }
        if (job.Status != OpticalJobStatus.InProduction)
            throw new ConflictException("optical_breakage_state_invalid", "سجل المعالجة أثناء التصنيع، أو من نتيجة فحص الجودة عند الفشل.");
        var line = await jobLines.GetByIdAsync(request.OpticalJobLineId, cancellationToken)
            ?? throw new NotFoundException(nameof(OpticalJobLine), request.OpticalJobLineId);
        if (line.OpticalJobId != job.Id || line.ProductVariantId != request.ProductVariantId)
            throw new ConflictException("optical_breakage_line_mismatch", "سطر أو صنف الكسر لا ينتمي إلى أمر المعمل.");
        if (request.Quantity <= 0m || request.Quantity > line.Quantity)
            throw new ConflictException("optical_breakage_quantity_invalid", "كمية الكسر غير صالحة.");

        await EnsureNoPendingTreatmentAsync(job.Id, line.Id, cancellationToken);
        var actor = CurrentUserGuid();
        var now = timeProvider.GetUtcNow();
        var breakage = OpticalJobBreakage.Create(Guid.NewGuid(), job.Id, line.Id, request.ProductVariantId,
            request.Eye.HasValue ? (EyeSide?)(byte)request.Eye.Value : line.Eye,
            request.Quantity, request.ReasonCode, request.ReasonText, request.TechnicianId ?? job.AssignedTechnicianId,
            request.RequiresReplacement, actor, now, request.IdempotencyKey);
        await breakages.AddAsync(breakage, cancellationToken);

        if (!request.RequiresReplacement)
        {
            // Legacy no-replacement events do not consume another unit.
            breakage.Close(now);
        }
        else
        {
            if (request.WarehouseId is not Guid warehouseId || warehouseId == Guid.Empty)
                throw new ConflictException("optical_breakage_warehouse_required", "يجب تحديد المخزن عند طلب بديل للكسر.");
            await CreateRemakeInternalAsync(job, line.Id, null, breakage.Id, request.ProductVariantId,
                request.Quantity, request.ReasonText ?? request.ReasonCode, warehouseId, cancellationToken);
            // Recording is reservation only; the replacement is issued when the treatment starts.
            breakage.MarkAwaitingReplacement();
        }

        // AddAsync already tracks the new breakage. Update would change its state from Added
        // to Modified before the first INSERT, leaving the linked remake without its principal.
        // EF also detects any changes if an intermediate save has already inserted the breakage.
        jobs.Update(job); // Advance the aggregate row version; concurrent repair commands must retry.
        await AddHistoryAsync(job, job.Status, job.Status, $"تسجيل كسر: {request.ReasonCode}.", cancellationToken, request.IdempotencyKey, breakage.TechnicianId);
        return breakage.Id;
    }

    public async Task<Guid> CreateRemakeAsync(Guid id, CreateOpticalJobRemakeRequest request, CancellationToken cancellationToken = default)
    {
        var job = await GetForUpdateAsync(id, request.RowVersion, cancellationToken);
        if (!job.IsActive || job.Status is OpticalJobStatus.Delivered or OpticalJobStatus.Cancelled)
            throw new ConflictException("optical_remake_job_closed", "لا يمكن إنشاء إعادة تصنيع لأمر معمل مُسلَّم أو مُلغى.");
        if (job.Status != OpticalJobStatus.InProduction)
            throw new ConflictException("optical_remake_job_state_invalid", "إضافة معالجة يدوية متاحة أثناء التصنيع فقط.");
        await EnsureNoPendingTreatmentAsync(job.Id, request.OpticalJobLineId, cancellationToken);
        if (request.SourceBreakageId.HasValue || request.SourceQualityCheckId.HasValue)
            throw new ConflictException("optical_treatment_source_managed", "تربط المعالجة بمصدرها تلقائيًا.");
        var remake = await CreateRemakeInternalAsync(job, request.OpticalJobLineId, null,
            null, request.ProductVariantId, request.Quantity, request.Reason, request.WarehouseId, cancellationToken, request.IsRework);
        jobs.Update(job);
        return remake.Id;
    }

    public async Task StartRemakeAsync(Guid id, Guid remakeId, OpticalJobRemakeActionRequest request, CancellationToken cancellationToken = default)
    {
        var job = await GetForUpdateAsync(id, request.RowVersion, cancellationToken);
        var remake = await remakes.GetForUpdateAsync(remakeId, cancellationToken)
            ?? throw new NotFoundException(nameof(OpticalJobRemake), remakeId);
        if (remake.OpticalJobId != job.Id) throw new ConflictException("optical_remake_job_mismatch", "إعادة التصنيع لا تخص أمر المعمل.");
        SalesConcurrency.Ensure(request.RemakeRowVersion, remake.RowVersion, "إعادة التصنيع");
        if (job.Status is not (OpticalJobStatus.InProduction or OpticalJobStatus.AwaitingQC or OpticalJobStatus.QCPassed))
            throw new ConflictException("optical_remake_job_state", "يجب أن يكون أمر المعمل في التصنيع أو فحص الجودة لمعالجة السجلات العالقة.");
        if (request.CancellationReason is not null)
        {
            await CancelPendingTreatmentAsync(job, remake, request.CancellationReason, cancellationToken);
            return;
        }
        if (request.ChangeWarehouseOnly)
        {
            await ChangeWaitingWarehouseAsync(job, remake, request.WarehouseId, cancellationToken);
            return;
        }
        var reopenOnly = job.Status == OpticalJobStatus.QCPassed && remake.Status is (OpticalRemakeStatus.InProduction or OpticalRemakeStatus.AwaitingQC)
            || job.Status == OpticalJobStatus.AwaitingQC && remake.Status == OpticalRemakeStatus.InProduction;
        if (!reopenOnly && remake.Status is not (OpticalRemakeStatus.Open or OpticalRemakeStatus.Ready or OpticalRemakeStatus.AwaitingMaterials))
            throw new ConflictException("optical_remake_not_ready", "إعادة التصنيع بدأت بالفعل أو ليست قابلة للبدء.");

        var now = timeProvider.GetUtcNow();
        if (job.Status != OpticalJobStatus.InProduction)
        {
            var previous = job.Status;
            var pendingChecks = await qualityChecks.ListAsync(new Specification<OpticalQualityCheck>()
                .Where(x => x.OpticalJobId == job.Id && x.Result == OpticalQualityCheckResult.Pending).Tracking(), cancellationToken);
            foreach (var pending in pendingChecks)
            {
                pending.Interrupt(CurrentUserGuid(), now, "إعادة فتح التصنيع لاستكمال معالجة سابقة.");
                qualityChecks.Update(pending);
            }
            job.ReturnToProductionForTreatment();
            await AddHistoryAsync(job, previous, job.Status, "استئناف معالجة معلقة قبل إعادة الفحص.", cancellationToken);
        }
        if (reopenOnly) { jobs.Update(job); return; }
        if (!remake.IsRework && remake.ProductVariantId is Guid variantId)
        {
            OpticalJobBreakage? sourceBreakage = null;
            if (remake.SourceBreakageId is Guid breakageId)
            {
                sourceBreakage = await breakages.GetForUpdateAsync(breakageId, cancellationToken)
                    ?? throw new NotFoundException(nameof(OpticalJobBreakage), breakageId);
                if (sourceBreakage.OpticalJobId != job.Id || sourceBreakage.OpticalJobLineId != remake.OpticalJobLineId ||
                    sourceBreakage.ProductVariantId != variantId || sourceBreakage.Quantity != remake.Quantity || !sourceBreakage.RequiresReplacement ||
                    sourceBreakage.Status is OpticalBreakageStatus.Cancelled or OpticalBreakageStatus.Closed)
                    throw new ConflictException("optical_remake_breakage_mismatch", "بيانات الكسر لا تطابق إعادة التصنيع.");
            }

            // A linked breakage already paid for its replacement at recording/receipt time.
            // Do not check availability or issue that unit again (including when stock is now zero).
            if (sourceBreakage?.InventoryTransactionId is null)
            {
                if ((remake.ReplacementWarehouseId ?? request.WarehouseId) is not Guid warehouseId || warehouseId == Guid.Empty)
                    throw new ConflictException("optical_remake_warehouse_required", "اختر مخزن البديل قبل البدء.");
                remake.ConfigureTreatment(false, warehouseId);
                var reserved = await inventory.ReserveReplacementAsync(job.Id, remake.Id, warehouseId, variantId, remake.Quantity, now, cancellationToken);
                if (reserved < remake.Quantity)
                {
                    var demandId = remake.ReplacementPurchaseRequestLineId;
                    if (!demandId.HasValue || !await purchasing.IsReplacementDemandValidAsync(demandId.Value, cancellationToken))
                    {
                        var line = await jobLines.GetByIdAsync(remake.OpticalJobLineId, cancellationToken)
                            ?? throw new NotFoundException(nameof(OpticalJobLine), remake.OpticalJobLineId);
                        demandId = await purchasing.CreateReplacementDemandAsync(job, line, warehouseId, variantId,
                            remake.Quantity - reserved, DateOnly.FromDateTime(now.UtcDateTime), remake.Reason, cancellationToken);
                    }
                    remake.MarkAwaitingMaterials(demandId);
                    remakes.Update(remake);
                    jobs.Update(job);
                    if (sourceBreakage is not null) { sourceBreakage.MarkAwaitingReplacement(); breakages.Update(sourceBreakage); }
                    await AddHistoryAsync(job, job.Status, job.Status, "البديل غير مكتمل؛ تم حجز المتاح ومتابعة توريد الناقص.", cancellationToken);
                    return;
                }
                if (remake.Status == OpticalRemakeStatus.AwaitingMaterials)
                    await DetachDemandAsync(job, remake, now, cancellationToken);
                // Release reservation quantity for the actual outbound movement, inside the same UoW.
                await inventory.ReleaseReplacementAsync(remake.Id, now, true, cancellationToken);
                if (sourceBreakage is not null)
                {
                    var scrap = await inventory.ScrapAsync(sourceBreakage.Id, job.JobCode, warehouseId, variantId,
                        remake.Quantity, CurrentUserText(), now, cancellationToken);
                    Guid? journalId = scrap.TotalCostBase > 0m ? await accounting.PostBreakageAsync(sourceBreakage, warehouseId, scrap.TotalCostBase, CurrentUserGuid(), now, cancellationToken) : null;
                    sourceBreakage.LinkScrap(scrap.InventoryTransactionId, journalId);
                    sourceBreakage.MarkReplacementAvailable();
                    breakages.Update(sourceBreakage);
                }
                else
                {
                    // Stable remake id is the idempotency key of the extra issue and journal.
                    var issue = await inventory.IssueMaterialsAsync(job.Id, remake.Id, job.JobCode, warehouseId,
                        [new OpticalJobMaterialIssueLine(variantId, remake.Quantity)], CurrentUserText(), now, cancellationToken);
                    if (issue.TotalCostBase > 0m)
                        await accounting.PostRemakeAsync(remake, warehouseId, issue.TotalCostBase, CurrentUserGuid(), now, cancellationToken);
                }
            }
        }
        if (remake.Status != OpticalRemakeStatus.Ready) remake.MarkReady();
        remake.Start(now);
        remakes.Update(remake);
        jobs.Update(job);
        await AddHistoryAsync(job, job.Status, job.Status, $"بدء {(remake.IsRework ? "إعادة عمل" : "إعادة تصنيع")} {remake.Id:D}.", cancellationToken);
    }

    private async Task<string> DetachDemandAsync(OpticalJob job, OpticalJobRemake remake, DateTimeOffset now, CancellationToken ct)
    {
        if (remake.ReplacementPurchaseRequestLineId is not Guid demand) return "لا يوجد طلب توريد سابق.";
        var shared = await remakes.CountAsync(new Specification<OpticalJobRemake>().Where(x => x.Id != remake.Id && x.ReplacementPurchaseRequestLineId == demand), ct) > 0;
        var note = await purchasing.ReleaseReplacementDemandAsync(job, demand, !shared, now, ct);
        remake.DetachPurchaseDemand();
        await AddHistoryAsync(job, job.Status, job.Status, note, ct);
        return note;
    }

    private async Task CancelPendingTreatmentAsync(OpticalJob job, OpticalJobRemake remake, string reason, CancellationToken ct)
    {
        if (job.Status != OpticalJobStatus.InProduction || remake.StartedAtUtc.HasValue ||
            remake.Status is not (OpticalRemakeStatus.Open or OpticalRemakeStatus.Ready or OpticalRemakeStatus.AwaitingMaterials) || remake.SourceQualityCheckId.HasValue)
            throw new ConflictException("optical_treatment_cancel_locked", "لا يمكن إلغاء معالجة بدأت أو معالجة لازمة لفشل الجودة. يجب تصحيحها دون فقد آثارها.");
        if (remake.SourceBreakageId.HasValue)
            throw new ConflictException("optical_treatment_breakage_required", "لا يمكن إلغاء معالجة كسر حقيقي دون تحديد مصير المادة المتضررة.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500) throw new ConflictException("optical_treatment_cancel_reason", "حدد سبب إلغاء لا يتجاوز 500 حرف.");
        var now = timeProvider.GetUtcNow();
        await inventory.ReleaseReplacementAsync(remake.Id, now, false, ct);
        await DetachDemandAsync(job, remake, now, ct);
        remake.Cancel();
        remakes.Update(remake);
        jobs.Update(job);
        await AddHistoryAsync(job, job.Status, job.Status, $"إلغاء معالجة قبل الصرف: {reason}", ct);
    }

    private async Task ChangeWaitingWarehouseAsync(OpticalJob job, OpticalJobRemake remake, Guid? warehouseId, CancellationToken ct)
    {
        if (remake.Status != OpticalRemakeStatus.AwaitingMaterials || remake.StartedAtUtc.HasValue || remake.IsRework || remake.ProductVariantId is not Guid variantId)
            throw new ConflictException("optical_remake_warehouse_locked", "تغيير المخزن متاح فقط قبل صرف البديل وللمعالجات المنتظرة للمواد.");
        if (warehouseId is not Guid target || target == Guid.Empty)
            throw new ConflictException("optical_remake_warehouse_required", "اختر مخزن البديل.");
        if (remake.SourceBreakageId is Guid sourceId)
        {
            var source = await breakages.GetForUpdateAsync(sourceId, ct);
            if (source is null || source.OpticalJobId != job.Id || source.OpticalJobLineId != remake.OpticalJobLineId ||
                source.ProductVariantId != variantId || source.Quantity != remake.Quantity || !source.RequiresReplacement ||
                source.InventoryTransactionId.HasValue || source.Status is OpticalBreakageStatus.Closed or OpticalBreakageStatus.Cancelled)
                throw new ConflictException("optical_remake_warehouse_locked", "لا يمكن تغيير مخزن معالجة كسر مصروفة أو غير صالحة.");
        }
        var now = timeProvider.GetUtcNow();
        var ownReserved = await inventory.GetReservedReplacementAsync(remake.Id, target, variantId, ct);
        if (await inventory.GetAvailableQuantityAsync(target, variantId, ct) + ownReserved < remake.Quantity)
            throw new ConflictException("optical_remake_materials_unavailable", "الكمية المتاحة في المخزن المختار غير كافية.");
        if (remake.ReplacementWarehouseId != target)
            await inventory.ReleaseReplacementAsync(remake.Id, now, false, ct);
        var reserved = await inventory.ReserveReplacementAsync(job.Id, remake.Id, target, variantId, remake.Quantity, now, ct);
        if (reserved < remake.Quantity)
            throw new ConflictException("optical_remake_materials_unavailable", "تغير رصيد المخزن المختار؛ حدّث الأمر.");
        await DetachDemandAsync(job, remake, now, ct);
        remake.ChangeWaitingWarehouse(target);
        remakes.Update(remake);
        jobs.Update(job);
        await AddHistoryAsync(job, job.Status, job.Status, "تم اعتماد المخزن وحجز البديل دون صرف.", ct);
    }

    public async Task SendRemakeToQualityControlAsync(Guid id, Guid remakeId, OpticalJobRemakeActionRequest request, CancellationToken cancellationToken = default)
    {
        var job = await GetForUpdateAsync(id, request.RowVersion, cancellationToken);
        var remake = await remakes.GetForUpdateAsync(remakeId, cancellationToken)
            ?? throw new NotFoundException(nameof(OpticalJobRemake), remakeId);
        if (remake.OpticalJobId != job.Id) throw new ConflictException("optical_remake_job_mismatch", "إعادة التصنيع لا تخص أمر المعمل.");
        SalesConcurrency.Ensure(request.RemakeRowVersion, remake.RowVersion, "إعادة التصنيع");
        if (job.Status != OpticalJobStatus.InProduction)
            throw new ConflictException("optical_remake_job_state", "يجب أن يكون أمر المعمل في الإنتاج قبل إرسال إعادة التصنيع إلى فحص الجودة.");

        if (remake.Status is not (OpticalRemakeStatus.InProduction or OpticalRemakeStatus.AwaitingQC))
            throw new ConflictException("optical_remake_not_in_production", "ابدأ إعادة التصنيع أولًا.");
        await PrepareRemakesForQcAsync(job.Id, cancellationToken);
        var from = job.Status;
        job.SendToQualityControl();
        var attempts = await qualityChecks.CountAsync(new Specification<OpticalQualityCheck>().Where(x => x.OpticalJobId == job.Id), cancellationToken);
        var check = OpticalQualityCheck.Create(Guid.NewGuid(), job.Id, checked((int)attempts + 1));
        var seq = 1;
        foreach (var template in DefaultQcChecklist)
            check.AddItem(OpticalQualityCheckItem.Create(Guid.NewGuid(), check.Id, template.Code, template.Name, seq++));
        await qualityChecks.AddAsync(check, cancellationToken);
        await AddHistoryAsync(job, from, job.Status, $"إرسال المعالجة إلى فحص الجودة - المحاولة {check.AttemptNumber}.", cancellationToken);
        jobs.Update(job);
    }

    public async Task MarkReadyAsync(Guid id, OpticalJobActionRequest request, CancellationToken cancellationToken = default)
    {
        var job = await GetForUpdateAsync(id, request.RowVersion, cancellationToken);
        if (job.Status != OpticalJobStatus.QCPassed)
            throw new ConflictException("optical_job_qc_required", "يجب تسجيل اجتياز فحص الجودة أولًا قبل جعل أمر المعمل جاهزًا للتسليم.");
        if (await HasOpenBlockingBreakageAsync(job.Id, cancellationToken))
            throw new ConflictException("optical_job_breakage_open", "لا يمكن جعل الأمر جاهزًا مع وجود كسر مفتوح.");
        if (await HasOpenRemakeAsync(job.Id, cancellationToken))
            throw new ConflictException("optical_job_remake_open", "لا يمكن جعل الأمر جاهزًا مع وجود إعادة تصنيع مفتوحة.");

        var latest = (await qualityChecks.ListAsync(new Specification<OpticalQualityCheck>().Where(x => x.OpticalJobId == job.Id), cancellationToken))
            .OrderByDescending(x => x.AttemptNumber).FirstOrDefault();
        if (latest?.Result != OpticalQualityCheckResult.Passed)
            throw new ConflictException("optical_job_latest_qc_not_passed", "آخر محاولة لفحص الجودة لم تجتز بنجاح.");


        var from = job.Status;
        job.MarkReadyForDelivery(timeProvider.GetUtcNow());
        await AddHistoryAsync(job, from, job.Status, "اجتاز آخر فحص جودة ولا توجد عوائق مفتوحة.", cancellationToken);
        jobs.Update(job);
        await sales.MarkReadyForDeliveryAsync(job, cancellationToken);
    }

    public Task DeliverAsync(Guid id, OpticalJobActionRequest request, CancellationToken cancellationToken = default) =>
        throw new ConflictException("optical_delivery_owned_by_sales", "التسليم من طلبات العملاء فقط.");

    public Task CancelAsync(Guid id, OpticalJobActionRequest request, CancellationToken cancellationToken = default) =>
        throw new ConflictException("optical_cancel_owned_by_sales", "إلغاء أمر المعمل يتم من طلب العميل حتى لا تتعارض الحالات والآثار المالية والمخزنية.");

    public Task<OpticalJobDetailsDto> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        queryService.GetDetailsAsync(id, cancellationToken);

    public async Task<IReadOnlyList<OpticalJobWorkQueueDto>> GetWorkQueueAsync(CancellationToken cancellationToken = default)
    {
        var page = await queryService.GetWorkQueueAsync(new OpticalJobWorkQueueRequest
        {
            PageNumber = 1,
            PageSize = PageRequest.MaximumPageSize,
            SortBy = "RequiredDate"
        }, cancellationToken);
        return page.Items;
    }

    private async Task<OpticalJobRemake> CreateRemakeInternalAsync(OpticalJob job, Guid lineId, Guid? sourceQcId,
        Guid? sourceBreakageId, Guid? productVariantId, decimal quantity, string reason, Guid? warehouseId,
        CancellationToken cancellationToken, bool isRework = false)
    {
        var line = await jobLines.GetByIdAsync(lineId, cancellationToken)
            ?? throw new NotFoundException(nameof(OpticalJobLine), lineId);
        if (line.OpticalJobId != job.Id)
            throw new ConflictException("optical_remake_line_mismatch", "سطر إعادة التصنيع لا ينتمي إلى أمر المعمل.");
        if (quantity <= 0m || quantity > line.Quantity)
            throw new ConflictException("optical_remake_quantity_invalid", "كمية إعادة التصنيع غير صالحة.");
        if (productVariantId.HasValue && productVariantId != line.ProductVariantId)
            throw new ConflictException("optical_remake_variant_mismatch", "صنف إعادة التصنيع لا يطابق البند الأصلي.");
        var variantId = isRework ? null : line.ProductVariantId;
        if (variantId.HasValue && (!warehouseId.HasValue || warehouseId == Guid.Empty) && sourceQcId.HasValue)
            throw new ConflictException("optical_remake_warehouse_required", "حدد مخزن البديل لإعادة التصنيع.");
        var remake = OpticalJobRemake.Create(Guid.NewGuid(), job.Id, sourceQcId, sourceBreakageId, line.Id,
            variantId, quantity, reason, CurrentUserGuid(), timeProvider.GetUtcNow());

        remake.ConfigureTreatment(isRework, isRework ? null : warehouseId);
        if (isRework) remake.MarkReady();
        if (variantId.HasValue && warehouseId.HasValue && !isRework)
        {
            var reserved = await inventory.ReserveReplacementAsync(job.Id, remake.Id, warehouseId.Value, variantId.Value, quantity, timeProvider.GetUtcNow(), cancellationToken);
            if (reserved >= quantity)
                remake.MarkReady();
            else
            {
                var purchaseLineId = await purchasing.CreateReplacementDemandAsync(job, line, warehouseId.Value,
                    variantId.Value, quantity - reserved, DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime), reason, cancellationToken);
                remake.MarkAwaitingMaterials(purchaseLineId);
            }
        }
        await remakes.AddAsync(remake, cancellationToken);
        await AddHistoryAsync(job, job.Status, job.Status, $"إنشاء {(isRework ? "إعادة عمل" : "إعادة تصنيع")}: {reason}", cancellationToken);
        return remake;
    }

    private async Task EnsureNoPendingTreatmentAsync(Guid jobId, Guid lineId, CancellationToken ct)
    {
        // A failed QC can require a new physical unit after the prior treatment was executed.
        // Only an unexecuted/in-progress treatment of the same line blocks a duplicate.
        if (await remakes.CountAsync(new Specification<OpticalJobRemake>().Where(x =>
            x.OpticalJobId == jobId && x.OpticalJobLineId == lineId &&
            (x.Status == OpticalRemakeStatus.Open || x.Status == OpticalRemakeStatus.Ready ||
             x.Status == OpticalRemakeStatus.AwaitingMaterials || x.Status == OpticalRemakeStatus.InProduction)), ct) > 0)
            throw new ConflictException("optical_treatment_already_open", "توجد معالجة لهذا البند لم تستكمل؛ نفذها أولًا.");
    }

    private async Task PrepareRemakesForQcAsync(Guid jobId, CancellationToken ct)
    {
        var open = await remakes.ListAsync(new Specification<OpticalJobRemake>().Where(x => x.OpticalJobId == jobId &&
            x.Status != OpticalRemakeStatus.Completed && x.Status != OpticalRemakeStatus.Cancelled && x.Status != OpticalRemakeStatus.FailedQC).Tracking(), ct);
        if (open.Any(x => x.Status is not (OpticalRemakeStatus.InProduction or OpticalRemakeStatus.AwaitingQC)))
            throw new ConflictException("optical_job_remake_open", "ابدأ جميع عمليات إعادة التصنيع قبل إرسال الأمر للجودة.");
        var pendingBreakages = await breakages.ListAsync(new Specification<OpticalJobBreakage>().Where(x => x.OpticalJobId == jobId &&
            x.Status != OpticalBreakageStatus.Closed && x.Status != OpticalBreakageStatus.Cancelled), ct);
        if (pendingBreakages.Any(x => !x.InventoryTransactionId.HasValue || !open.Any(y => y.SourceBreakageId == x.Id)))
            throw new ConflictException("optical_job_breakage_open", "أكمل معالجة الكسور والبدائل قبل فحص الجودة.");
        foreach (var remake in open.Where(x => x.Status == OpticalRemakeStatus.InProduction))
        { remake.SendToQc(); remakes.Update(remake); }
    }

    private async Task EnsureQcCanPassAsync(Guid jobId, CancellationToken ct)
    {
        var open = await remakes.ListAsync(new Specification<OpticalJobRemake>().Where(x => x.OpticalJobId == jobId &&
            x.Status != OpticalRemakeStatus.Completed && x.Status != OpticalRemakeStatus.Cancelled && x.Status != OpticalRemakeStatus.FailedQC), ct);
        if (open.Any(x => x.Status != OpticalRemakeStatus.AwaitingQC))
            throw new ConflictException("optical_qc_remake_pending", "توجد معالجة جديدة لم تُنفذ. سجّل فشل الفحص وأعد العمل قبل اجتياز الجودة.");
        var pendingBreakages = await breakages.ListAsync(new Specification<OpticalJobBreakage>().Where(x => x.OpticalJobId == jobId &&
            x.Status != OpticalBreakageStatus.Closed && x.Status != OpticalBreakageStatus.Cancelled), ct);
        if (pendingBreakages.Any(x => !x.InventoryTransactionId.HasValue || !open.Any(y => y.SourceBreakageId == x.Id)))
            throw new ConflictException("optical_qc_breakage_pending", "لا يمكن اجتياز الجودة مع وجود كسر غير معالج.");
    }

    private async Task CompleteEvaluatedRemakesAndBreakagesAsync(Guid jobId, Guid qualityCheckId, DateTimeOffset now, CancellationToken ct)
    {
        var remakeRows = await remakes.ListAsync(new Specification<OpticalJobRemake>()
            .Where(x => x.OpticalJobId == jobId && x.Status == OpticalRemakeStatus.AwaitingQC).Tracking(), ct);
        foreach (var remake in remakeRows)
        {
            remake.Complete(now, qualityCheckId);
            remakes.Update(remake);
            if (!remake.SourceBreakageId.HasValue) continue;
            var breakage = await breakages.GetForUpdateAsync(remake.SourceBreakageId.Value, ct);
            if (breakage is not null && breakage.Status is not (OpticalBreakageStatus.Closed or OpticalBreakageStatus.Cancelled))
            {
                breakage.Close(now);
                breakages.Update(breakage);
            }
        }
    }

    private async Task<OpticalJob> GetForUpdateAsync(Guid id, string rowVersion, CancellationToken cancellationToken)
    {
        var job = await jobs.GetForUpdateAsync(id, cancellationToken)
            ?? throw new NotFoundException(nameof(OpticalJob), id);
        SalesConcurrency.Ensure(rowVersion, job.RowVersion, "أمر المعمل");
        return job;
    }

    private async Task AddHistoryAsync(OpticalJob job, OpticalJobStatus? from, OpticalJobStatus to, string? reason,
        CancellationToken cancellationToken, string? correlationId = null, Guid? technicianOverride = null)
    {
        var technicianId = technicianOverride ?? job.AssignedTechnicianId;
        var technician = technicianId.HasValue ? await employees.GetByIdAsync(technicianId.Value, cancellationToken) : null;
        var correlation = string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString("N") : correlationId;
        await statusHistory.AddAsync(OpticalJobStatusHistory.Create(Guid.NewGuid(), job.Id, from, to, reason,
            CurrentUserGuid(), timeProvider.GetUtcNow(), correlation, technicianId, technician?.DisplayName), cancellationToken);
    }

    private async Task<bool> HasOpenBlockingBreakageAsync(Guid jobId, CancellationToken ct) =>
        await breakages.CountAsync(new Specification<OpticalJobBreakage>().Where(x => x.OpticalJobId == jobId &&
            x.Status != OpticalBreakageStatus.Closed && x.Status != OpticalBreakageStatus.Cancelled), ct) > 0;

    private async Task<bool> HasOpenRemakeAsync(Guid jobId, CancellationToken ct) =>
        await remakes.CountAsync(new Specification<OpticalJobRemake>().Where(x => x.OpticalJobId == jobId &&
            x.Status != OpticalRemakeStatus.Completed && x.Status != OpticalRemakeStatus.Cancelled && x.Status != OpticalRemakeStatus.FailedQC), ct) > 0;

    private async Task<bool> HasAwaitingMaterialRemakeAsync(Guid jobId, CancellationToken ct) =>
        await remakes.CountAsync(new Specification<OpticalJobRemake>().Where(x => x.OpticalJobId == jobId &&
            x.Status == OpticalRemakeStatus.AwaitingMaterials), ct) > 0;

    private Guid CurrentUserGuid() => Guid.TryParse(currentUser.UserId, out var id) && id != Guid.Empty
        ? id
        : new Guid("00000000-0000-0000-0000-000000000001");

    private string CurrentUserText() => string.IsNullOrWhiteSpace(currentUser.UserId) ? "system" : currentUser.UserId!;

    private static OpticalJobLineType MapLineType(SalesLineType type) => type switch
    {
        SalesLineType.Frame => OpticalJobLineType.Frame,
        SalesLineType.Lens => OpticalJobLineType.Lens,
        SalesLineType.Service => OpticalJobLineType.Service,
        SalesLineType.Accessory => OpticalJobLineType.Accessory,
        _ => OpticalJobLineType.Other
    };
}
