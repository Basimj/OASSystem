using NUnit.Framework;
using OAS.Application.Accounting.PostingProfiles;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;
using OAS.Tests.Accounting.Application.Common;

namespace OAS.Tests.Accounting.Application.PostingProfiles;

[TestFixture]
public sealed class PostingRoleMappingGuardTests
{
    [TestCase("CustomerAdvances", "TaxPayable")]
    [TestCase("TaxPayable", "GoodsReceivedNotInvoiced")]
    [TestCase("GoodsReceivedNotInvoiced", "CustomerAdvances")]
    [TestCase("Inventory", "PurchaseTax")]
    public void IncompatibleRoles_MustHaveSeparateAccounts(string role, string other)
    {
        var id = Guid.NewGuid();
        Assert.Throws<ConflictException>(() => AccountingRoleAccountPolicy.ValidateSeparation(role, id, name => name == other ? id : null));
        Assert.DoesNotThrow(() => AccountingRoleAccountPolicy.ValidateSeparation(role, id, _ => Guid.NewGuid()));
    }

    [Test]
    public async Task LegacyCashAccount_CannotBeUsedAsInventoryEvenWhenPostingTypeAndClassAreValid()
    {
        var account = Account.Create(Guid.NewGuid(), "101", "Treasury", null, null, 1,
            AccountClass.Asset, AccountType.Posting, NormalBalance.Debit, true, false, false, false, true, null);
        var config = AccountingSettings.Create(Guid.NewGuid(), inventoryAccountId: account.Id);
        var cash = CashAccount.Create(Guid.NewGuid(), "11111", "Treasury", account.Id, Guid.NewGuid(), false, true);
        var guard = PostingRoleGuardTestFactory.Create(new FakeRepository<AccountingSettings, Guid>([config]), new FakeRepository<CashAccount, Guid>([cash]));
        Assert.DoesNotThrow(() => AccountingRoleAccountPolicy.Validate("Inventory", account));
        var error = Assert.ThrowsAsync<ConflictException>(async () => await guard.EnsureConfiguredAsync("Inventory", account.Id, default));
        Assert.That(error!.Code, Is.EqualTo("posting_role_linked_account"));
    }

    [Test]
    public async Task ProfileMustUseCentralAccount()
    {
        var inventory = Guid.NewGuid();
        var config = AccountingSettings.Create(Guid.NewGuid(), inventoryAccountId: inventory);
        var guard = PostingRoleGuardTestFactory.Create(new FakeRepository<AccountingSettings, Guid>([config]));
        await guard.EnsureConfiguredAsync("Inventory", inventory, default);
        var error = Assert.ThrowsAsync<ConflictException>(async () => await guard.EnsureConfiguredAsync("Inventory", Guid.NewGuid(), default));
        Assert.That(error!.Code, Is.EqualTo("posting_role_settings_mismatch"));
    }

    [Test]
    public void SubledgerCannotBeUsedForDefaultRole()
    {
        var account = Account.Create(Guid.NewGuid(), "2103", "Supplier", null, null, 1,
            AccountClass.Liability, AccountType.Subledger, NormalBalance.Credit, true, false, false, false, true, null);
        Assert.Throws<ConflictException>(() => AccountingRoleAccountPolicy.Validate("CustomerAdvances", account));
    }
}
