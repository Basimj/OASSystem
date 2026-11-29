using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Accounting.Entities;

namespace OAS.Application.Accounting.PostingProfiles;

/// <summary>Default posting accounts must not also be operational or party ledgers, including legacy links.</summary>
public sealed class PostingRoleMappingGuard(
    IReadRepository<AccountingSettings, Guid> settings,
    IReadRepository<CashAccount, Guid> cash,
    IReadRepository<BankAccount, Guid> banks,
    IReadRepository<Customer, Guid> customers,
    IReadRepository<Supplier, Guid> suppliers,
    IReadRepository<EmployeeAccount, Guid> employees)
{
    public async Task EnsureIndependentAsync(string role, Guid accountId, CancellationToken ct)
    {
        if (await cash.CountAsync(new Specification<CashAccount>().Where(x => x.AccountId == accountId), ct) > 0 ||
            await banks.CountAsync(new Specification<BankAccount>().Where(x => x.AccountId == accountId), ct) > 0 ||
            await customers.CountAsync(new Specification<Customer>().Where(x => x.AccountId == accountId), ct) > 0 ||
            await suppliers.CountAsync(new Specification<Supplier>().Where(x => x.AccountId == accountId), ct) > 0 ||
            await employees.CountAsync(new Specification<EmployeeAccount>().Where(x => x.AccountId == accountId), ct) > 0)
            throw new ConflictException("posting_role_linked_account", $"حساب {AccountingRoleAccountPolicy.Label(role)} مرتبط بصندوق أو بنك أو ذمة طرف. اختر حسابًا محاسبيًا عامًا مستقلًا.");
    }

    public async Task EnsureConfiguredAsync(string role, Guid accountId, CancellationToken ct)
    {
        var config = await settings.GetByIdAsync(AccountingSettings.SingletonId, ct)
            ?? throw new ConflictException("accounting_settings_required", "احفظ إعدادات المحاسبة أولًا.");
        if (AccountingRoleAccountPolicy.AccountId(config, role) != accountId)
            throw new ConflictException("posting_role_settings_mismatch", $"حساب {AccountingRoleAccountPolicy.Label(role)} في ملف الترحيل لا يطابق الإعدادات. احفظ حسابات الترحيل الافتراضية وراجع الملف قبل الترحيل.");
        AccountingRoleAccountPolicy.ValidateSeparation(role, accountId, other => AccountingRoleAccountPolicy.AccountId(config, other));
        await EnsureIndependentAsync(role, accountId, ct);
    }
}
