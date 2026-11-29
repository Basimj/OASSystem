using MediatR;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Accounting.CustomerAdvances.Services;
using OAS.Application.Accounting.PostingProfiles;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Accounting.Entities;

namespace OAS.Application.Accounting.Settings.Commands.ReclassifyCustomerAdvanceAccount;

/// <summary>Atomically reclassifies eligible advances and changes only their central account and inherited profile.</summary>
public sealed class ReclassifyCustomerAdvanceAccountCommandHandler(
    IRepository<AccountingSettings, Guid> settings,
    IReadRepository<Account, Guid> accounts,
    IRepository<PostingProfile, Guid> profiles,
    IRepository<PostingProfileLine, Guid> profileLines,
    PostingRoleMappingGuard mappingGuard,
    CustomerAdvanceAccountCorrectionService correction)
    : IRequestHandler<ReclassifyCustomerAdvanceAccountCommand>
{
    public async Task Handle(ReclassifyCustomerAdvanceAccountCommand request, CancellationToken ct)
    {
        var data = request.Request;
        if (!data.Confirmed || data.TargetAccountId == Guid.Empty)
            throw new ConflictException("customer_advance_correction_confirmation_required", "حدد حساب العربونات الجديد وأكد إعادة التصنيف صراحةً.");
        var entity = await settings.GetForUpdateAsync(AccountingSettings.SingletonId, ct)
            ?? throw new ConflictException("settings_missing", "احفظ الإعدادات الأساسية أولاً.");
        if (string.IsNullOrWhiteSpace(data.RowVersion))
            throw new ConcurrencyException("أعد تحميل إعدادات المحاسبة قبل التصحيح.");
        byte[] version;
        try { version = Convert.FromBase64String(data.RowVersion); }
        catch (FormatException ex) { throw new ConcurrencyException("إصدار إعدادات المحاسبة غير صالح.", ex); }
        if (!entity.RowVersion.SequenceEqual(version))
            throw new ConcurrencyException("تغيرت إعدادات المحاسبة؛ أعد تحميلها قبل التصحيح.");

        var target = await accounts.GetByIdAsync(data.TargetAccountId, ct)
            ?? throw new NotFoundException(nameof(Account), data.TargetAccountId);
        AccountingRoleAccountPolicy.Validate("CustomerAdvances", target);
        AccountingRoleAccountPolicy.ValidateSeparation("CustomerAdvances", target.Id,
            role => AccountingRoleAccountPolicy.AccountId(entity, role));
        await mappingGuard.EnsureIndependentAsync("CustomerAdvances", target.Id, ct);

        // Prepare the one relevant inherited projection before creating any journal.
        var active = (await profiles.ListAsync(new Specification<PostingProfile>().Tracking(), ct))
            .Where(p => p.IsActive && AccountingRoleAccountPolicy.Roles(p.Module, p.DocumentType).Contains("CustomerAdvances"))
            .ToArray();
        // Correction refuses non-matching, partly applied and settlement-account histories.
        // MediatR's command transaction rolls back journals, settings and profiles together on any failure.
        await correction.CorrectOpenAdvancesAsync(target.Id, true, ct);
        entity.SetPostingAccounts(entity.SalesRevenueAccountId, entity.TaxPayableAccountId, target.Id,
            entity.CogsAccountId, entity.OpeningOffsetAccountId, entity.ProductionDamageExpenseAccountId);
        await correction.ValidateConfiguredAccountAsync(entity, target.Id, ct);
        settings.Update(entity);
        foreach (var profile in active)
        {
            var desired = await AccountingRoleAccountPolicy.ResolveAsync(entity, profile.Module, profile.DocumentType,
                true, accounts, ct, mappingGuard);
            await AccountingRoleAccountPolicy.SynchronizeAsync(profile, desired, profileLines, ct);
        }
    }
}
