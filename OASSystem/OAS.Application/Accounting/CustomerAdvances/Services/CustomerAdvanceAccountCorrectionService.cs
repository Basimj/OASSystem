using OAS.Application.Abstractions.Numbering;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Abstractions.Security;
using OAS.Application.Accounting.Authorization;
using OAS.Application.Accounting.PostingProfiles;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;

namespace OAS.Application.Accounting.CustomerAdvances.Services;

/// <summary>Reclassifies verified, unapplied legacy advances without changing the receipt or original journal.</summary>
public sealed class CustomerAdvanceAccountCorrectionService(
    IRepository<CustomerAdvance, Guid> advances,
    IReadRepository<CustomerAdvanceApplication, Guid> applications,
    IReadRepository<ReceiptVoucherLine, Guid> receiptLines,
    IReadRepository<ReceiptVoucher, Guid> receipts,
    IRepository<JournalEntry, Guid> journals,
    IReadRepository<JournalEntryLine, Guid> journalLines,
    IReadRepository<Account, Guid> accounts,
    IReadRepository<FiscalPeriod, Guid> fiscalPeriods,
    IReadRepository<CashAccount, Guid> cashAccounts,
    IReadRepository<BankAccount, Guid> bankAccounts,
    ISequenceNumberGenerator sequences,
    ICurrentUser currentUser,
    IPermissionChecker permissions,
    TimeProvider timeProvider,
    PostingRoleMappingGuard mappingGuard)
{
    public const string DocumentType = "CustomerAdvanceAccountCorrection";

    public async Task ValidateConfiguredAccountAsync(AccountingSettings settings, Guid accountId, CancellationToken ct)
    {
        if (settings.CustomerAdvancesAccountId != accountId || settings.TaxPayableAccountId == accountId || settings.GrniAccountId == accountId)
            throw new ConflictException("customer_advance_account_role_conflict", "خصص حساب التزامات مستقلًا لدفعات العملاء المقدمة؛ لا تستخدم حساب الضرائب أو البضاعة المستلمة غير المفوترة.");
        var account = await accounts.GetByIdAsync(accountId, ct) ?? throw new NotFoundException(nameof(Account), accountId);
        AccountingRoleAccountPolicy.Validate("CustomerAdvances", account);
        await mappingGuard.EnsureIndependentAsync("CustomerAdvances", accountId, ct);
    }

    private async Task EnsureNotSettlementAccountAsync(Account account, CustomerAdvance advance, CancellationToken ct)
    {
        var accountId = account.Id;
        if (await cashAccounts.CountAsync(new Specification<CashAccount>().Where(x => x.AccountId == accountId), ct) > 0 ||
            await bankAccounts.CountAsync(new Specification<BankAccount>().Where(x => x.AccountId == accountId), ct) > 0)
            throw new ConflictException("customer_advance_correction_settlement_account",
                $"دفعات العملاء المقدمة: العربون {advance.AdvanceNumber} ({advance.Amount - advance.AppliedAmount:0.####} {advance.CurrencyCodeSnapshot}) مرتبط بالحساب {account.Code} — {account.NameAr}، وهو حساب صندوق أو بنك. يلزم تسوية أو إعادة تصنيف محاسبي معتمد يراعي رصيد العملة والورديات والمطابقات؛ لا يمكن تصحيحه آليًا.");
    }

    // The original credit must agree with the advance and the posted receipt in both currencies.
    private async Task<Guid> ReadOriginalAccountAsync(CustomerAdvance advance, CancellationToken ct)
    {
        var line = await receiptLines.GetByIdAsync(advance.ReceiptVoucherLineId, ct);
        if (line is null || line.CounterpartyAccountId is not Guid originalId || line.SettlementAccountId is not Guid settlementId ||
            originalId == settlementId || line.CustomerId != advance.CustomerId || line.CurrencyId != advance.CurrencyId ||
            line.PartyType != SettlementPartyType.Customer || line.Amount != advance.Amount || line.BaseAmount != advance.BaseAmount || line.ExchangeRate != advance.ExchangeRate)
            throw InvalidSource(advance);
        var receipt = await receipts.GetByIdAsync(line.ReceiptVoucherId, ct);
        if (receipt is null || receipt.Status != ReceiptVoucherStatus.Posted || receipt.JournalEntryId is not Guid journalId)
            throw InvalidSource(advance);
        var journal = await journals.GetByIdAsync(journalId, ct);
        if (journal is null || journal.Status != JournalEntryStatus.Posted || journal.ReversedJournalId.HasValue ||
            journal.SourceModule != "Accounting" || journal.SourceDocumentType != "ReceiptVoucher" || journal.SourceDocumentId != receipt.Id || journal.BaseCurrencyId != advance.BaseCurrencyId)
            throw InvalidSource(advance);
        var lines = await journalLines.ListAsync(new Specification<JournalEntryLine>().Where(x => x.JournalEntryId == journalId && x.SourceDocumentLineId == line.Id), ct);
        if (lines.Count != 2 || !lines.Any(x => x.AccountId == originalId && Matches(x, advance, false)) ||
            !lines.Any(x => x.AccountId == settlementId && Matches(x, advance, true)))
            throw InvalidSource(advance);
        return originalId;
    }

    private static bool Matches(JournalEntryLine line, CustomerAdvance advance, bool debit) =>
        line.CustomerId == advance.CustomerId && line.TransactionCurrencyId == advance.CurrencyId &&
        line.TransactionCurrencyCodeSnapshot == advance.CurrencyCodeSnapshot && line.TransactionCurrencyDecimalPlacesSnapshot == advance.CurrencyDecimalPlacesSnapshot &&
        line.ExchangeRate == advance.ExchangeRate && line.ExchangeRateDate == advance.ExchangeRateDate && line.ExchangeRateType == advance.ExchangeRateType &&
        line.ExchangeRateSource == advance.ExchangeRateSource &&
        line.DebitAmount == (debit ? advance.BaseAmount : 0m) && line.CreditAmount == (debit ? 0m : advance.BaseAmount) &&
        line.TransactionDebitAmount == (debit ? advance.Amount : 0m) && line.TransactionCreditAmount == (debit ? 0m : advance.Amount);

    private static ConflictException InvalidSource(CustomerAdvance advance) =>
        new("customer_advance_correction_source_invalid", $"تعذر مطابقة العربون {advance.AdvanceNumber} مع سند القبض والقيد الأصلي؛ راجعه محاسبيًا قبل التصحيح.");

    private async Task<(Guid AccountId, bool Corrected)> ReadEffectiveAccountAsync(CustomerAdvance advance, CancellationToken ct)
    {
        var original = await ReadOriginalAccountAsync(advance, ct);
        var corrections = await journals.ListAsync(new Specification<JournalEntry>().Where(x => x.SourceModule == "Accounting" && x.SourceDocumentType == DocumentType && x.SourceDocumentId == advance.Id), ct);
        if (corrections.Count == 0) return (original, false);
        if (corrections.Count != 1 || corrections[0].Status != JournalEntryStatus.Posted || corrections[0].ReversedJournalId.HasValue || corrections[0].BaseCurrencyId != advance.BaseCurrencyId)
            throw InvalidSource(advance);
        var correctionId = corrections[0].Id;
        var lines = await journalLines.ListAsync(new Specification<JournalEntryLine>().Where(x => x.JournalEntryId == correctionId), ct);
        if (lines.Count != 2 || !lines.Any(x => x.AccountId == original && x.SourceDocumentLineId == advance.Id && Matches(x, advance, true)))
            throw InvalidSource(advance);
        var credit = lines.SingleOrDefault(x => x.AccountId != original && x.SourceDocumentLineId == advance.Id && Matches(x, advance, false));
        return credit is null ? throw InvalidSource(advance) : (credit.AccountId, true);
    }

    public async Task EnsureApplicationAccountAsync(CustomerAdvance advance, Guid configuredAccountId, CancellationToken ct)
    {
        var effective = await ReadEffectiveAccountAsync(advance, ct);
        if (effective.AccountId != configuredAccountId)
            throw new ConflictException("customer_advance_account_reconciliation_required", $"العربون {advance.AdvanceNumber} مرتبط بحساب تاريخي مختلف. سوِّ العربون أو استخدم إجراء إعادة تصنيف دفعات العملاء المقدمة قبل تطبيقه.");
        await EnsurePriorApplicationsAsync(advance, effective.AccountId, ct);
    }

    // A prior application on another account cannot be repaired by transferring the entire receipt.
    private async Task EnsurePriorApplicationsAsync(CustomerAdvance advance, Guid effectiveAccount, CancellationToken ct)
    {
        var prior = await applications.ListAsync(new Specification<CustomerAdvanceApplication>().Where(x => x.CustomerAdvanceId == advance.Id), ct);
        if (prior.Sum(x => x.Amount) != advance.AppliedAmount || prior.Sum(x => x.BaseAmount) != advance.BaseAppliedAmount)
            throw InvalidSource(advance);
        foreach (var application in prior)
        {
            var journal = await journals.GetByIdAsync(application.JournalEntryId, ct);
            if (journal is null || journal.Status != JournalEntryStatus.Posted || journal.ReversedJournalId.HasValue ||
                journal.SourceModule != "Accounting" || journal.SourceDocumentType != "CustomerAdvanceApplication" || journal.SourceDocumentId != application.Id)
                throw InvalidSource(advance);
            var lines = await journalLines.ListAsync(new Specification<JournalEntryLine>().Where(x => x.JournalEntryId == application.JournalEntryId), ct);
            if (lines.Count(x => x.LineNumber == 1 && x.AccountId == effectiveAccount && x.DebitAmount == application.BaseAmount && x.CreditAmount == 0m &&
                x.TransactionCurrencyId == advance.CurrencyId && x.TransactionDebitAmount == application.Amount && x.SourceDocumentLineId == application.Id) != 1)
                throw new ConflictException("customer_advance_application_history_mismatch", $"تطبيق سابق للعربون {advance.AdvanceNumber} استخدم حسابًا مختلفًا؛ يلزم تصحيح محاسبي مستقل.");
        }
    }

    private Task<IReadOnlyList<CustomerAdvance>> ReadOpenAdvancesAsync(CancellationToken ct) =>
        advances.ListAsync(new Specification<CustomerAdvance>().Where(x => x.IsActive &&
            (x.Status == CustomerAdvanceStatus.Available || x.Status == CustomerAdvanceStatus.PartiallyApplied) && x.Amount > x.AppliedAmount), ct);

    // A normal settings save is read-only with respect to journals and advances.
    public async Task EnsureAccountChangeAllowedAsync(Guid? newId, CancellationToken ct)
    {
        var open = await ReadOpenAdvancesAsync(ct);
        if (open.Count == 0) return;
        if (newId is not Guid target)
            throw new ConflictException("customer_advance_account_required", "دفعات العملاء المقدمة: لا يمكن إلغاء الحساب مع وجود دفعات مقدمة غير مسواة.");

        var mismatches = new List<(CustomerAdvance Advance, Guid AccountId)>();
        foreach (var advance in open)
        {
            var effective = await ReadEffectiveAccountAsync(advance, ct);
            await EnsurePriorApplicationsAsync(advance, effective.AccountId, ct);
            if (effective.AccountId != target) mismatches.Add((advance, effective.AccountId));
        }
        if (mismatches.Count == 0) return;
        var amounts = string.Join("، ", mismatches.GroupBy(x => x.Advance.CurrencyCodeSnapshot)
            .Select(g => $"{g.Sum(x => x.Advance.Amount - x.Advance.AppliedAmount):0.####} {g.Key}"));
        var baseAmounts = string.Join("، ", mismatches.GroupBy(x => x.Advance.BaseCurrencyCodeSnapshot)
            .Select(g => $"{g.Sum(x => x.Advance.BaseAmount - x.Advance.BaseAppliedAmount):0.####} {g.Key}"));
        var accountCodes = new List<string>();
        foreach (var id in mismatches.Select(x => x.AccountId).Distinct())
        {
            var account = await accounts.GetByIdAsync(id, ct);
            accountCodes.Add(account is null ? id.ToString() : $"{account.Code} — {account.NameAr}");
        }
        var numbers = string.Join("، ", mismatches.Take(5).Select(x => x.Advance.AdvanceNumber));
        throw new ConflictException("customer_advance_reclassification_required",
            $"دفعات العملاء المقدمة: يوجد {mismatches.Count} عربون مفتوح مرتبط بحساب تاريخي مختلف. المتبقي: {amounts}؛ بالقيمة الأساسية: {baseAmounts}. الحسابات: {string.Join("، ", accountCodes)}. العربونات: {numbers}{(mismatches.Count > 5 ? "…" : "")}. سوِّ العربونات أو استخدم إجراء إعادة التصنيف المستقل قبل تغيير الحساب.");
    }

    public async Task CorrectOpenAdvancesAsync(Guid? newId, bool confirmed, CancellationToken ct)
    {
        var open = await ReadOpenAdvancesAsync(ct);
        if (open.Count == 0) return;
        if (newId is not Guid target)
            throw new ConflictException("customer_advance_account_required", "لا يمكن إلغاء حساب العربونات مع وجود دفعات مقدمة غير مسواة.");
        var targetAccount = await accounts.GetByIdAsync(target, ct) ?? throw new NotFoundException(nameof(Account), target);
        AccountingRoleAccountPolicy.Validate("CustomerAdvances", targetAccount);
        await mappingGuard.EnsureIndependentAsync("CustomerAdvances", target, ct);
        var plans = new List<(CustomerAdvance Advance, Guid OldAccount)>();
        foreach (var item in open)
        {
            // Track and touch the row so a concurrent application cannot commit against the old mapping.
            var advance = await advances.GetForUpdateAsync(item.Id, ct) ?? throw InvalidSource(item);
            if (advance.Amount <= advance.AppliedAmount || !advance.IsActive || advance.Status is not (CustomerAdvanceStatus.Available or CustomerAdvanceStatus.PartiallyApplied))
                throw new ConcurrencyException("تغير العربون أثناء التصحيح؛ أعد تحميل الإعدادات.");
            var effective = await ReadEffectiveAccountAsync(advance, ct);
            await EnsurePriorApplicationsAsync(advance, effective.AccountId, ct);
            if (effective.AccountId == target) continue;
            if (advance.AppliedAmount != 0m || advance.BaseAppliedAmount != 0m || effective.Corrected)
                throw new ConflictException("customer_advance_correction_complex", $"العربون {advance.AdvanceNumber} مطبق جزئيًا أو سبق تصحيحه؛ يلزم تسويته أو مراجعته محاسبيًا قبل تغيير حسابه.");
            var oldAccount = await accounts.GetByIdAsync(effective.AccountId, ct) ?? throw InvalidSource(advance);
            if (!oldAccount.CanReceivePosting()) throw InvalidSource(advance);
            await EnsureNotSettlementAccountAsync(oldAccount, advance, ct);
            // Other operational and party ledgers require a specialized subledger correction as well.
            await mappingGuard.EnsureIndependentAsync("CustomerAdvances", oldAccount.Id, ct);
            plans.Add((advance, effective.AccountId));
        }
        if (plans.Count == 0) return;
        if (!confirmed)
            throw new ConflictException("customer_advance_correction_confirmation_required", $"يوجد {plans.Count} عربون يحتاج إلى إعادة تصنيف بقيمة أساسية {plans.Sum(x => x.Advance.BaseAmount):0.####}. أكد إجراء إعادة التصنيف المستقل.");
        if (!Guid.TryParse(currentUser.UserId, out var actor) || actor == Guid.Empty ||
            !await permissions.HasPermissionAsync(AccountingPermissions.Journals.Create, ct) ||
            !await permissions.HasPermissionAsync(AccountingPermissions.Journals.Approve, ct) ||
            !await permissions.HasPermissionAsync(AccountingPermissions.Journals.Post, ct))
            throw new ForbiddenException();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var date = DateOnly.FromDateTime(now);
        var periods = await fiscalPeriods.ListAsync(new Specification<FiscalPeriod>().Where(x => x.StartDate <= date && x.EndDate >= date), ct);
        if (periods.Count != 1 || !periods[0].CanPostAccounting())
            throw new ConflictException("customer_advance_correction_period_closed", "افتح فترة مالية تسمح بالترحيل في تاريخ إعادة التصنيف.");
        foreach (var plan in plans)
        {
            var advance = plan.Advance;
            var number = await sequences.NextAsync($"JournalEntry-{date.Year}", ct);
            var journal = JournalEntry.Create(Guid.NewGuid(), $"JV-{date.Year:0000}-{number:000000}", JournalType.Automatic,
                date, date, periods[0].Id, $"إعادة تصنيف حساب العربون {advance.AdvanceNumber}", "Accounting", DocumentType, advance.Id, JournalEntryStatus.Draft);
            journal.SetBaseCurrencySnapshot(advance.BaseCurrencyId, advance.BaseCurrencyCodeSnapshot, advance.BaseCurrencyDecimalPlacesSnapshot);
            journal.AddLine(CreateLine(journal.Id, 1, plan.OldAccount, advance, true));
            journal.AddLine(CreateLine(journal.Id, 2, target, advance, false));
            journal.SetPendingApproval();
            journal.Approve(actor, now);
            journal.Post(actor, now);
            await journals.AddAsync(journal, ct);
            advances.Update(advance);
        }
    }

    private static JournalEntryLine CreateLine(Guid journalId, int number, Guid accountId, CustomerAdvance advance, bool debit) =>
        JournalEntryLine.CreateMultiCurrency(Guid.NewGuid(), journalId, number, accountId,
            debit ? advance.BaseAmount : 0m, debit ? 0m : advance.BaseAmount,
            advance.CurrencyId, advance.CurrencyCodeSnapshot, advance.CurrencyDecimalPlacesSnapshot,
            debit ? advance.Amount : 0m, debit ? 0m : advance.Amount,
            advance.ExchangeRate, advance.ExchangeRateDate, advance.ExchangeRateType, advance.ExchangeRateSource,
            $"تصحيح حساب العربون {advance.AdvanceNumber}", advance.CustomerId, null, null, null, null, null, null, advance.Id, "CustomerAdvances");
}
