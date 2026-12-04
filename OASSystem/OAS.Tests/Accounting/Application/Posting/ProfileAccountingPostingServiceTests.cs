using OAS.Application.Accounting.Abstractions;
using OAS.Application.Accounting.Posting;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;
using OAS.Tests.Accounting.Application.Common;
using OAS.Tests.Inventory.Fakes;
using NUnit.Framework;

namespace OAS.Tests.Accounting.Application.Posting;

[TestFixture]
public sealed class ProfileAccountingPostingServiceTests
{
    [Test]
    public async Task PostAsync_UsesPostingProfileAndCreatesBalancedAutomaticJournal()
    {
        var currency = Currency.Create(Guid.NewGuid(), "YER", "ريال", null, "﷼", 2);
        var inventory = CreateAccount("1100", AccountClass.Asset, NormalBalance.Debit);
        var grni = CreateAccount("2100", AccountClass.Liability, NormalBalance.Credit);
        var profile = PostingProfile.Create(Guid.NewGuid(), "PUR-REC", "Purchase Receipt", "Purchasing", "PurchaseReceipt", true);
        var profileLines = new List<PostingProfileLine>
        {
            PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "Inventory", inventory.Id, true),
            PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "GoodsReceivedNotInvoiced", grni.Id, true)
        };
        var period = FiscalPeriod.Create(Guid.NewGuid(), Guid.NewGuid(), 1, "2026", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), FiscalPeriodStatus.Open, false, false, false);
        var journalRepo = new FakeGenericRepository<JournalEntry, Guid>();
        var service = new ProfileAccountingPostingService(
            journalRepo,
            new FakeGenericRepository<FiscalPeriod, Guid>([period]),
            new FakeGenericRepository<PostingProfile, Guid>([profile]),
            new FakeGenericRepository<PostingProfileLine, Guid>(profileLines),
            new FakeGenericRepository<Account, Guid>([inventory, grni]),
            new FakeGenericRepository<Supplier, Guid>(),
            new FakeGenericRepository<AccountingSettings, Guid>([AccountingSettings.Create(currency.Id, grniAccountId: grni.Id, inventoryAccountId: inventory.Id)]),
            new FakeGenericRepository<Currency, Guid>([currency]),
            new FakeSequenceNumberGenerator(), OAS.Tests.Accounting.Application.Common.PostingRoleGuardTestFactory.Create(new FakeRepository<AccountingSettings, Guid>([AccountingSettings.Create(currency.Id, grniAccountId: grni.Id, inventoryAccountId: inventory.Id)])));

        var documentId = Guid.NewGuid();
        var request = new ProfileAccountingPostingRequest(
            "Purchasing", "PurchaseReceipt", documentId,
            new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 5), "Purchase receipt GR-1",
            null, 1m,
            [
                new("PurchaseReceipt", "Inventory", false, 100m, 0m, false, "Inventory"),
                new("PurchaseReceipt", "GoodsReceivedNotInvoiced", false, 0m, 100m, false, "GRNI")
            ]);

        var journalId = await service.PostAsync(request, Guid.NewGuid(), DateTime.UtcNow);

        Assert.That(journalRepo.Items, Has.Count.EqualTo(1));
        var journal = journalRepo.Items.Single();
        Assert.That(journal.Id, Is.EqualTo(journalId));
        Assert.That(journal.SourceModule, Is.EqualTo("Purchasing"));
        Assert.That(journal.SourceDocumentType, Is.EqualTo("PurchaseReceipt"));
        Assert.That(journal.SourceDocumentId, Is.EqualTo(documentId));
        Assert.That(journal.IsBalanced(), Is.True);
        Assert.That(journal.Lines, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task PostAsync_RejectsMissingPurchaseProfile_WithoutMutatingProfilesOrJournals()
    {
        var currency = Currency.Create(Guid.NewGuid(), "YER", "ريال", null, "﷼", 2);
        var inventory = CreateAccount("1100", AccountClass.Asset, NormalBalance.Debit);
        var grni = CreateAccount("2100", AccountClass.Liability, NormalBalance.Credit);

        var profileRepo = new FakeGenericRepository<PostingProfile, Guid>();
        var profileLineRepo = new FakeGenericRepository<PostingProfileLine, Guid>();

        var settingsEntity = AccountingSettings.Create(
            currency.Id,
            grniAccountId: grni.Id,
            inventoryAccountId: inventory.Id);

        var period = FiscalPeriod.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            1,
            "2026",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            FiscalPeriodStatus.Open,
            false,
            false,
            false);

        var journalRepo = new FakeGenericRepository<JournalEntry, Guid>();
        var service = new ProfileAccountingPostingService(
            journalRepo,
            new FakeGenericRepository<FiscalPeriod, Guid>([period]),
            profileRepo,
            profileLineRepo,
            new FakeGenericRepository<Account, Guid>([inventory, grni]),
            new FakeGenericRepository<Supplier, Guid>(),
            new FakeGenericRepository<AccountingSettings, Guid>([settingsEntity]),
            new FakeGenericRepository<Currency, Guid>([currency]),
            new FakeSequenceNumberGenerator(), OAS.Tests.Accounting.Application.Common.PostingRoleGuardTestFactory.Create(new FakeRepository<AccountingSettings, Guid>([AccountingSettings.Create(currency.Id, grniAccountId: grni.Id, inventoryAccountId: inventory.Id)])));

        var request = new ProfileAccountingPostingRequest(
            "Purchasing",
            "PurchaseReceipt",
            Guid.NewGuid(),
            new DateOnly(2026, 10, 6),
            new DateOnly(2026, 10, 6),
            "Receipt",
            null,
            1m,
            [
                new("PurchaseReceipt", "Inventory", false, 50m, 0m, false, "Inventory"),
                new("PurchaseReceipt", "GoodsReceivedNotInvoiced", false, 0m, 50m, false, "GRNI")
            ]);

        var error = Assert.ThrowsAsync<OAS.Application.Common.Exceptions.ConflictException>(
            async () => await service.PostAsync(request, Guid.NewGuid(), DateTime.UtcNow));
        Assert.That(error, Is.Not.Null);
        Assert.That(profileRepo.Items, Is.Empty, "Posting cannot auto-create profiles.");
        Assert.That(profileLineRepo.Items, Is.Empty, "Posting cannot auto-create roles.");
        Assert.That(journalRepo.Items, Is.Empty, "No partial automatic journal may be added.");
    }

    [Test]
    public async Task PostAsync_IsIdempotentBySourceDocument()
    {
        var currency = Currency.Create(Guid.NewGuid(), "YER", "ريال", null, null, 2);
        var inventory = CreateAccount("1100", AccountClass.Asset, NormalBalance.Debit);
        var grni = CreateAccount("2100", AccountClass.Liability, NormalBalance.Credit);
        var profile = PostingProfile.Create(Guid.NewGuid(), "PUR-REC", "Purchase Receipt", "Purchasing", "PurchaseReceipt", true);
        var lines = new List<PostingProfileLine>
        {
            PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "Inventory", inventory.Id, true),
            PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "GoodsReceivedNotInvoiced", grni.Id, true)
        };
        var period = FiscalPeriod.Create(Guid.NewGuid(), Guid.NewGuid(), 1, "2026", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), FiscalPeriodStatus.Open, false, false, false);
        var journals = new FakeGenericRepository<JournalEntry, Guid>();
        var service = new ProfileAccountingPostingService(
            journals,
            new FakeGenericRepository<FiscalPeriod, Guid>([period]),
            new FakeGenericRepository<PostingProfile, Guid>([profile]),
            new FakeGenericRepository<PostingProfileLine, Guid>(lines),
            new FakeGenericRepository<Account, Guid>([inventory, grni]),
            new FakeGenericRepository<Supplier, Guid>(),
            new FakeGenericRepository<AccountingSettings, Guid>([AccountingSettings.Create(currency.Id, grniAccountId: grni.Id, inventoryAccountId: inventory.Id)]),
            new FakeGenericRepository<Currency, Guid>([currency]),
            new FakeSequenceNumberGenerator(), OAS.Tests.Accounting.Application.Common.PostingRoleGuardTestFactory.Create(new FakeRepository<AccountingSettings, Guid>([AccountingSettings.Create(currency.Id, grniAccountId: grni.Id, inventoryAccountId: inventory.Id)])));

        var sourceId = Guid.NewGuid();
        var request = new ProfileAccountingPostingRequest("Purchasing", "PurchaseReceipt", sourceId,
            new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 5), "Receipt", null, 1m,
            [new("PurchaseReceipt", "Inventory", false, 10m, 0m, false, "Inventory"),
             new("PurchaseReceipt", "GoodsReceivedNotInvoiced", false, 0m, 10m, false, "GRNI")]);

        var first = await service.PostAsync(request, Guid.NewGuid(), DateTime.UtcNow);
        var second = await service.PostAsync(request, Guid.NewGuid(), DateTime.UtcNow);

        Assert.That(second, Is.EqualTo(first));
        Assert.That(journals.Items, Has.Count.EqualTo(1));
    }

    [TestCase(false, true, "accounting_posting_profile_invalid")]
    [TestCase(true, false, "posting_role_settings_mismatch")]
    [TestCase(true, true, null)]
    public async Task CheckOpticalPostingAsync_ReturnsReadinessWithoutWriting_AndRetainsPostingProtection(
        bool active, bool matchingSettings, string? expectedCode)
    {
        var currency = Currency.Create(Guid.NewGuid(), "YER", "ريال", null, null, 2);
        var inventory = CreateAccount("1100", AccountClass.Asset, NormalBalance.Debit);
        var damage = CreateAccount("5100", AccountClass.Expense, NormalBalance.Debit);
        var profile = PostingProfile.Create(Guid.NewGuid(), "OPT-BRK", "Optical breakage", "Optical", "OpticalBreakage", active);
        var rules = new List<PostingProfileLine>
        {
            PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "ProductionDamageExpense", damage.Id, true),
            PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "Inventory", inventory.Id, true)
        };
        var config = AccountingSettings.Create(currency.Id, inventoryAccountId: inventory.Id);
        config.SetPostingAccounts(null, null, null, null, null, matchingSettings ? damage.Id : null);
        var configRepo = new FakeGenericRepository<AccountingSettings, Guid>([config]);
        var date = new DateOnly(2026, 10, 5);
        var period = FiscalPeriod.Create(Guid.NewGuid(), Guid.NewGuid(), 1, "2026", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), FiscalPeriodStatus.Open, false, false, false);
        var journals = new FakeGenericRepository<JournalEntry, Guid>();
        var service = new ProfileAccountingPostingService(journals,
            new FakeGenericRepository<FiscalPeriod, Guid>([period]),
            new FakeGenericRepository<PostingProfile, Guid>([profile]),
            new FakeGenericRepository<PostingProfileLine, Guid>(rules),
            new FakeGenericRepository<Account, Guid>([inventory, damage]),
            new FakeGenericRepository<Supplier, Guid>(), configRepo,
            new FakeGenericRepository<Currency, Guid>([currency]), new FakeSequenceNumberGenerator(),
            PostingRoleGuardTestFactory.Create(configRepo));

        var readiness = await service.CheckOpticalPostingAsync(date);
        Assert.That(readiness?.Code, Is.EqualTo(expectedCode));
        Assert.That(journals.Items, Is.Empty);
        Assert.That(profile.IsActive, Is.EqualTo(active));
        var request = new ProfileAccountingPostingRequest("Optical", "OpticalRemake", Guid.NewGuid(), date, date,
            "Remake", null, 1m,
            [new("OpticalBreakage", "ProductionDamageExpense", false, 10m, 0m, false, "Damage"),
             new("OpticalBreakage", "Inventory", false, 0m, 10m, false, "Inventory")]);
        if (expectedCode is not null)
        {
            var error = Assert.ThrowsAsync<OAS.Application.Common.Exceptions.ConflictException>(
                async () => await service.PostAsync(request, Guid.NewGuid(), DateTime.UtcNow));
            Assert.That(error!.Code, Is.EqualTo(expectedCode));
            Assert.That(journals.Items, Is.Empty);
        }
        else
        {
            await service.PostAsync(request, Guid.NewGuid(), DateTime.UtcNow);
            Assert.That(journals.Items.Single().IsBalanced(), Is.True);
        }
    }

    private static Account CreateAccount(string code, AccountClass accountClass, NormalBalance normalBalance) =>
        Account.Create(Guid.NewGuid(), code, code, null, null, 1, accountClass, AccountType.Posting,
            normalBalance, true, false, false, true, true, null);
}
