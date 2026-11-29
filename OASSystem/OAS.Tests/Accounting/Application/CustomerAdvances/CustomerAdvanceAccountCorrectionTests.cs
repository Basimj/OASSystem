using NUnit.Framework;
using OAS.Application.Accounting.CustomerAdvances.Services;
using OAS.Application.Accounting.Settings.Commands.UpdateAccountingSettings;
using OAS.Application.Accounting.Settings.Commands.ReclassifyCustomerAdvanceAccount;
using OAS.Contracts.Accounting.Settings;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;
using OAS.Tests.Accounting.Application.Common;

namespace OAS.Tests.Accounting.Application.CustomerAdvances;

[TestFixture]
public sealed class CustomerAdvanceAccountCorrectionTests
{
    private static Account Posting(string code, AccountClass accountClass, NormalBalance nature) =>
        Account.Create(Guid.NewGuid(), code, code, null, null, 1, accountClass, AccountType.Posting, nature,
            true, false, false, false, true, null);

    private sealed class Scenario
    {
        public Account Treasury { get; } = Posting("101", AccountClass.Asset, NormalBalance.Debit);
        public Account Tax { get; } = Posting("2102", AccountClass.Liability, NormalBalance.Credit);
        public Account Target { get; } = Posting("2103", AccountClass.Liability, NormalBalance.Credit);
        public Account Bank { get; } = Posting("1101", AccountClass.Asset, NormalBalance.Debit);
        public FakeRepository<CustomerAdvance, Guid> Advances { get; } = new();
        public FakeRepository<CustomerAdvanceApplication, Guid> Applications { get; } = new();
        public FakeRepository<JournalEntry, Guid> Journals { get; } = new();
        public FakeRepository<JournalEntryLine, Guid> Lines { get; } = new();
        public FakeRepository<ReceiptVoucher, Guid> Receipts { get; } = new();
        public FakeRepository<ReceiptVoucherLine, Guid> ReceiptLines { get; } = new();
        public FakePermissionChecker Permissions { get; } = new();
        public FakeRepository<CashAccount, Guid> CashAccounts { get; } = new();
        private readonly Guid _currency = Guid.NewGuid();
        private readonly Guid _base = Guid.NewGuid();
        private readonly Guid _actor = Guid.NewGuid();
        private readonly DateTime _now = DateTime.UtcNow;
        private readonly FiscalPeriod _period;

        public Scenario()
        {
            var date = DateOnly.FromDateTime(_now);
            _period = FiscalPeriod.Create(Guid.NewGuid(), Guid.NewGuid(), 1, "Open", date.AddDays(-5), date.AddDays(5), FiscalPeriodStatus.Open, false, false, false);
        }

        public CustomerAdvanceAccountCorrectionService Service() => new(Advances, Applications, ReceiptLines, Receipts, Journals, Lines,
            new FakeRepository<Account, Guid>([Treasury, Tax, Target, Bank]), new FakeRepository<FiscalPeriod, Guid>([_period]),
            CashAccounts, new FakeRepository<BankAccount, Guid>(), new FakeSequenceNumberGenerator(),
            new FakeCurrentUser { UserId = _actor.ToString() }, Permissions, TimeProvider.System, OAS.Tests.Accounting.Application.Common.PostingRoleGuardTestFactory.Create());

