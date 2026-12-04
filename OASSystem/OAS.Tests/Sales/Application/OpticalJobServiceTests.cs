using Microsoft.EntityFrameworkCore;
using OAS.Infrastructure.Persistence;
using OAS.Infrastructure.Persistence.Repositories.Generic;
using NUnit.Framework;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Common.Exceptions;
using OAS.Application.Abstractions.Security;
using OAS.Application.Sales.Abstractions;
using OAS.Application.Sales.OpticalJobs.Services;
using OAS.Contracts.Sales.OpticalJobs;
using OAS.Domain.Accounting.Enums;
using OAS.Domain.Common.Entities;
using OAS.Domain.Features.Employees.Entities;
using OAS.Domain.Features.Employees.ValueObjects;
using OAS.Domain.Sales.Entities;
using OAS.Domain.Sales.Enums;
using OAS.Tests.Inventory.Fakes;

namespace OAS.Tests.Sales.Application;

[TestFixture]
public sealed class OpticalJobServiceTests
{
    [Test]
    public async Task AssignAndStart_KeepHistoricalTechnicianAndRecordingUser()
    {
        var order = CreateOrder(CustomerOrderStatus.ReadyForProduction);
        var jobs = new FakeGenericRepository<OpticalJob, Guid>();
        var history = new FakeGenericRepository<OpticalJobStatusHistory, Guid>();
        var first = Employee.Create(Guid.NewGuid(), "EMP-01", "First", "Technician", ContactInfo.Empty,
            Guid.NewGuid(), null, null, null, false, true, false, true);
        var second = Employee.Create(Guid.NewGuid(), "EMP-02", "Second", "Technician", ContactInfo.Empty,
            Guid.NewGuid(), null, null, null, false, true, false, true);
        var service = CreateService(order, jobs, historyRepo: history, employeeRows: [first, second]);
        var id = await service.CreateAsync(new CreateOpticalJobRequest(order.Id, null, order.RequiredDate, null, []));
        var job = jobs.Items.Single(x => x.Id == id);
        typeof(OpticalJob).GetProperty(nameof(OpticalJob.RowVersion))!.SetValue(job, new byte[] { 1 });
        var version = Convert.ToBase64String(job.RowVersion);
        await service.AssignAsync(id, new AssignOpticalJobRequest(first.Id, version));
        await service.StartAsync(id, new OpticalJobActionRequest(version));
        await service.AssignAsync(id, new AssignOpticalJobRequest(second.Id, version));
        var started = history.Items.Single(x => x.Reason == "تم بدء الإنتاج.");
        Assert.Multiple(() =>
        {
            Assert.That(started.TechnicianId, Is.EqualTo(first.Id));
            Assert.That(started.TechnicianName, Is.EqualTo(first.DisplayName));
            Assert.That(started.ChangedBy, Is.EqualTo(Guid.Parse(new TestCurrentUser().UserId!)));
            Assert.That(history.Items.Last().TechnicianId, Is.EqualTo(second.Id));
            Assert.That(history.Items.First().TechnicianId, Is.Null);
        });
    }

