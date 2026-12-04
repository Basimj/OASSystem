using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Common.Exceptions;
using OAS.Contracts.Accounting.PostingProfiles;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;

namespace OAS.Application.Accounting.PostingProfiles;

public static class AccountingRoleAccountPolicy
{
    public static IReadOnlyList<string> Roles(string module, string documentType) =>
        (module.Trim().ToLowerInvariant(), documentType.Trim().ToLowerInvariant()) switch
        {
            ("sales", "salesinvoice") => ["SalesRevenue", "TaxPayable", "Inventory", "COGS"],
            ("purchasing", "purchasereceipt") => ["Inventory", "GoodsReceivedNotInvoiced"],
            ("purchasing", "purchaseinvoice") => ["GoodsReceivedNotInvoiced", "PurchaseTax", "PurchasePriceVariance"],
            ("accounting", "customeradvanceapplication") => ["CustomerAdvances"],
            ("inventory", "inventoryopening") => ["Inventory", "OpeningOffset"],
            ("optical", "opticalbreakage") => ["ProductionDamageExpense", "Inventory"],
            _ => []
        };

    public static Guid? AccountId(AccountingSettings settings, string role) => role.ToUpperInvariant() switch
    {
        "SALESREVENUE" => settings.SalesRevenueAccountId,
        "TAXPAYABLE" => settings.TaxPayableAccountId,
        "CUSTOMERADVANCES" => settings.CustomerAdvancesAccountId,
        "INVENTORY" => settings.InventoryAccountId,
        "COGS" => settings.CogsAccountId,
        "GOODSRECEIVEDNOTINVOICED" => settings.GrniAccountId,
        "PURCHASETAX" => settings.PurchaseTaxAccountId,
        "PURCHASEPRICEVARIANCE" => settings.PurchasePriceVarianceAccountId,
        "OPENINGOFFSET" => settings.OpeningOffsetAccountId,
        "PRODUCTIONDAMAGEEXPENSE" => settings.ProductionDamageExpenseAccountId,
        _ => null
    };

    public static string Label(string role) => role.ToUpperInvariant() switch
    {
        "CUSTOMERADVANCES" => "دفعات العملاء المقدمة",
        "TAXPAYABLE" => "ضرائب المبيعات المستحقة",
        "GOODSRECEIVEDNOTINVOICED" => "بضاعة مستلمة غير مفوترة (GRNI)",
        "INVENTORY" => "المخزون",
        "PURCHASETAX" => "ضريبة المشتريات",
        "SALESREVENUE" => "إيرادات المبيعات",
        "COGS" => "تكلفة المبيعات",
        "PURCHASEPRICEVARIANCE" => "فروقات أسعار المشتريات",
        "OPENINGOFFSET" => "مقابل الأرصدة الافتتاحية",
        "PRODUCTIONDAMAGEEXPENSE" => "مصروف التلف والكسر",
        "EXCHANGEGAIN" => "أرباح فروقات العملات",
        "EXCHANGELOSS" => "خسائر فروقات العملات",
        "RETAINEDEARNINGS" => "الأرباح المحتجزة",
        _ => role
    };

    // These roles require separate ledger balances even when classification and nature are identical.
    // Do not prohibit deliberate sharing of ordinary expense accounts.
    public static void ValidateSeparation(string role, Guid accountId, Func<string, Guid?> lookup)
    {
        var issue = CheckSeparation(role, accountId, lookup);
        if (issue is not null) throw new ConflictException(issue.Value.Code, issue.Value.Message);
    }

    public static (string Code, string Message)? CheckSeparation(string role, Guid accountId, Func<string, Guid?> lookup)
    {
        string[] group = role.ToUpperInvariant() switch
        {
            "CUSTOMERADVANCES" or "TAXPAYABLE" or "GOODSRECEIVEDNOTINVOICED" => ["CustomerAdvances", "TaxPayable", "GoodsReceivedNotInvoiced"],
            "INVENTORY" or "PURCHASETAX" => ["Inventory", "PurchaseTax"],
            _ => []
        };
        foreach (var other in group)
            if (!string.Equals(role, other, StringComparison.OrdinalIgnoreCase) && lookup(other) == accountId)
                return ("posting_roles_must_be_distinct", $"لا يجوز استخدام الحساب نفسه لكل من {Label(role)} و{Label(other)}. حدد حسابًا مستقلًا لكل دور.");
        return null;
    }

    public static void Validate(string role, Account account)
    {
        var issue = Check(role, account);
        if (issue is not null) throw new ConflictException(issue.Value.Code, issue.Value.Message);
    }

