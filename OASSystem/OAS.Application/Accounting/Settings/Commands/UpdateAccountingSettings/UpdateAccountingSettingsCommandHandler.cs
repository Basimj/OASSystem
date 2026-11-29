using MediatR;
using OAS.Application.Accounting.PostingProfiles;
using OAS.Application.Accounting.CustomerAdvances.Services;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;
using DomainRateType = OAS.Domain.Accounting.Enums.ExchangeRateType;

namespace OAS.Application.Accounting.Settings.Commands.UpdateAccountingSettings;

public sealed class UpdateAccountingSettingsCommandHandler(
    IRepository<AccountingSettings, Guid> repository,
    IReadRepository<Currency, Guid> currencies,
    IReadRepository<Account, Guid> accounts,
    IReadRepository<JournalEntry, Guid> journals,
    IReadRepository<JournalEntryLine, Guid> journalLines,
    IRepository<PostingProfile, Guid> postingProfiles,
    IRepository<PostingProfileLine, Guid> postingProfileLines,
    PostingRoleMappingGuard mappingGuard,
    CustomerAdvanceAccountCorrectionService? advanceCorrection = null)
    : IRequestHandler<UpdateAccountingSettingsCommand>
{
    public async Task Handle(
        UpdateAccountingSettingsCommand request,
        CancellationToken cancellationToken)
    {
        var data = request.Request;
        if (data.ConfirmCustomerAdvanceCorrection)
            throw new ConflictException("customer_advance_correction_separate_required", "إعادة تصنيف دفعات العملاء المقدمة إجراء مستقل؛ استخدم زر إعادة التصنيف بدلاً من حفظ الإعدادات.");
        var section = data.Section ?? "all";
        if (section is not ("all" or "general" or "exchange" or "purchasing"))
            throw new ConflictException("settings_section_invalid", "قسم إعدادات المحاسبة غير معروف.");

        var entity = await repository.GetForUpdateAsync(AccountingSettings.SingletonId, cancellationToken);
        if (entity is null && section is not ("all" or "general"))
            throw new ConflictException("settings_missing", "احفظ الإعدادات الأساسية أولاً.");

        var general = section is "all" or "general";
        var exchange = section is "all" or "exchange";
        var posting = section is "all" or "purchasing";

        // Merge outside the requested section from persisted values, not from the client.
        if (section != "all")
        {
            data = data with
            {
                BaseCurrencyId = general ? data.BaseCurrencyId : entity!.BaseCurrencyId,
                DefaultExchangeRateType = general ? data.DefaultExchangeRateType : (OAS.Contracts.Accounting.Enums.ExchangeRateType)(byte)entity!.DefaultExchangeRateType,
                EmployeeParentAccountId = general ? data.EmployeeParentAccountId : entity?.EmployeeParentAccountId,
                CashParentAccountId = general ? data.CashParentAccountId : entity?.CashParentAccountId,
                BankParentAccountId = general ? data.BankParentAccountId : entity?.BankParentAccountId,
                RetainedEarningsAccountId = general ? data.RetainedEarningsAccountId : entity?.RetainedEarningsAccountId,
                ExchangeGainAccountId = exchange ? data.ExchangeGainAccountId : entity?.ExchangeGainAccountId,
                ExchangeLossAccountId = exchange ? data.ExchangeLossAccountId : entity?.ExchangeLossAccountId,
                SalesRevenueAccountId = posting ? data.SalesRevenueAccountId : entity?.SalesRevenueAccountId,
                TaxPayableAccountId = posting ? data.TaxPayableAccountId : entity?.TaxPayableAccountId,
                CustomerAdvancesAccountId = posting ? data.CustomerAdvancesAccountId : entity?.CustomerAdvancesAccountId,
                CogsAccountId = posting ? data.CogsAccountId : entity?.CogsAccountId,
                InventoryAccountId = posting ? data.InventoryAccountId : entity?.InventoryAccountId,
                GrniAccountId = posting ? data.GrniAccountId : entity?.GrniAccountId,
                PurchaseTaxAccountId = posting ? data.PurchaseTaxAccountId : entity?.PurchaseTaxAccountId,
                PurchasePriceVarianceAccountId = posting ? data.PurchasePriceVarianceAccountId : entity?.PurchasePriceVarianceAccountId,
                OpeningOffsetAccountId = posting ? data.OpeningOffsetAccountId : entity?.OpeningOffsetAccountId,
                ProductionDamageExpenseAccountId = posting ? data.ProductionDamageExpenseAccountId : entity?.ProductionDamageExpenseAccountId,
            };
        }

        if (general)
        {
            var currency = await currencies.GetByIdAsync(data.BaseCurrencyId, cancellationToken)
                ?? throw new NotFoundException(nameof(Currency), data.BaseCurrencyId);
            if (!currency.IsActive)
                throw new ConflictException("base_currency_inactive", "العملة الأساسية يجب أن تكون نشطة.");
        }
        if (general)
        {
            await ValidateAssetControlAsync(data.EmployeeParentAccountId, "employee_parent_account_invalid", cancellationToken);
            await ValidateAssetControlAsync(data.CashParentAccountId, "cash_parent_account_invalid", cancellationToken);
            await ValidateAssetControlAsync(data.BankParentAccountId, "bank_parent_account_invalid", cancellationToken);
            await ValidateRetainedEarningsAsync(data.RetainedEarningsAccountId, cancellationToken);
        }
        if (exchange)
        {
            await ValidateRoleAsync("ExchangeGain", data.ExchangeGainAccountId, cancellationToken);
            await ValidateRoleAsync("ExchangeLoss", data.ExchangeLossAccountId, cancellationToken);
        }
        if (posting)
        {
            await ValidateRoleAsync("SalesRevenue", data.SalesRevenueAccountId, cancellationToken);
            await ValidateRoleAsync("TaxPayable", data.TaxPayableAccountId, cancellationToken);
            await ValidateRoleAsync("CustomerAdvances", data.CustomerAdvancesAccountId, cancellationToken);
            Guid? LookupRole(string role) => role switch
            {
                "CustomerAdvances" => data.CustomerAdvancesAccountId,
                "TaxPayable" => data.TaxPayableAccountId,
                "GoodsReceivedNotInvoiced" => data.GrniAccountId,
                "Inventory" => data.InventoryAccountId,
                "PurchaseTax" => data.PurchaseTaxAccountId,
                _ => null
            };
            foreach (var role in new[] { "CustomerAdvances", "TaxPayable", "GoodsReceivedNotInvoiced", "Inventory", "PurchaseTax" })
                if (LookupRole(role) is Guid roleId)
                    AccountingRoleAccountPolicy.ValidateSeparation(role, roleId, LookupRole);
            await ValidateRoleAsync("COGS", data.CogsAccountId, cancellationToken);
            await ValidateRoleAsync("Inventory", data.InventoryAccountId, cancellationToken);
            await ValidateRoleAsync("GoodsReceivedNotInvoiced", data.GrniAccountId, cancellationToken);
            await ValidateRoleAsync("PurchaseTax", data.PurchaseTaxAccountId, cancellationToken);
            await ValidateRoleAsync("PurchasePriceVariance", data.PurchasePriceVarianceAccountId, cancellationToken);
            await ValidateRoleAsync("OpeningOffset", data.OpeningOffsetAccountId, cancellationToken);
            await ValidateRoleAsync("ProductionDamageExpense", data.ProductionDamageExpenseAccountId, cancellationToken);
        }

        if (entity is null)
        {
            entity = AccountingSettings.Create(
                data.BaseCurrencyId,
                data.EmployeeParentAccountId,
                data.CashParentAccountId,
                data.BankParentAccountId,
                data.ExchangeGainAccountId,
                data.ExchangeLossAccountId,
                (DomainRateType)(byte)data.DefaultExchangeRateType,
                data.RetainedEarningsAccountId,
                data.GrniAccountId,
                data.PurchaseTaxAccountId,
                data.PurchasePriceVarianceAccountId,
                data.InventoryAccountId);

            entity.SetPostingAccounts(data.SalesRevenueAccountId, data.TaxPayableAccountId, data.CustomerAdvancesAccountId, data.CogsAccountId, data.OpeningOffsetAccountId, data.ProductionDamageExpenseAccountId);
            await repository.AddAsync(entity, cancellationToken);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(data.RowVersion))
                throw new ConcurrencyException("Accounting settings row version is required.");

            byte[] requestedRowVersion;
            try
            {
                requestedRowVersion = Convert.FromBase64String(data.RowVersion);
            }
            catch (FormatException ex)
            {
                throw new ConcurrencyException("Accounting settings row version is invalid.", ex);
            }

            if (!entity.RowVersion.SequenceEqual(requestedRowVersion))
                throw new ConcurrencyException("Accounting settings were modified by another user.");

            if (entity.BaseCurrencyId != data.BaseCurrencyId &&
                await journals.CountAsync(
                    new Specification<JournalEntry>()
                        .Where(x =>
                            x.Status == JournalEntryStatus.Posted ||
                            x.Status == JournalEntryStatus.Reversed),
                    cancellationToken) > 0)
            {
                throw new ConflictException(
                    "base_currency_change_blocked",
                    "Base currency cannot be changed after posted journals exist.");
            }

            // Unrelated posted journals must not prevent fixing an unused account mapping.
            if (posting)
            {
                await EnsureSharedAccountChangeAllowedAsync(entity.InventoryAccountId, data.InventoryAccountId, "المخزون", cancellationToken);
                await EnsureSharedAccountChangeAllowedAsync(entity.GrniAccountId, data.GrniAccountId, "بضاعة مستلمة غير مفوترة (GRNI)", cancellationToken);
                if (advanceCorrection is null)
                    await EnsureSharedAccountChangeAllowedAsync(entity.CustomerAdvancesAccountId, data.CustomerAdvancesAccountId, "دفعات العملاء المقدمة", cancellationToken);
                else if (entity.CustomerAdvancesAccountId != data.CustomerAdvancesAccountId)
                    await advanceCorrection.EnsureAccountChangeAllowedAsync(data.CustomerAdvancesAccountId, cancellationToken);
            }

            entity.Update(
                data.BaseCurrencyId,
                data.EmployeeParentAccountId,
                data.CashParentAccountId,
                data.BankParentAccountId,
                data.ExchangeGainAccountId,
                data.ExchangeLossAccountId,
                (DomainRateType)(byte)data.DefaultExchangeRateType,
                data.RetainedEarningsAccountId,
                data.GrniAccountId,
                data.PurchaseTaxAccountId,
                data.PurchasePriceVarianceAccountId,
                data.InventoryAccountId);

            entity.SetPostingAccounts(data.SalesRevenueAccountId, data.TaxPayableAccountId, data.CustomerAdvancesAccountId, data.CogsAccountId, data.OpeningOffsetAccountId, data.ProductionDamageExpenseAccountId);
            repository.Update(entity);
        }

        // Persist the inherited role projection in the same transaction as settings.
        // Never create, activate or deactivate a profile here.
        if (!posting) return;
        if (advanceCorrection is not null && entity.CustomerAdvancesAccountId is Guid configuredAdvance)
            await advanceCorrection.ValidateConfiguredAccountAsync(entity, configuredAdvance, cancellationToken);
        var profiles = await postingProfiles.ListAsync(new Specification<PostingProfile>().Tracking(), cancellationToken);
        var plans = new List<(PostingProfile Profile, IReadOnlyList<OAS.Contracts.Accounting.PostingProfiles.CreatePostingProfileLineRequest> Lines)>();
        foreach (var profile in profiles)
        {
            if (!profile.IsActive || AccountingRoleAccountPolicy.Roles(profile.Module, profile.DocumentType).Count == 0) continue;
            var desired = await AccountingRoleAccountPolicy.ResolveAsync(entity, profile.Module, profile.DocumentType, profile.IsActive, accounts, cancellationToken, mappingGuard);
            plans.Add((profile, desired));
        }
        foreach (var plan in plans)
            await AccountingRoleAccountPolicy.SynchronizeAsync(plan.Profile, plan.Lines, postingProfileLines, cancellationToken);
    }

    private async Task EnsureSharedAccountChangeAllowedAsync(Guid? oldId, Guid? newId, string label, CancellationToken ct)
    {
        if (!oldId.HasValue || oldId == newId) return;
        var oldLines = await journalLines.ListAsync(new Specification<JournalEntryLine>().Where(x => x.AccountId == oldId.Value), ct);
        foreach (var batch in oldLines.Select(x => x.JournalEntryId).Distinct().Chunk(500))
        {
            if (await journals.CountAsync(new Specification<JournalEntry>().Where(j => batch.Contains(j.Id) &&
                (j.Status == JournalEntryStatus.Posted || j.Status == JournalEntryStatus.Reversed)), ct) > 0)
                throw new ConflictException("shared_posting_account_change_blocked", $"حساب {label} السابق مستخدم في قيود مرحلة؛ يلزم تصحيح محاسبي مراقب قبل تغييره.");
        }
    }

    private async Task ValidateAssetControlAsync(
        Guid? id,
        string code,
        CancellationToken cancellationToken)
    {
        if (!id.HasValue)
            return;

        var account = await accounts.GetByIdAsync(id.Value, cancellationToken)
            ?? throw new NotFoundException(nameof(Account), id.Value);

        if (!account.IsActive ||
            !account.IsControlAccount ||
            account.AccountType != AccountType.Control ||
            account.AccountClass != AccountClass.Asset ||
            account.NormalBalance != NormalBalance.Debit)
        {
            throw new ConflictException(
                code,
                "Parent account must be an active Asset/Debit control account.");
        }
    }

    private async Task ValidateRetainedEarningsAsync(
        Guid? id,
        CancellationToken cancellationToken)
    {
        if (!id.HasValue)
            return;

        var account = await accounts.GetByIdAsync(id.Value, cancellationToken)
            ?? throw new NotFoundException(nameof(Account), id.Value);

        if (!account.CanReceivePosting() || account.AccountType != AccountType.Posting || account.IsControlAccount ||
            account.AccountClass != AccountClass.Equity ||
            account.NormalBalance != NormalBalance.Credit)
        {
            throw new ConflictException(
                "retained_earnings_account_invalid",
                "حساب الأرباح المحتجزة يجب أن يكون حساب حقوق ملكية نشطًا، دائنًا، وقابلًا للترحيل.");
        }
        await mappingGuard.EnsureIndependentAsync("RetainedEarnings", id.Value, cancellationToken);
    }

    private async Task ValidateRoleAsync(string role, Guid? id, CancellationToken ct)
    {
        if (!id.HasValue) return;
        var account = await accounts.GetByIdAsync(id.Value, ct) ?? throw new NotFoundException(nameof(Account), id.Value);
        AccountingRoleAccountPolicy.Validate(role, account);
        await mappingGuard.EnsureIndependentAsync(role, id.Value, ct);
    }
}