    [Test]
    public async Task Create_ReadyForProductionOrder_CreatesSingleMaterialsAvailableJob()
    {
        var order = CreateOrder(CustomerOrderStatus.ReadyForProduction);
        var jobs = new FakeGenericRepository<OpticalJob, Guid>();
        var service = CreateService(order, jobs);

        var id = await service.CreateAsync(new CreateOpticalJobRequest(order.Id, null, order.RequiredDate, "lab", []));
        var job = jobs.Items.Single(x => x.Id == id);

        Assert.Multiple(() =>
        {
            Assert.That(job.CustomerOrderId, Is.EqualTo(order.Id));
            Assert.That(job.Status, Is.EqualTo(OpticalJobStatus.MaterialsAvailable));
            Assert.That(job.Lines.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Create_SecondActiveJobForSameOrder_IsRejected()
    {
        var order = CreateOrder(CustomerOrderStatus.ReadyForProduction);
        var jobs = new FakeGenericRepository<OpticalJob, Guid>();
        var service = CreateService(order, jobs);
        var request = new CreateOpticalJobRequest(order.Id, null, order.RequiredDate, null, []);

        await service.CreateAsync(request);
        Assert.ThrowsAsync<ConflictException>(async () => await service.CreateAsync(request));
    }

    [Test]
    public void Create_OrderWithoutCompleteMaterials_IsRejected()
    {
        var order = CreateOrder(CustomerOrderStatus.AwaitingStock);
        var service = CreateService(order, new FakeGenericRepository<OpticalJob, Guid>());

        Assert.ThrowsAsync<ConflictException>(async () => await service.CreateAsync(
            new CreateOpticalJobRequest(order.Id, null, order.RequiredDate, null, [])));
    }

    private const string Version = "AQ==";

    [Test]
    public async Task Breakage_LastReplacement_ReservesThenIssuesExactlyOnce()
    {
        var f = await CreateInProductionAsync(1m);
        await f.Service.RecordBreakageAsync(f.Job.Id, new RecordOpticalJobBreakageRequest(f.Line.Id,
            f.Line.ProductVariantId!.Value, null, 1m, "LAB_BREAKAGE", "broken", null, true, f.WarehouseId, Version));
        var remake = f.Remakes.Items.Single();
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        Assert.That(f.Inventory.Available, Is.Zero);
        Assert.That(f.Inventory.ScrapCalls, Is.Zero);
        Assert.That(f.Accounting.BreakageCalls, Is.Zero);
        await f.Service.StartRemakeAsync(f.Job.Id, remake.Id, new OpticalJobRemakeActionRequest(Version, Version));
        Assert.Multiple(() => {
            Assert.That(remake.Status, Is.EqualTo(OpticalRemakeStatus.InProduction));
            Assert.That(f.Inventory.ScrapCalls, Is.EqualTo(1));
            Assert.That(f.Inventory.IssueCalls, Is.Zero);
            Assert.That(f.Accounting.BreakageCalls, Is.EqualTo(1));
        });
        await f.Service.SendToQualityControlAsync(f.Job.Id, new OpticalJobActionRequest(Version));
        Assert.That(remake.Status, Is.EqualTo(OpticalRemakeStatus.AwaitingQC));
    }

    // Use the actual EF repository and SQL Server model without connecting to a database.
    // The original code changed the newly tracked breakage to Modified before SaveChanges.
    [TestCase(true, 1, OpticalBreakageStatus.AwaitingReplacement, OpticalRemakeStatus.Ready)]
    [TestCase(true, 0, OpticalBreakageStatus.AwaitingReplacement, OpticalRemakeStatus.AwaitingMaterials)]
    [TestCase(false, 1, OpticalBreakageStatus.Closed, null)]
    public async Task RecordBreakage_NewEntitiesRemainAddedUntilSave(bool requiresReplacement, int available,
        OpticalBreakageStatus expectedBreakageStatus, OpticalRemakeStatus? expectedRemakeStatus)
    {
        using var context = new OasDbContext(new DbContextOptionsBuilder<OasDbContext>()
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=tracking_only;Trusted_Connection=True;")
            .Options);
        var breakageRepository = new TrackingOnlyRepository<OpticalJobBreakage>(context);
        var remakeRepository = new TrackingOnlyRepository<OpticalJobRemake>(context);
        var f = await CreateInProductionAsync(available, breakageRepository, remakeRepository);

        var id = await f.Service.RecordBreakageAsync(f.Job.Id, new RecordOpticalJobBreakageRequest(f.Line.Id,
            f.Line.ProductVariantId!.Value, null, 1m, "LAB_BREAKAGE", "broken", null,
            requiresReplacement, requiresReplacement ? f.WarehouseId : null, Version));
        var breakage = context.ChangeTracker.Entries<OpticalJobBreakage>().Single();
        var remakes = context.ChangeTracker.Entries<OpticalJobRemake>().ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(breakage.Entity.Id, Is.EqualTo(id));
            Assert.That(breakage.State, Is.EqualTo(EntityState.Added));
            Assert.That(breakage.Entity.Status, Is.EqualTo(expectedBreakageStatus));
            Assert.That(remakes.Length, Is.EqualTo(requiresReplacement ? 1 : 0));
            Assert.That(f.Inventory.ScrapCalls, Is.Zero);
            Assert.That(f.Accounting.BreakageCalls, Is.Zero);
            Assert.That(f.Purchasing.Calls, Is.EqualTo(requiresReplacement && available == 0 ? 1 : 0));
            if (remakes.Length == 1)
            {
                Assert.That(remakes[0].State, Is.EqualTo(EntityState.Added));
                Assert.That(remakes[0].Entity.SourceBreakageId, Is.EqualTo(id));
                Assert.That(remakes[0].Entity.Status, Is.EqualTo(expectedRemakeStatus));
            }
        });
    }

    [Test]
    public async Task IndependentRemake_StartIssuesExactlyOnceAndPostsExpense()
    {
        var f = await CreateInProductionAsync(1m);
        var id = await f.Service.CreateRemakeAsync(f.Job.Id, new CreateOpticalJobRemakeRequest(f.Line.Id, null, null,
            f.Line.ProductVariantId, 1m, "incorrect lens", f.WarehouseId, Version));
        var remake = f.Remakes.Items.Single(x => x.Id == id);
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        var request = new OpticalJobRemakeActionRequest(Version, Version, f.WarehouseId);
        await f.Service.StartRemakeAsync(f.Job.Id, id, request);
        Assert.ThrowsAsync<ConflictException>(async () => await f.Service.StartRemakeAsync(f.Job.Id, id, request));
        Assert.Multiple(() => {
            Assert.That(f.Inventory.Available, Is.Zero);
            Assert.That(f.Inventory.IssueCalls, Is.EqualTo(1));
            Assert.That(f.Accounting.RemakeCalls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task IndependentRemake_MissingMaterialCreatesOneDemandAndDoesNotIssue()
    {
        var f = await CreateInProductionAsync(0m);
        var id = await f.Service.CreateRemakeAsync(f.Job.Id, new CreateOpticalJobRemakeRequest(f.Line.Id, null, null,
            f.Line.ProductVariantId, 1m, "incorrect lens", null, Version));
        var remake = f.Remakes.Items.Single(x => x.Id == id);
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        var request = new OpticalJobRemakeActionRequest(Version, Version, f.WarehouseId);
        await f.Service.StartRemakeAsync(f.Job.Id, id, request);
        Assert.That(remake.Status, Is.EqualTo(OpticalRemakeStatus.AwaitingMaterials));
        Assert.That(remake.ReplacementPurchaseRequestLineId, Is.Not.Null);
        await f.Service.StartRemakeAsync(f.Job.Id, id, request);
        Assert.Multiple(() => {
            Assert.That(f.Inventory.IssueCalls, Is.Zero);
            Assert.That(f.Purchasing.Calls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ChangeWaitingWarehouse_DetachesDemandAndStartsExactlyOnce()
    {
        var f = await CreateInProductionAsync(0m);
        var id = await f.Service.CreateRemakeAsync(f.Job.Id, new CreateOpticalJobRemakeRequest(f.Line.Id, null, null,
            f.Line.ProductVariantId, 1m, "incorrect lens", null, Version));
        var remake = f.Remakes.Items.Single(x => x.Id == id);
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version, f.WarehouseId));
        var oldDemand = remake.ReplacementPurchaseRequestLineId!.Value;
        var alternative = Guid.NewGuid();
        f.Inventory.Available = 1m;
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version, alternative, true));
        Assert.Multiple(() => {
            Assert.That(remake.Status, Is.EqualTo(OpticalRemakeStatus.Ready));
            Assert.That(remake.ReplacementWarehouseId, Is.EqualTo(alternative));
            Assert.That(remake.ReplacementPurchaseRequestLineId, Is.Null);
            Assert.That(f.Purchasing.ReleasedDemand, Is.EqualTo(oldDemand));
            Assert.That(f.Inventory.IssueCalls, Is.Zero);
            Assert.That(f.Accounting.RemakeCalls, Is.Zero);
        });
        var receipt = new OpticalReplacementReceiptService(f.Remakes, new FakeGenericRepository<OpticalJobBreakage, Guid>(),
            new FakeGenericRepository<OpticalJob, Guid>([f.Job]), f.Inventory, TimeProvider.System);
        await receipt.ReconcileAsync(f.WarehouseId, [oldDemand]);
        Assert.That(remake.Status, Is.EqualTo(OpticalRemakeStatus.Ready));
        Assert.That(remake.ReplacementWarehouseId, Is.EqualTo(alternative));
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version));
        Assert.ThrowsAsync<ConflictException>(async () => await f.Service.StartRemakeAsync(f.Job.Id, id,
            new OpticalJobRemakeActionRequest(Version, Version, f.WarehouseId, true)));
        Assert.Multiple(() => {
            Assert.That(f.Inventory.LastIssueWarehouse, Is.EqualTo(alternative));
            Assert.That(f.Inventory.IssueCalls, Is.EqualTo(1));
            Assert.That(f.Accounting.RemakeCalls, Is.EqualTo(1));
            Assert.That(f.Purchasing.Calls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ChangeWaitingWarehouse_InsufficientStockKeepsOriginalDemand()
    {
        var f = await CreateInProductionAsync(0m);
        var id = await f.Service.CreateRemakeAsync(f.Job.Id, new CreateOpticalJobRemakeRequest(f.Line.Id, null, null,
            f.Line.ProductVariantId, 1m, "incorrect lens", null, Version));
        var remake = f.Remakes.Items.Single(x => x.Id == id);
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version, f.WarehouseId));
        var originalDemand = remake.ReplacementPurchaseRequestLineId;
        Assert.ThrowsAsync<ConflictException>(async () => await f.Service.StartRemakeAsync(f.Job.Id, id,
            new OpticalJobRemakeActionRequest(Version, Version, Guid.NewGuid(), true)));
        Assert.Multiple(() => {
            Assert.That(remake.Status, Is.EqualTo(OpticalRemakeStatus.AwaitingMaterials));
            Assert.That(remake.ReplacementPurchaseRequestLineId, Is.EqualTo(originalDemand));
            Assert.That(remake.ReplacementWarehouseId, Is.EqualTo(f.WarehouseId));
            Assert.That(f.Purchasing.ReleasedDemand, Is.Null);
            Assert.That(f.Inventory.IssueCalls, Is.Zero);
        });
    }

    [Test]
    public async Task ChangeWaitingWarehouse_BreakageReplacementScrappedOnlyWhenStarted()
    {
        var f = await CreateInProductionAsync(0m);
        await f.Service.RecordBreakageAsync(f.Job.Id, new RecordOpticalJobBreakageRequest(f.Line.Id,
            f.Line.ProductVariantId!.Value, null, 1m, "LAB_BREAKAGE", "broken", null, true, f.WarehouseId, Version));
        var remake = f.Remakes.Items.Single();
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        f.Inventory.Available = 1m;
        await f.Service.StartRemakeAsync(f.Job.Id, remake.Id, new OpticalJobRemakeActionRequest(Version, Version, Guid.NewGuid(), true));
        Assert.That(f.Inventory.ScrapCalls, Is.Zero);
        await f.Service.StartRemakeAsync(f.Job.Id, remake.Id, new OpticalJobRemakeActionRequest(Version, Version));
        Assert.Multiple(() => {
            Assert.That(f.Inventory.ScrapCalls, Is.EqualTo(1));
            Assert.That(f.Inventory.IssueCalls, Is.Zero);
            Assert.That(f.Accounting.BreakageCalls, Is.EqualTo(1));
            Assert.That(remake.Status, Is.EqualTo(OpticalRemakeStatus.InProduction));
        });
    }

    [Test]
    public async Task Rework_DoesNotConsumeInventoryOrPostExpense()
    {
        var f = await CreateInProductionAsync(0m);
        var id = await f.Service.CreateRemakeAsync(f.Job.Id, new CreateOpticalJobRemakeRequest(f.Line.Id, null, null,
            null, 1m, "adjust alignment", null, Version, true));
        var remake = f.Remakes.Items.Single(x => x.Id == id);
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version));
        Assert.Multiple(() => {
            Assert.That(remake.IsRework, Is.True);
            Assert.That(remake.Status, Is.EqualTo(OpticalRemakeStatus.InProduction));
            Assert.That(f.Inventory.IssueCalls, Is.Zero);
            Assert.That(f.Accounting.RemakeCalls, Is.Zero);
            Assert.That(f.Purchasing.Calls, Is.Zero);
        });
    }

    [Test]
    public async Task LegacyQcPendingTreatment_CanResumeWithoutRecordingFalseQcFailure()
    {
        var f = await CreateInProductionAsync(2m);
        var id = await f.Service.CreateRemakeAsync(f.Job.Id, new CreateOpticalJobRemakeRequest(f.Line.Id, null, null,
            f.Line.ProductVariantId, 1m, "broken", f.WarehouseId, Version));
        var remake = f.Remakes.Items.Single(x => x.Id == id);
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        f.Job.SendToQualityControl(); // reproduce a legacy inconsistent state
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version));
        Assert.That(f.Job.Status, Is.EqualTo(OpticalJobStatus.InProduction));
        Assert.That(f.Inventory.IssueCalls, Is.EqualTo(1));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task FailedQc_CreatesOneLinkedTreatmentAndReturnsToProduction(bool rework)
    {
        var checks = new FakeGenericRepository<OpticalQualityCheck, Guid>();
        var items = new FakeGenericRepository<OpticalQualityCheckItem, Guid>();
        var f = await CreateInProductionAsync(2m, qcRepo: checks, qcItems: items);
        await f.Service.SendToQualityControlAsync(f.Job.Id, new OpticalJobActionRequest(Version));
        var check = checks.Items.Single();
        typeof(OpticalQualityCheck).GetProperty(nameof(OpticalQualityCheck.RowVersion))!.SetValue(check, new byte[] { 1 });
        foreach (var item in check.Items) await items.AddAsync(item);
        var result = check.Items.Select((i, index) => new OpticalQualityCheckItemRequest(i.CheckCode,
            index == 0 ? OAS.Contracts.Sales.Enums.OpticalQualityCheckItemResult.Fail : OAS.Contracts.Sales.Enums.OpticalQualityCheckItemResult.Pass)).ToArray();
        await f.Service.CompleteQualityControlAsync(f.Job.Id, check.Id, new CompleteOpticalQualityCheckRequest(Version, result,
            rework ? OAS.Contracts.Sales.Enums.OpticalQcFailureAction.Rework : OAS.Contracts.Sales.Enums.OpticalQcFailureAction.Remake,
            "failed power", null, f.Line.Id, 1m, Version, rework ? null : f.WarehouseId));
        var treatment = f.Remakes.Items.Single();
        Assert.Multiple(() => {
            Assert.That(check.Result, Is.EqualTo(OpticalQualityCheckResult.Failed));
            Assert.That(f.Job.Status, Is.EqualTo(OpticalJobStatus.InProduction));
            Assert.That(treatment.SourceQualityCheckId, Is.EqualTo(check.Id));
            Assert.That(treatment.IsRework, Is.EqualTo(rework));
            Assert.That(f.Inventory.IssueCalls, Is.Zero);
        });
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task FinalQc_DirectReadinessOrSafeAcceptance(bool accept, bool criticalFailure)
    {
        var checks = new FakeGenericRepository<OpticalQualityCheck, Guid>();
        var items = new FakeGenericRepository<OpticalQualityCheckItem, Guid>();
        var f = await CreateInProductionAsync(2m, qcRepo: checks, qcItems: items);
        await f.Service.SendToQualityControlAsync(f.Job.Id, new OpticalJobActionRequest(Version));
        var check = checks.Items.Single();
        typeof(OpticalQualityCheck).GetProperty(nameof(OpticalQualityCheck.RowVersion))!.SetValue(check, new byte[] { 1 });
        foreach (var item in check.Items) await items.AddAsync(item);
        var result = check.Items.Select(i => new OpticalQualityCheckItemRequest(i.CheckCode,
            accept && i.CheckCode == (criticalFailure ? "POWER" : "COSMETIC_CONDITION")
                ? OAS.Contracts.Sales.Enums.OpticalQualityCheckItemResult.Fail
                : OAS.Contracts.Sales.Enums.OpticalQualityCheckItemResult.Pass)).ToArray();
        var request = new CompleteOpticalQualityCheckRequest(Version, result, QualityCheckRowVersion: Version,
            AcceptWithRemarks: accept, AcceptanceReason: accept ? "ملاحظة شكلية موثقة" : null);
        if (criticalFailure)
        {
            Assert.ThrowsAsync<ConflictException>(async () => await f.Service.CompleteQualityControlAsync(f.Job.Id, check.Id, request));
            Assert.That(f.Job.Status, Is.EqualTo(OpticalJobStatus.AwaitingQC));
            return;
        }
        await f.Service.CompleteQualityControlAsync(f.Job.Id, check.Id, request);
        Assert.That(f.Job.Status, Is.EqualTo(OpticalJobStatus.ReadyForDelivery));
        Assert.That(check.Result, Is.EqualTo(accept ? OpticalQualityCheckResult.AcceptedWithRemarks : OpticalQualityCheckResult.Passed));
        Assert.That(f.Inventory.IssueCalls, Is.Zero);
    }

    [Test]
    public async Task ManualTreatmentDuringQc_IsRejected()
    {
        var f = await CreateInProductionAsync(2m);
        f.Job.SendToQualityControl();
        Assert.ThrowsAsync<ConflictException>(async () => await f.Service.CreateRemakeAsync(f.Job.Id,
            new CreateOpticalJobRemakeRequest(f.Line.Id, null, null, f.Line.ProductVariantId, 1m, "broken", f.WarehouseId, Version)));
        Assert.That(f.Remakes.Items, Is.Empty);
    }

    [Test]
    public async Task Remake_PartialStock_RequestsOnlyMissingQuantity_AndCancellationReleasesReservation()
    {
        var f = await CreateInProductionAsync(0.4m);
        var id = await f.Service.CreateRemakeAsync(f.Job.Id, new CreateOpticalJobRemakeRequest(f.Line.Id, null, null,
            f.Line.ProductVariantId, 1m, "scratch", f.WarehouseId, Version));
        var remake = f.Remakes.Items.Single();
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        Assert.That(f.Purchasing.LastRequestedQuantity, Is.EqualTo(0.6m));
        Assert.That(f.Inventory.Available, Is.Zero);
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version, CancellationReason: "entered by mistake"));
        Assert.Multiple(() => {
            Assert.That(remake.Status, Is.EqualTo(OpticalRemakeStatus.Cancelled));
            Assert.That(f.Inventory.Available, Is.EqualTo(0.4m));
            Assert.That(f.Accounting.RemakeCalls, Is.Zero);
            Assert.That(f.Purchasing.ReleasedDemand, Is.Not.Null);
        });
    }

    [Test]
    public async Task Remake_CurrentWarehouseBecomesAvailable_NoDuplicatePurchaseOrIssue()
    {
        var f = await CreateInProductionAsync(0m);
        var id = await f.Service.CreateRemakeAsync(f.Job.Id, new CreateOpticalJobRemakeRequest(f.Line.Id, null, null,
            f.Line.ProductVariantId, 1m, "scratch", f.WarehouseId, Version));
        var remake = f.Remakes.Items.Single();
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        f.Inventory.Available = 1m;
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version, f.WarehouseId, true));
        Assert.That(f.Inventory.IssueCalls, Is.Zero);
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version));
        Assert.Multiple(() => { Assert.That(f.Inventory.IssueCalls, Is.EqualTo(1)); Assert.That(f.Purchasing.Calls, Is.EqualTo(1)); Assert.That(f.Accounting.RemakeCalls, Is.EqualTo(1)); });
    }

    [Test]
    public async Task Remake_CancelledPurchaseRequest_CanRetryWithoutDuplicateActiveDemand()
    {
        var f = await CreateInProductionAsync(0m);
        var id = await f.Service.CreateRemakeAsync(f.Job.Id, new CreateOpticalJobRemakeRequest(f.Line.Id, null, null,
            f.Line.ProductVariantId, 1m, "scratch", f.WarehouseId, Version));
        var remake = f.Remakes.Items.Single();
        typeof(OpticalJobRemake).GetProperty(nameof(OpticalJobRemake.RowVersion))!.SetValue(remake, new byte[] { 1 });
        f.Purchasing.DemandValid = false;
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version));
        await f.Service.StartRemakeAsync(f.Job.Id, id, new OpticalJobRemakeActionRequest(Version, Version));
        Assert.That(f.Purchasing.Calls, Is.EqualTo(2));
        Assert.That(f.Inventory.IssueCalls, Is.Zero);
    }

    private static async Task<(OpticalJobService Service, OpticalJob Job, OpticalJobLine Line, Guid WarehouseId,
        FakeGenericRepository<OpticalJobRemake, Guid> Remakes, NoopInventoryPort Inventory, NoopAccountingPort Accounting,
        NoopPurchasingPort Purchasing)> CreateInProductionAsync(decimal available,
        IRepository<OpticalJobBreakage, Guid>? breakageRepository = null,
        IRepository<OpticalJobRemake, Guid>? remakeRepository = null,
        FakeGenericRepository<OpticalQualityCheck, Guid>? qcRepo = null,
        FakeGenericRepository<OpticalQualityCheckItem, Guid>? qcItems = null)
    {
        var order = CreateOrder(CustomerOrderStatus.ReadyForProduction);
        var jobs = new FakeGenericRepository<OpticalJob, Guid>();
        var lines = new FakeGenericRepository<OpticalJobLine, Guid>();
        var breakages = new FakeGenericRepository<OpticalJobBreakage, Guid>();
        var remakes = new FakeGenericRepository<OpticalJobRemake, Guid>();
        var inventory = new NoopInventoryPort { Available = available };
        var accounting = new NoopAccountingPort();
        var purchasing = new NoopPurchasingPort();
        var service = CreateService(order, jobs, lines, breakageRepository ?? breakages, remakeRepository ?? remakes, inventory, accounting, purchasing, qcRepo, qcItems);
        var id = await service.CreateAsync(new CreateOpticalJobRequest(order.Id, null, order.RequiredDate, null, []));
        var job = jobs.Items.Single(x => x.Id == id);
        var line = job.Lines.Single();
        await lines.AddAsync(line);
        typeof(OpticalJob).GetProperty(nameof(OpticalJob.RowVersion))!.SetValue(job, new byte[] { 1 });
        job.AssignTechnician(Guid.NewGuid(), DateTimeOffset.UtcNow);
        job.Start(DateTimeOffset.UtcNow);
        return (service, job, line, Guid.NewGuid(), remakes, inventory, accounting, purchasing);
    }

    private static OpticalJobService CreateService(CustomerOrder order, FakeGenericRepository<OpticalJob, Guid> jobs,
        FakeGenericRepository<OpticalJobLine, Guid>? jobLines = null,
        IRepository<OpticalJobBreakage, Guid>? breakages = null,
        IRepository<OpticalJobRemake, Guid>? remakes = null,
        NoopInventoryPort? inventory = null, NoopAccountingPort? accounting = null,
        NoopPurchasingPort? purchasing = null,
        FakeGenericRepository<OpticalQualityCheck, Guid>? qcRepo = null,
        FakeGenericRepository<OpticalQualityCheckItem, Guid>? qcItems = null,
        FakeGenericRepository<OpticalJobStatusHistory, Guid>? historyRepo = null, List<Employee>? employeeRows = null) => new(
        jobs,
        jobLines ?? new FakeGenericRepository<OpticalJobLine, Guid>(),
        historyRepo ?? new FakeGenericRepository<OpticalJobStatusHistory, Guid>(),
        qcRepo ?? new FakeGenericRepository<OpticalQualityCheck, Guid>(),
        qcItems ?? new FakeGenericRepository<OpticalQualityCheckItem, Guid>(),
        breakages ?? new FakeGenericRepository<OpticalJobBreakage, Guid>(),
        remakes ?? new FakeGenericRepository<OpticalJobRemake, Guid>(),
        new ReadRepository<CustomerOrderLineOpticalSnapshot>([]),
        new OrderRepository(order),
        new ReadRepository<SalesInvoice>([]),
        new ReadRepository<Employee>(employeeRows ?? []),
        new FakeInventorySequenceNumberGenerator(),
        inventory ?? new NoopInventoryPort(),
        accounting ?? new NoopAccountingPort(),
        purchasing ?? new NoopPurchasingPort(),
        new NoopSalesPort(),
        new NoopQueryService(),
        new TestCurrentUser(),
        TimeProvider.System);

    private static CustomerOrder CreateOrder(CustomerOrderStatus status)
    {
        var date = new DateOnly(2026, 10, 4);
        var order = CustomerOrder.Create(
            Guid.NewGuid(), "CO-OJ-001", Guid.NewGuid(), null, date, date.AddDays(2), Guid.NewGuid(),
            "YER", "ر.ي", 2, 1m, date, ExchangeRateType.Accounting, ExchangeRateSource.System,
            TaxCalculationMode.Exclusive, SalesPaymentTermType.Immediate, 0);
        order.AddLine(CustomerOrderLine.Create(
            Guid.NewGuid(), order.Id, 1, null, SalesLineType.Lens, Guid.NewGuid(), Guid.NewGuid(),
            "Production lens", 1m, 10m, 10m, SalesDiscountType.None, null, null,
            null, null, true, null, TaxCalculationMode.Exclusive, 2));
        order.Confirm(status, DateTimeOffset.UtcNow, "tester");
        return order;
    }

    private sealed class TrackingOnlyRepository<TEntity>(OasDbContext context) : FakeGenericRepository<TEntity, Guid>, IRepository<TEntity, Guid>
        where TEntity : Entity<Guid>
    {
        public new async Task AddAsync(TEntity entity, CancellationToken cancellationToken = default)
        { await base.AddAsync(entity, cancellationToken); await context.Set<TEntity>().AddAsync(entity, cancellationToken); }
        public new void Update(TEntity entity) { base.Update(entity); context.Set<TEntity>().Update(entity); }
    }

    private sealed class ReadRepository<TEntity>(List<TEntity> items) : IReadRepository<TEntity, Guid>
        where TEntity : Entity<Guid>
    {
        public Task<TEntity?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(items.FirstOrDefault(x => x.Id == id));
        public Task<IReadOnlyList<TEntity>> ListAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
        {
            IEnumerable<TEntity> query = items;
            if (specification?.Criteria is not null) query = query.Where(specification.Criteria.Compile());
            return Task.FromResult<IReadOnlyList<TEntity>>(query.ToArray());
        }
        public async Task<PagedData<TEntity>> GetPageAsync(ISpecification<TEntity> specification, CancellationToken cancellationToken = default)
        {
            var list = await ListAsync(specification, cancellationToken);
            return new PagedData<TEntity>(list, list.Count);
        }
        public async Task<long> CountAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default) => (await ListAsync(specification, cancellationToken)).Count;
        public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(items.Any(x => x.Id == id));
    }

    private sealed class OrderRepository(CustomerOrder order) : ICustomerOrderAggregateRepository
    {
        public Task<CustomerOrder?> GetAggregateAsync(Guid id, bool tracking, CancellationToken cancellationToken = default) => Task.FromResult<CustomerOrder?>(id == order.Id ? order : null);
        public Task<CustomerOrder?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => GetAggregateAsync(id, false, cancellationToken);
        public Task<CustomerOrder?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default) => GetAggregateAsync(id, true, cancellationToken);
        public Task<IReadOnlyList<CustomerOrder>> ListAsync(ISpecification<CustomerOrder>? specification = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<CustomerOrder>>([order]);
        public Task<PagedData<CustomerOrder>> GetPageAsync(ISpecification<CustomerOrder> specification, CancellationToken cancellationToken = default) => Task.FromResult(new PagedData<CustomerOrder>([order], 1));
        public Task<long> CountAsync(ISpecification<CustomerOrder>? specification = null, CancellationToken cancellationToken = default) => Task.FromResult(1L);
        public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(id == order.Id);
        public Task AddAsync(CustomerOrder entity, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddRangeAsync(IEnumerable<CustomerOrder> entities, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Update(CustomerOrder entity) { }
        public void Delete(CustomerOrder entity) { }
        public void DeleteRange(IEnumerable<CustomerOrder> entities) { }
    }
    private sealed class NoopInventoryPort : IOpticalJobInventoryPort
    {
        public decimal Available { get; set; } = 100m;
        public Guid? LastIssueWarehouse { get; private set; }
        public int IssueCalls { get; private set; }
        public int ScrapCalls { get; private set; }
        private readonly Dictionary<Guid, (Guid Warehouse, Guid Variant, decimal Quantity)> _reserved = new();
        public Task<decimal> GetReservedReplacementAsync(Guid remakeId, Guid warehouseId, Guid variantId, CancellationToken ct = default) =>
            Task.FromResult(_reserved.TryGetValue(remakeId, out var row) && row.Warehouse == warehouseId && row.Variant == variantId ? row.Quantity : 0m);
        public async Task<decimal> ReserveReplacementAsync(Guid jobId, Guid remakeId, Guid warehouseId, Guid variantId, decimal quantity, DateTimeOffset atUtc, CancellationToken ct = default)
        {
            var existing = await GetReservedReplacementAsync(remakeId, warehouseId, variantId, ct);
            var more = Math.Min(quantity - existing, Available);
            Available -= more;
            _reserved[remakeId] = (warehouseId, variantId, existing + more);
            return existing + more;
        }
        public Task ReleaseReplacementAsync(Guid remakeId, DateTimeOffset atUtc, bool consuming, CancellationToken ct = default)
        { if (_reserved.Remove(remakeId, out var row)) Available += row.Quantity; return Task.CompletedTask; }
        public Task<decimal> GetAvailableQuantityAsync(Guid warehouseId, Guid productVariantId, CancellationToken cancellationToken = default) => Task.FromResult(Available);
        public Task<OpticalJobInventoryPostingResult> IssueMaterialsAsync(Guid opticalJobId, Guid requestId, string jobCode, Guid warehouseId, IReadOnlyCollection<OpticalJobMaterialIssueLine> lines, string createdBy, DateTimeOffset atUtc, CancellationToken cancellationToken = default)
        { LastIssueWarehouse = warehouseId; IssueCalls++; Available -= lines.Sum(x => x.Quantity); return Task.FromResult(new OpticalJobInventoryPostingResult(Guid.NewGuid(), 1m)); }
        public Task<OpticalJobInventoryPostingResult> ScrapAsync(Guid breakageId, string jobCode, Guid warehouseId, Guid productVariantId, decimal quantity, string createdBy, DateTimeOffset atUtc, CancellationToken cancellationToken = default)
        { ScrapCalls++; Available -= quantity; return Task.FromResult(new OpticalJobInventoryPostingResult(Guid.NewGuid(), quantity)); }
    }

    private sealed class NoopAccountingPort : IOpticalJobAccountingPort
    {
        public int RemakeCalls { get; private set; }
        public int BreakageCalls { get; private set; }
        public Task<Guid> PostRemakeAsync(OpticalJobRemake remake, Guid warehouseId, decimal totalCostBase, Guid postedBy, DateTimeOffset postedAtUtc, CancellationToken cancellationToken = default)
        { RemakeCalls++; return Task.FromResult(Guid.NewGuid()); }
        public Task<Guid> PostBreakageAsync(OpticalJobBreakage breakage, Guid warehouseId, decimal totalCostBase, Guid postedBy, DateTimeOffset postedAtUtc, CancellationToken cancellationToken = default)
        { BreakageCalls++; return Task.FromResult(Guid.NewGuid()); }
    }

    private sealed class NoopPurchasingPort : IOpticalJobPurchasingPort
    {
        public int Calls { get; private set; }
        public decimal LastRequestedQuantity { get; private set; }
        public bool DemandValid { get; set; } = true;
        public Task<bool> IsReplacementDemandValidAsync(Guid purchaseRequestLineId, CancellationToken ct = default) => Task.FromResult(DemandValid);
        public Guid? ReleasedDemand { get; private set; }
        public Task<string> ReleaseReplacementDemandAsync(OpticalJob job, Guid purchaseRequestLineId, bool allowCancellation, DateTimeOffset atUtc, CancellationToken cancellationToken = default)
        { ReleasedDemand = purchaseRequestLineId; return Task.FromResult("released demand"); }
        public Task<Guid?> CreateReplacementDemandAsync(OpticalJob job, OpticalJobLine line, Guid warehouseId, Guid productVariantId, decimal quantity, DateOnly requestDate, string reason, CancellationToken cancellationToken = default)
        { Calls++; LastRequestedQuantity = quantity; DemandValid = true; return Task.FromResult<Guid?>(Guid.NewGuid()); }
    }

    private sealed class NoopSalesPort : IOpticalJobSalesPort
    {
        public Task IssueInitialMaterialsAsync(OpticalJob job, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MarkReadyForDeliveryAsync(OpticalJob job, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureDeliveryEligibleAsync(OpticalJob job, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MarkDeliveredAsync(OpticalJob job, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoopQueryService : IOpticalJobQueryService
    {
        public Task<OAS.Contracts.Common.Pagination.PagedResult<OpticalJobWorkQueueDto>> GetWorkQueueAsync(OpticalJobWorkQueueRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new OAS.Contracts.Common.Pagination.PagedResult<OpticalJobWorkQueueDto>
            {
                Items = [],
                PageNumber = request.PageNumber,
                PageSize = request.PageSize,
                TotalCount = 0
            });

        public Task<OpticalJobDetailsDto> GetDetailsAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class TestCurrentUser : ICurrentUser
    {
        public string? UserId => "00000000-0000-0000-0000-000000000123";
        public bool IsAuthenticated => true;
    }

}