        public async Task<CustomerAdvance> AddAsync(Account old, decimal amount, string number)
        {
            var date = DateOnly.FromDateTime(_now);
            var customer = Guid.NewGuid();
            var receipt = ReceiptVoucher.CreateSettlementDocument(Guid.NewGuid(), $"RV-{number}", date, _base, "YER", 2, amount * 140m, "advance");
            var line = ReceiptVoucherLine.CreateSettlement(Guid.NewGuid(), receipt.Id, 1, SettlementPartyType.Customer, customer, null, null, "Customer",
                old.Id, PaymentMethod.Other, null, null, Bank.Id, _currency, "SAR", null, 2, amount, 140m, date, ExchangeRateType.Accounting,
                ExchangeRateSource.System, amount * 140m, null, null, null, null, null);
            receipt.AddLine(line);
            var journal = JournalEntry.Create(Guid.NewGuid(), $"JV-OLD-{number}", JournalType.Automatic, date, date, _period.Id, "Receipt", "Accounting", "ReceiptVoucher", receipt.Id, JournalEntryStatus.Draft);
            journal.SetBaseCurrencySnapshot(_base, "YER", 2);
            JournalEntryLine MakeLine(Guid account, int n, bool debit) => JournalEntryLine.CreateMultiCurrency(Guid.NewGuid(), journal.Id, n, account,
                debit ? amount * 140m : 0m, debit ? 0m : amount * 140m, _currency, "SAR", 2, debit ? amount : 0m, debit ? 0m : amount, 140m, date,
                ExchangeRateType.Accounting, ExchangeRateSource.System, null, customer, null, null, null, null, null, null, line.Id);
            journal.AddLine(MakeLine(Bank.Id, 1, true));
            journal.AddLine(MakeLine(old.Id, 2, false));
            journal.SetPendingApproval(); journal.Approve(_actor, _now); journal.Post(_actor, _now);
            receipt.SetJournalEntry(journal.Id); receipt.Approve(); receipt.Post(_actor, _now);
            var advance = CustomerAdvance.Create(Guid.NewGuid(), $"ADV-{number}", customer, Guid.NewGuid(), line.Id, _currency, "SAR", null, 2, _base, "YER", 2,
                amount, 140m, date, ExchangeRateType.Accounting, ExchangeRateSource.System, amount * 140m, _now);
            await Advances.AddAsync(advance); await Receipts.AddAsync(receipt); await ReceiptLines.AddAsync(line); await Journals.AddAsync(journal); await Lines.AddRangeAsync(journal.Lines);
            return advance;
        }
    }

    [Test]
    public async Task FourLegacyAdvances_CreateFourBalancedCorrections_AndPreserveReceipts()
    {
        var s = new Scenario();
        await s.AddAsync(s.Tax, 50m, "1"); await s.AddAsync(s.Tax, 1m, "2");
        await s.AddAsync(s.Treasury, 20m, "3"); await s.AddAsync(s.Treasury, 50m, "4");
        var service = s.Service();
        Assert.ThrowsAsync<ConflictException>(async () => await service.CorrectOpenAdvancesAsync(s.Target.Id, false, default));
        Assert.That(s.Journals.Items.Count, Is.EqualTo(4));
        await service.CorrectOpenAdvancesAsync(s.Target.Id, true, default);
        var corrections = s.Journals.Items.Where(x => x.SourceDocumentType == CustomerAdvanceAccountCorrectionService.DocumentType).ToArray();
        Assert.That(corrections.Length, Is.EqualTo(4));
        Assert.That(corrections.All(x => x.IsBalanced() && x.Status == JournalEntryStatus.Posted), Is.True);
        var lines = corrections.SelectMany(x => x.Lines).ToArray();
        Assert.That(lines.Where(x => x.AccountId == s.Tax.Id).Sum(x => x.DebitAmount), Is.EqualTo(7140m));
        Assert.That(lines.Where(x => x.AccountId == s.Treasury.Id).Sum(x => x.DebitAmount), Is.EqualTo(9800m));
        Assert.That(lines.Where(x => x.AccountId == s.Target.Id).Sum(x => x.CreditAmount), Is.EqualTo(16940m));
        Assert.That(lines.Where(x => x.AccountId == s.Target.Id).Sum(x => x.TransactionCreditAmount), Is.EqualTo(121m));
        Assert.That(s.ReceiptLines.Items.Count(x => x.CounterpartyAccountId == s.Target.Id), Is.Zero);
        Assert.That(s.Advances.Items.All(x => x.AppliedAmount == 0m), Is.True);
        // Fake repositories do not implement EF relationship persistence; mirror the saved lines.
        await s.Lines.AddRangeAsync(lines);
        foreach (var advance in s.Advances.Items)
            await service.EnsureApplicationAccountAsync(advance, s.Target.Id, default);
        await service.CorrectOpenAdvancesAsync(s.Target.Id, true, default);
        Assert.That(s.Journals.Items.Count, Is.EqualTo(8));
    }

