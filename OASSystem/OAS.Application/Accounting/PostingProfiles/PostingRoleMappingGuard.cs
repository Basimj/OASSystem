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
        var issue = await CheckIndependentAsync(role, accountId, ct);
        if (issue is not null) throw new ConflictException(issue.Value.Code, issue.Value.Message);
    }

    public async Task<(string Code, string Message)?> CheckIndependentAsync(string role, Guid accountId, CancellationToken ct)
    {
        if (await cash.CountAsync(new Specification<CashAccount>().Where(x => x.AccountId == accountId), ct) > 0 ||
            await banks.CountAsync(new Specification<BankAccount>().Where(x => x.AccountId == accountId), ct) > 0 ||
            await customers.CountAsync(new Specification<Customer>().Where(x => x.AccountId == accountId), ct) > 0 ||
            await suppliers.CountAsync(new Specification<Supplier>().Where(x => x.AccountId == accountId), ct) > 0 ||
            await employees.CountAsync(new Specification<EmployeeAccount>().Where(x => x.AccountId == accountId), ct) > 0)
            return ("posting_role_linked_account", $"حساب {AccountingRoleAccountPolicy.Label(role)} مرتبط بصندوق أو بنك أو ذمة طرف. اختر حسابًا محاسبيًا عامًا مستقلًا.");
        return null;
    }

    public async Task EnsureConfiguredAsync(string role, Guid accountId, CancellationToken ct)
    {
        var issue = await CheckConfiguredAsync(role, accountId, ct);
        if (issue is not null) throw new ConflictException(issue.Value.Code, issue.Value.Message);
    }

    public async Task<(string Code, string Message)?> CheckConfiguredAsync(string role, Guid accountId, CancellationToken ct)
    {
        var config = await settings.GetByIdAsync(AccountingSettings.SingletonId, ct);
        if (config is null)
            return ("accounting_settings_required", "احفظ إعدادات المحاسبة أولًا.");
        if (AccountingRoleAccountPolicy.AccountId(config, role) != accountId)
            return ("posting_role_settings_mismatch", $"حساب {AccountingRoleAccountPolicy.Label(role)} في ملف الترحيل لا يطابق الإعدادات. احفظ حسابات الترحيل الافتراضية وراجع الملف قبل الترحيل.");
        var separation = AccountingRoleAccountPolicy.CheckSeparation(role, accountId, other => AccountingRoleAccountPolicy.AccountId(config, other));
        if (separation is not null) return separation;
        return await CheckIndependentAsync(role, accountId, ct);
    }
}