    public static (string Code, string Message)? Check(string role, Account account)
    {
        var expected = role.ToUpperInvariant() switch
        {
            "SALESREVENUE" or "EXCHANGEGAIN" => (AccountClass.Revenue, NormalBalance.Credit),
            "TAXPAYABLE" or "CUSTOMERADVANCES" or "GOODSRECEIVEDNOTINVOICED" => (AccountClass.Liability, NormalBalance.Credit),
            "INVENTORY" or "PURCHASETAX" => (AccountClass.Asset, NormalBalance.Debit),
            "COGS" or "PURCHASEPRICEVARIANCE" or "PRODUCTIONDAMAGEEXPENSE" or "EXCHANGELOSS" => (AccountClass.Expense, NormalBalance.Debit),
            "OPENINGOFFSET" => (AccountClass.Equity, NormalBalance.Credit),
            _ => (account.AccountClass, account.NormalBalance)
        };
        if (!account.CanReceivePosting() || account.AccountType != AccountType.Posting || account.IsControlAccount ||
            account.AccountClass != expected.Item1 || account.NormalBalance != expected.Item2)
        {
            var label = Label(role);
            return ("posting_role_account_invalid", $"الحساب {account.Code} غير مؤهل للدور المحاسبي {label}؛ راجع التصنيف والطبيعة وقابلية الترحيل.");
        }
        return null;
    }

    public static async Task<IReadOnlyList<CreatePostingProfileLineRequest>> ResolveAsync(
        AccountingSettings? settings, string module, string documentType, bool requireComplete,
        IReadRepository<Account, Guid> accounts, CancellationToken ct, PostingRoleMappingGuard? mappingGuard = null)
    {
        var roles = Roles(module, documentType);
        if (roles.Count == 0)
            throw new ConflictException("posting_profile_scope_unsupported", "نوع المستند غير مدعوم في ملفات الترحيل.");
        var required = PostingProfileRoleRequirements.Required(module, documentType);
        var result = new List<CreatePostingProfileLineRequest>();
        foreach (var role in roles)
        {
            var id = settings is null ? null : AccountId(settings, role);
            var isRequired = required.Contains(role, StringComparer.OrdinalIgnoreCase);
            if (!id.HasValue)
            {
                if (requireComplete && isRequired)
                    throw new ConflictException("posting_profile_required_roles_missing", $"حدد الحساب للدور {role} في إعدادات المحاسبة أولاً.");
                continue;
            }
            var account = await accounts.GetByIdAsync(id.Value, ct) ?? throw new NotFoundException(nameof(Account), id.Value);
            Validate(role, account);
            ValidateSeparation(role, id.Value, other => AccountId(settings!, other));
            if (mappingGuard is not null) await mappingGuard.EnsureIndependentAsync(role, id.Value, ct);
            result.Add(new CreatePostingProfileLineRequest(role, id.Value, isRequired));
        }
        return result;
    }

    public static void RejectOverrides(IReadOnlyList<CreatePostingProfileLineRequest>? supplied, IReadOnlyList<CreatePostingProfileLineRequest> inherited)
    {
        if (supplied is null || supplied.Count == 0) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in supplied)
        {
            if (!seen.Add(line.AccountRole.Trim()) || !inherited.Any(x =>
                string.Equals(x.AccountRole, line.AccountRole.Trim(), StringComparison.OrdinalIgnoreCase) && x.AccountId == line.AccountId))
                throw new ConflictException("posting_roles_owned_by_settings", "حسابات ملفات الترحيل موروثة من إعدادات المحاسبة؛ لا يمكن استبدالها بحسابات أخرى.");
        }
    }

    // A row-version write serializes settings edits with profile mutations. No journal is modified.
    public static async Task<AccountingSettings?> LockSettingsAsync(IRepository<AccountingSettings, Guid> settings, CancellationToken ct)
    {
        var entity = await settings.GetForUpdateAsync(AccountingSettings.SingletonId, ct);
        if (entity is not null) settings.Update(entity);
        return entity;
    }

    public static async Task SynchronizeAsync(PostingProfile profile, IReadOnlyList<CreatePostingProfileLineRequest> desired,
        IRepository<PostingProfileLine, Guid> lines, CancellationToken ct)
    {
        var existing = await lines.ListAsync(new Specification<PostingProfileLine>()
            .Where(x => x.PostingProfileId == profile.Id).Tracking(), ct);
        var retained = new HashSet<Guid>();
        foreach (var rule in desired)
        {
            var line = existing.FirstOrDefault(x => string.Equals(x.AccountRole, rule.AccountRole, StringComparison.OrdinalIgnoreCase));
            if (line is null)
                await lines.AddAsync(PostingProfileLine.Create(Guid.NewGuid(), profile.Id, rule.AccountRole, rule.AccountId, rule.IsRequired), ct);
            else
            {
                retained.Add(line.Id);
                if (line.AccountRole != rule.AccountRole || line.AccountId != rule.AccountId || line.IsRequired != rule.IsRequired)
                {
                    line.Update(rule.AccountRole, rule.AccountId, rule.IsRequired);
                    lines.Update(line);
                }
            }
        }
        var knownRoles = Roles(profile.Module, profile.DocumentType);
        var removed = existing.Where(x => knownRoles.Contains(x.AccountRole, StringComparer.OrdinalIgnoreCase) && !retained.Contains(x.Id)).ToArray();
        if (removed.Length > 0) lines.DeleteRange(removed);
    }
}