    [Test]
    public async Task MissingConfirmationOrPostingPermission_DoesNotCreateCorrection()
    {
        var s = new Scenario(); await s.AddAsync(s.Treasury, 20m, "1");
        var service = s.Service(); s.Permissions.HasPermissionResult = false;
        Assert.ThrowsAsync<ForbiddenException>(async () => await service.CorrectOpenAdvancesAsync(s.Target.Id, true, default));
        Assert.That(s.Journals.Items.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task ApplicationOnDifferentAccount_IsBlockedBeforePosting()
    {
        var s = new Scenario(); var advance = await s.AddAsync(s.Tax, 50m, "1");
        var error = Assert.ThrowsAsync<ConflictException>(async () => await s.Service().EnsureApplicationAccountAsync(advance, s.Target.Id, default));
        Assert.That(error!.Code, Is.EqualTo("customer_advance_account_reconciliation_required"));
    }

    [Test]
    public async Task InconsistentPartialApplication_BlocksCorrection()
    {
        var s = new Scenario(); var advance = await s.AddAsync(s.Tax, 50m, "1");
        advance.Apply(1m, 140m);
        Assert.ThrowsAsync<ConflictException>(async () => await s.Service().CorrectOpenAdvancesAsync(s.Target.Id, true, default));
        Assert.That(s.Journals.Items.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task NormalSettingsSave_ReportsOpenAdvances_WithoutPostingCorrection()
    {
        var s = new Scenario();
        await s.AddAsync(s.Tax, 50m, "1");
        var config = AccountingSettings.Create(Guid.NewGuid());
        config.SetPostingAccounts(null, null, s.Tax.Id, null, null, null);
        typeof(AccountingSettings).GetProperty(nameof(AccountingSettings.RowVersion))!.SetValue(config, new byte[] { 1 });
        var settings = new FakeRepository<AccountingSettings, Guid>([config]);
        var profile = PostingProfile.Create(Guid.NewGuid(), "ADV", "ADV", "Accounting", "CustomerAdvanceApplication", true);
        var lines = new FakeRepository<PostingProfileLine, Guid>([PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "CustomerAdvances", s.Tax.Id, true)]);
        var handler = new UpdateAccountingSettingsCommandHandler(settings, new FakeRepository<Currency, Guid>(),
            new FakeRepository<Account, Guid>([s.Tax, s.Target]), s.Journals, s.Lines,
            new FakeRepository<PostingProfile, Guid>([profile]), lines, PostingRoleGuardTestFactory.Create(settings), s.Service());
        var request = new UpdateAccountingSettingsRequest(config.BaseCurrencyId, null, null, null, null, null, null, null,
            s.Target.Id, null, null, RowVersion: Convert.ToBase64String(config.RowVersion), Section: "purchasing");
        var error = Assert.ThrowsAsync<ConflictException>(async () => await handler.Handle(new UpdateAccountingSettingsCommand(request), default));
        Assert.That(error!.Code, Is.EqualTo("customer_advance_reclassification_required"));
        Assert.That(error.Message, Does.Contain("ADV-1").And.Contain("50 SAR").And.Contain("2102"));
        Assert.That(s.Journals.Items.Count, Is.EqualTo(1));
        Assert.That(config.CustomerAdvancesAccountId, Is.EqualTo(s.Tax.Id));
        Assert.That(lines.Items.Single().AccountId, Is.EqualTo(s.Tax.Id));
        var legacy = Assert.ThrowsAsync<ConflictException>(async () => await handler.Handle(
            new UpdateAccountingSettingsCommand(request with { ConfirmCustomerAdvanceCorrection = true }), default));
        Assert.That(legacy!.Code, Is.EqualTo("customer_advance_correction_separate_required"));
        Assert.That(s.Journals.Items.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task NormalAccountChange_WithNoOpenAdvances_DoesNotRequireCorrection()
    {
        var s = new Scenario();
        var advance = await s.AddAsync(s.Tax, 50m, "1");
        advance.Apply(50m, 7000m);
        await s.Service().EnsureAccountChangeAllowedAsync(s.Target.Id, default);
        Assert.That(s.Journals.Items.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task DedicatedCommand_ChangesOnlyAdvanceMapping_AndCreatesCorrection()
    {
        var s = new Scenario();
        await s.AddAsync(s.Tax, 50m, "1");
        // Intentionally unrelated legacy invalid setting: separate operation must not save/validate it.
        var config = AccountingSettings.Create(Guid.NewGuid(), inventoryAccountId: s.Tax.Id);
        config.SetPostingAccounts(null, null, s.Tax.Id, null, null, null);
        typeof(AccountingSettings).GetProperty(nameof(AccountingSettings.RowVersion))!.SetValue(config, new byte[] { 1 });
        var settings = new FakeRepository<AccountingSettings, Guid>([config]);
        var profile = PostingProfile.Create(Guid.NewGuid(), "ADV", "ADV", "Accounting", "CustomerAdvanceApplication", true);
        var lines = new FakeRepository<PostingProfileLine, Guid>([PostingProfileLine.Create(Guid.NewGuid(), profile.Id, "CustomerAdvances", s.Tax.Id, true)]);
        var handler = new ReclassifyCustomerAdvanceAccountCommandHandler(settings, new FakeRepository<Account, Guid>([s.Tax, s.Target]),
            new FakeRepository<PostingProfile, Guid>([profile]), lines, PostingRoleGuardTestFactory.Create(settings), s.Service());
        var request = new ReclassifyCustomerAdvanceAccountRequest(s.Target.Id, Convert.ToBase64String(config.RowVersion), true);
        Assert.ThrowsAsync<ConcurrencyException>(async () => await handler.Handle(new ReclassifyCustomerAdvanceAccountCommand(request with { RowVersion = "Ag==" }), default));
        Assert.That(s.Journals.Items.Count, Is.EqualTo(1));
        await handler.Handle(new ReclassifyCustomerAdvanceAccountCommand(request), default);
        Assert.That(config.CustomerAdvancesAccountId, Is.EqualTo(s.Target.Id));
        Assert.That(config.InventoryAccountId, Is.EqualTo(s.Tax.Id));
        Assert.That(lines.Items.Single().AccountId, Is.EqualTo(s.Target.Id));
        var correction = s.Journals.Items.Single(x => x.SourceDocumentType == CustomerAdvanceAccountCorrectionService.DocumentType);
        Assert.That(correction.IsBalanced(), Is.True);
    }

    [Test]
    public async Task CashLinkedHistoricalAccount_BlocksExplicitCorrectionWithoutPostingAnyJournal()
    {
        var s = new Scenario();
        await s.AddAsync(s.Tax, 50m, "1");
        await s.AddAsync(s.Treasury, 20m, "2");
        await s.CashAccounts.AddAsync(CashAccount.Create(Guid.NewGuid(), "CASH", "Cash", s.Treasury.Id, Guid.NewGuid(), false, true));
        var error = Assert.ThrowsAsync<ConflictException>(async () => await s.Service().CorrectOpenAdvancesAsync(s.Target.Id, true, default));
        Assert.That(error!.Code, Is.EqualTo("customer_advance_correction_settlement_account"));
        Assert.That(error.Message, Does.Contain("ADV-2").And.Contain("101").And.Contain("20 SAR"));
        Assert.That(error.Message, Does.Not.Contain("قاعدة اختبار"));
        Assert.That(s.Journals.Items.Count, Is.EqualTo(2));
    }

    [Test]
    public void SharedTaxAccount_CannotBeConfiguredForAdvances()
    {
        var s = new Scenario(); var settings = AccountingSettings.Create(Guid.NewGuid());
        settings.SetPostingAccounts(null, s.Tax.Id, s.Tax.Id, null, null, null);
        var error = Assert.ThrowsAsync<ConflictException>(async () => await s.Service().ValidateConfiguredAccountAsync(settings, s.Tax.Id, default));
        Assert.That(error!.Code, Is.EqualTo("customer_advance_account_role_conflict"));
    }
}
