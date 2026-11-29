using NUnit.Framework;
using OAS.Application.Accounting.Settings.Commands.UpdateAccountingSettings;
using OAS.Contracts.Accounting.Settings;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;
using OAS.Tests.Accounting.Application.Common;

namespace OAS.Tests.Accounting.Application.Settings;

[TestFixture]
public sealed class AccountingSettingsSectionSaveTests
{
    private static Account Posting(string code, AccountClass cls, NormalBalance balance) =>
        Account.Create(Guid.NewGuid(), code, code, null, null, 1, cls, AccountType.Posting, balance,
            isPostingAccount: true, isControlAccount: false, allowManualPosting: false,
            isSystemAccount: false, isActive: true, effectiveDate: null);

    private static void SetVersion(AccountingSettings settings) =>
        typeof(AccountingSettings).GetProperty(nameof(AccountingSettings.RowVersion))!.SetValue(settings, new byte[] { 1 });

    [Test]
    public async Task ExchangeSave_PreservesInvalidLegacyPostingAccounts_WithoutSynchronizingProfiles()
    {
        var asset = Posting("1301", AccountClass.Asset, NormalBalance.Debit);
        var gain = Posting("4101", AccountClass.Revenue, NormalBalance.Credit);
        var settings = AccountingSettings.Create(Guid.NewGuid());
        settings.SetPostingAccounts(null, null, asset.Id, null, null, null);
        SetVersion(settings);
        var profile = PostingProfile.Create(Guid.NewGuid(), "ADV", "ADV", "Accounting", "CustomerAdvanceApplication", true);
        var line = PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "CustomerAdvances", asset.Id, true);
        var lines = new FakeRepository<PostingProfileLine, Guid>([line]);
        var handler = new UpdateAccountingSettingsCommandHandler(new FakeRepository<AccountingSettings, Guid>([settings]),
            new FakeRepository<Currency, Guid>(), new FakeRepository<Account, Guid>([asset, gain]),
            new FakeRepository<JournalEntry, Guid>(), new FakeRepository<JournalEntryLine, Guid>(),
            new FakeRepository<PostingProfile, Guid>([profile]), lines, OAS.Tests.Accounting.Application.Common.PostingRoleGuardTestFactory.Create());
        var request = new UpdateAccountingSettingsRequest(settings.BaseCurrencyId, null, null, null, gain.Id,
            null, null, null, Guid.NewGuid(), null, null, RowVersion: Convert.ToBase64String(settings.RowVersion), Section: "exchange");
        await handler.Handle(new UpdateAccountingSettingsCommand(request), default);
        Assert.That(settings.ExchangeGainAccountId, Is.EqualTo(gain.Id));
        Assert.That(settings.CustomerAdvancesAccountId, Is.EqualTo(asset.Id));
        Assert.That(lines.Items.Single().AccountId, Is.EqualTo(asset.Id));
        Assert.That(lines.LastUpdated, Is.Null);
    }

    [Test]
    public async Task PostingSave_RepairsUnusedAdvanceAccount_WithoutValidatingUnchangedExchangeAccount()
    {
        var asset = Posting("1301", AccountClass.Asset, NormalBalance.Debit);
        var advance = Posting("2101", AccountClass.Liability, NormalBalance.Credit);
        var settings = AccountingSettings.Create(Guid.NewGuid(), exchangeGainAccountId: asset.Id);
        settings.SetPostingAccounts(null, null, asset.Id, null, null, null);
        SetVersion(settings);
        var profile = PostingProfile.Create(Guid.NewGuid(), "ADV", "ADV", "Accounting", "CustomerAdvanceApplication", true);
        var line = PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "CustomerAdvances", asset.Id, true);
        var lines = new FakeRepository<PostingProfileLine, Guid>([line]);
        var handler = new UpdateAccountingSettingsCommandHandler(new FakeRepository<AccountingSettings, Guid>([settings]),
            new FakeRepository<Currency, Guid>(), new FakeRepository<Account, Guid>([asset, advance]),
            new FakeRepository<JournalEntry, Guid>(), new FakeRepository<JournalEntryLine, Guid>(),
            new FakeRepository<PostingProfile, Guid>([profile]), lines, OAS.Tests.Accounting.Application.Common.PostingRoleGuardTestFactory.Create());
        var request = new UpdateAccountingSettingsRequest(settings.BaseCurrencyId, null, null, null, Guid.NewGuid(),
            null, null, null, advance.Id, null, null, RowVersion: Convert.ToBase64String(settings.RowVersion), Section: "purchasing");
        await handler.Handle(new UpdateAccountingSettingsCommand(request), default);
        Assert.That(settings.ExchangeGainAccountId, Is.EqualTo(asset.Id));
        Assert.That(settings.CustomerAdvancesAccountId, Is.EqualTo(advance.Id));
        Assert.That(lines.Items.Single().AccountId, Is.EqualTo(advance.Id));
    }
}
