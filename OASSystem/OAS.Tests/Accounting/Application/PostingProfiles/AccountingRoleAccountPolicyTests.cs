using NUnit.Framework;
using OAS.Application.Accounting.PostingProfiles;
using OAS.Application.Common.Exceptions;
using OAS.Contracts.Accounting.PostingProfiles;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;
using OAS.Tests.Accounting.Application.Common;

namespace OAS.Tests.Accounting.Application.PostingProfiles;

[TestFixture]
public class AccountingRoleAccountPolicyTests
{
    private static Account Posting(string code, AccountClass cls, NormalBalance balance) => Account.Create(Guid.NewGuid(), code, code,
        null, null, 1, cls, AccountType.Posting, balance, isPostingAccount: true, isControlAccount: false,
        allowManualPosting: false, isSystemAccount: false, isActive: true, effectiveDate: null);

    [Test]
    public async Task SharedInventoryAndGrni_AreInheritedAcrossScopes()
    {
        var inventory = Posting("1301", AccountClass.Asset, NormalBalance.Debit);
        var grni = Posting("2101", AccountClass.Liability, NormalBalance.Credit);
        var revenue = Posting("4101", AccountClass.Revenue, NormalBalance.Credit);
        var config = AccountingSettings.Create(Guid.NewGuid(), grniAccountId: grni.Id, inventoryAccountId: inventory.Id);
        config.SetPostingAccounts(revenue.Id, null, null, null, null, null);
        var accounts = new FakeRepository<Account, Guid>([inventory, grni, revenue]);
        var sales = await AccountingRoleAccountPolicy.ResolveAsync(config, "Sales", "SalesInvoice", true, accounts, default);
        var receipt = await AccountingRoleAccountPolicy.ResolveAsync(config, "Purchasing", "PurchaseReceipt", true, accounts, default);
        var invoice = await AccountingRoleAccountPolicy.ResolveAsync(config, "Purchasing", "PurchaseInvoice", true, accounts, default);
        Assert.That(sales.Single(x => x.AccountRole == "Inventory").AccountId, Is.EqualTo(inventory.Id));
        Assert.That(receipt.Single(x => x.AccountRole == "Inventory").AccountId, Is.EqualTo(inventory.Id));
        Assert.That(receipt.Single(x => x.AccountRole == "GoodsReceivedNotInvoiced").AccountId, Is.EqualTo(grni.Id));
        Assert.That(invoice.Single(x => x.AccountRole == "GoodsReceivedNotInvoiced").AccountId, Is.EqualTo(grni.Id));
        Assert.Throws<ConflictException>(() => AccountingRoleAccountPolicy.RejectOverrides([new("Inventory", Guid.NewGuid(), false)], sales));
    }

    [Test]
    public async Task MissingRequiredRole_AllowsDraftButBlocksActivation()
    {
        var config = AccountingSettings.Create(Guid.NewGuid());
        var accounts = new FakeRepository<Account, Guid>();
        Assert.That(await AccountingRoleAccountPolicy.ResolveAsync(config, "Sales", "SalesInvoice", false, accounts, default), Is.Empty);
        Assert.ThrowsAsync<ConflictException>(async () => await AccountingRoleAccountPolicy.ResolveAsync(config, "Sales", "SalesInvoice", true, accounts, default));
    }

    [Test]
    public void WrongAccountClass_IsRejected()
    {
        var asset = Posting("1301", AccountClass.Asset, NormalBalance.Debit);
        Assert.Throws<ConflictException>(() => AccountingRoleAccountPolicy.Validate("SalesRevenue", asset));
    }

    [Test]
    public async Task Synchronization_ReplacesAccountWithoutChangingProfileStatus()
    {
        var profile = PostingProfile.Create(Guid.NewGuid(), "SALES", "Sales", "Sales", "SalesInvoice", true);
        var line = PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "SalesRevenue", Guid.NewGuid(), true);
        var repository = new FakeRepository<PostingProfileLine, Guid>([line]);
        var target = Guid.NewGuid();
        await AccountingRoleAccountPolicy.SynchronizeAsync(profile, [new("SalesRevenue", target, true)], repository, default);
        Assert.That(repository.Items.Single().Id, Is.EqualTo(line.Id));
        Assert.That(repository.Items.Single().AccountId, Is.EqualTo(target));
        Assert.That(profile.IsActive, Is.True);
    }
}
