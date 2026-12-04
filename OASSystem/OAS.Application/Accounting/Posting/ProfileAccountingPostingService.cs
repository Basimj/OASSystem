using OAS.Application.Abstractions.Numbering;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Accounting.Abstractions;
using OAS.Application.Accounting.PostingProfiles;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;

namespace OAS.Application.Accounting.Posting;

public sealed class ProfileAccountingPostingService(
    IRepository<JournalEntry, Guid> journals,
    IReadRepository<FiscalPeriod, Guid> fiscalPeriods,
    IRepository<PostingProfile, Guid> profiles,
    IRepository<PostingProfileLine, Guid> profileLines,
    IReadRepository<Account, Guid> accounts,
    IReadRepository<Supplier, Guid> suppliers,
    IReadRepository<AccountingSettings, Guid> settings,
    IReadRepository<Currency, Guid> currencies,
    ISequenceNumberGenerator sequences,
    PostingRoleMappingGuard mappingGuard) : IProfileAccountingPostingService
{
    // Read-only preflight. Expected configuration errors are values, not exceptions.
    public async Task<(string Code, string Message)?> CheckOpticalPostingAsync(DateOnly postingDate, CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        var periods = await fiscalPeriods.ListAsync(new Specification<FiscalPeriod>()
            .Where(x => x.StartDate <= postingDate && x.EndDate >= postingDate).ApplyPaging(0, 2), ct);
        if (periods.Count == 0) return ("fiscal_period_not_found", "لا توجد فترة مالية تغطي تاريخ الترحيل.");
        if (periods.Count > 1) return ("fiscal_period_overlap", "يوجد أكثر من فترة مالية تغطي تاريخ الترحيل.");
        if (!periods[0].CanPostAccounting()) return ("fiscal_period_closed", "الفترة المالية مغلقة.");
        if (periods[0].InventoryLocked) return ("optical_inventory_period_locked", "الفترة المخزنية مغلقة.");
        var config = await settings.GetByIdAsync(AccountingSettings.SingletonId, ct);
        if (config is null) return ("accounting_settings_required", "يجب إعداد المحاسبة وتحديد العملة الأساسية أولًا.");
        if (await currencies.GetByIdAsync(config.BaseCurrencyId, ct) is null)
            return ("base_currency_missing", "العملة الأساسية المحددة في إعدادات المحاسبة غير موجودة.");

        var matches = await profiles.ListAsync(new Specification<PostingProfile>()
            .Where(x => x.IsActive && x.Module == "Optical" && x.DocumentType == "OpticalBreakage").ApplyPaging(0, 2), ct);
        if (matches.Count != 1)
            return ("accounting_posting_profile_invalid", matches.Count == 0
                ? "إعداد ترحيل تلف/كسر المعمل غير مكتمل. حدد حساب المخزون ومصروف التلف في إعدادات المحاسبة وفعّل ملف ترحيل المعمل."
                : "يجب وجود ملف ترحيل فعال واحد فقط لتلف وكسر المعمل.");
        var configured = await profileLines.ListAsync(new Specification<PostingProfileLine>()
            .Where(x => x.PostingProfileId == matches[0].Id), ct);
        foreach (var role in AccountingRoleAccountPolicy.Roles("Optical", "OpticalBreakage"))
        {
            var found = configured.Where(x => string.Equals(x.AccountRole, role, StringComparison.OrdinalIgnoreCase)).ToArray();
            var label = AccountingRoleAccountPolicy.Label(role);
            if (found.Length != 1) return ("accounting_posting_role_invalid", $"يجب تعريف حساب واحد فقط للدور {label} في ملف ترحيل المعمل.");
            var account = await accounts.GetByIdAsync(found[0].AccountId, ct);
            if (account is null || !account.CanReceivePosting())
                return ("accounting_account_not_postable", $"حساب {label} غير موجود أو غير صالح للترحيل.");
            var issue = AccountingRoleAccountPolicy.Check(role, account);
            if (issue is not null) return issue;
            issue = await mappingGuard.CheckConfiguredAsync(role, account.Id, ct);
            if (issue is not null) return issue;
        }
        return null;
    }

    public async Task ValidatePostingPeriodAsync(DateOnly postingDate, CancellationToken cancellationToken = default)
        => _ = await ResolvePeriodAsync(postingDate, cancellationToken);

    public async Task ValidateSupplierSubledgerAsync(Guid supplierId, CancellationToken cancellationToken = default)
        => _ = await ResolveSupplierAccountAsync(supplierId, cancellationToken);

    public async Task<Guid> PostAsync(ProfileAccountingPostingRequest request, Guid postedBy, DateTime postedAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SourceDocumentId == Guid.Empty) throw new ArgumentException("Source document id is required.", nameof(request));
        if (request.Lines.Count == 0) throw new ConflictException("accounting_posting_lines_required", "لا توجد أسطر محاسبية للترحيل.");

        var existingSpec = new Specification<JournalEntry>()
            .Where(x => x.SourceModule == request.Module && x.SourceDocumentType == request.SourceDocumentType && x.SourceDocumentId == request.SourceDocumentId)
            .ApplyPaging(0, 2);
        var existing = await journals.ListAsync(existingSpec, cancellationToken);
        if (existing.Count > 0) return existing[0].Id;

        var period = await ResolvePeriodAsync(request.PostingDate, cancellationToken);
        var accountingSettings = await settings.GetByIdAsync(AccountingSettings.SingletonId, cancellationToken)
            ?? throw new ConflictException("accounting_settings_required", "يجب إعداد المحاسبة وتحديد العملة الأساسية أولًا.");
        var baseCurrency = await currencies.GetByIdAsync(accountingSettings.BaseCurrencyId, cancellationToken)
            ?? throw new ConflictException("base_currency_missing", "العملة الأساسية المحددة في إعدادات المحاسبة غير موجودة.");

        Currency? transactionCurrency = null;
        if (request.TransactionCurrencyId.HasValue)
        {
            transactionCurrency = await currencies.GetByIdAsync(request.TransactionCurrencyId.Value, cancellationToken)
                ?? throw new ConflictException("accounting_transaction_currency_missing", "عملة المستند غير موجودة.");
            if (!transactionCurrency.IsActive) throw new ConflictException("accounting_transaction_currency_inactive", "عملة المستند غير فعالة.");
            if (request.ExchangeRate <= 0m) throw new ConflictException("accounting_exchange_rate_invalid", "سعر الصرف يجب أن يكون أكبر من صفر.");
        }

        // AP-10: validate every supplier and profile role before creating a journal
        // number or staging any posting. Posting must never create/enable profiles.
        if (string.Equals(request.Module, "Purchasing", StringComparison.OrdinalIgnoreCase) &&
            request.Lines.Where(x => x.SupplierId.HasValue)
                .Select(x => x.SupplierId!.Value).Distinct().Take(2).Count() > 1)
            throw new ConflictException("purchasing_supplier_mixed", "لا يجوز ترحيل موردين مختلفين في مستند مشتريات واحد.");

        if (!request.Lines.Any(x => x.DebitBase != 0m || x.CreditBase != 0m))
            throw new ConflictException("accounting_posting_lines_empty", "لا يوجد أي مبلغ فعلي للترحيل.");
        var profileCache = new Dictionary<string, IReadOnlyList<PostingProfileLine>>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in request.Lines)
        {
            if (source.DebitBase < 0m || source.CreditBase < 0m ||
                (source.DebitBase > 0m && source.CreditBase > 0m))
                throw new ConflictException("accounting_posting_line_invalid", "سطر الترحيل المحاسبي غير صالح.");
            if (source.DebitBase == 0m && source.CreditBase == 0m) continue;
            if (source.UseSupplierSubledger)
                _ = await ResolveSupplierAccountAsync(source.SupplierId
                    ?? throw new ConflictException("accounting_supplier_required", "معرف المورد مطلوب للترحيل."), cancellationToken);
            else
                _ = await ResolveRoleAccountAsync(request.Module, source.ProfileDocumentType,
                    source.AccountRole, profileCache, cancellationToken);
        }

        var sequence = await sequences.NextAsync($"JournalEntry-{request.PostingDate.Year}", cancellationToken);
        var journal = JournalEntry.Create(Guid.NewGuid(), $"JV-{request.PostingDate.Year:0000}-{sequence:000000}", JournalType.Automatic,
            request.PostingDate, request.DocumentDate, period.Id, request.Description, request.Module,
            request.SourceDocumentType, request.SourceDocumentId, JournalEntryStatus.Draft);
        journal.SetBaseCurrencySnapshot(baseCurrency.Id, baseCurrency.Code, baseCurrency.DecimalPlaces);

        var lineNumber = 1;
        foreach (var source in request.Lines)
        {
            if (source.DebitBase < 0m || source.CreditBase < 0m || (source.DebitBase > 0m && source.CreditBase > 0m))
                throw new ConflictException("accounting_posting_line_invalid", "سطر الترحيل المحاسبي غير صالح.");
            if (source.DebitBase == 0m && source.CreditBase == 0m) continue;

            var accountId = source.UseSupplierSubledger
                ? (await ResolveSupplierAccountAsync(source.SupplierId ?? throw new ConflictException("accounting_supplier_required", "المورد مطلوب لحل حساب المورد."), cancellationToken)).Account.Id
                : await ResolveRoleAccountAsync(request.Module, source.ProfileDocumentType, source.AccountRole, profileCache, cancellationToken);

            var currency = source.UseTransactionCurrency
                ? transactionCurrency ?? throw new ConflictException("accounting_transaction_currency_required", "عملة المستند مطلوبة لهذا السطر.")
                : baseCurrency;
            var rate = source.UseTransactionCurrency ? request.ExchangeRate : 1m;
            var txDebit = source.UseTransactionCurrency && source.DebitBase > 0m ? Math.Round(source.DebitBase / rate, currency.DecimalPlaces) : source.DebitBase;
            var txCredit = source.UseTransactionCurrency && source.CreditBase > 0m ? Math.Round(source.CreditBase / rate, currency.DecimalPlaces) : source.CreditBase;

            journal.AddLine(JournalEntryLine.CreateMultiCurrency(
                Guid.NewGuid(), journal.Id, lineNumber++, accountId,
                source.DebitBase, source.CreditBase,
                currency.Id, currency.Code, currency.DecimalPlaces,
                txDebit, txCredit, rate, request.PostingDate, ExchangeRateType.Accounting, ExchangeRateSource.System,
                source.Description, null, source.SupplierId, null, null, null,
                source.ProductVariantId, source.WarehouseId, source.SourceLineId));
        }

        if (!journal.IsBalanced())
            throw new ConflictException("accounting_journal_unbalanced", "تعذر الترحيل لأن القيد المحاسبي غير متوازن.");

        journal.SetPendingApproval();
        journal.Approve(postedBy, postedAtUtc);
        journal.Post(postedBy, postedAtUtc);
        await journals.AddAsync(journal, cancellationToken);
        return journal.Id;
    }

    private async Task<FiscalPeriod> ResolvePeriodAsync(DateOnly postingDate, CancellationToken ct)
    {
        var spec = new Specification<FiscalPeriod>()
            .Where(x => x.StartDate <= postingDate && x.EndDate >= postingDate)
            .ApplyPaging(0, 2);
        var periods = await fiscalPeriods.ListAsync(spec, ct);
        if (periods.Count == 0) throw new ConflictException("fiscal_period_not_found", "لا توجد فترة مالية تغطي تاريخ الترحيل.");
        if (periods.Count > 1) throw new ConflictException("fiscal_period_overlap", "يوجد أكثر من فترة مالية تغطي تاريخ الترحيل.");
        if (!periods[0].CanPostAccounting()) throw new ConflictException("fiscal_period_closed", "الفترة المالية مغلقة.");
        return periods[0];
    }

    private async Task<Guid> ResolveRoleAccountAsync(string module, string documentType, string? role,
        Dictionary<string, IReadOnlyList<PostingProfileLine>> cache, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(role)) throw new ConflictException("accounting_posting_role_required", "دور الحساب مطلوب لسطر الترحيل.");
        var key = $"{module}|{documentType}";
        if (!cache.TryGetValue(key, out var configured))
        {
            var profileSpec = new Specification<PostingProfile>()
                .Where(x => x.IsActive && x.Module == module && x.DocumentType == documentType)
                .ApplyPaging(0, 2);
            var matches = await profiles.ListAsync(profileSpec, ct);

            if (matches.Count != 1)
            {
                var message = matches.Count == 0 && string.Equals(module, "Purchasing", StringComparison.OrdinalIgnoreCase)
                    ? $"ملف الترحيل '{documentType}' غير مهيأ أو غير نشط. افتح ملفات الترحيل الآلي، واضبط الأدوار ثم فعّل الملف قبل الترحيل."
                    : matches.Count == 0 && string.Equals(module, "Optical", StringComparison.OrdinalIgnoreCase)
                        ? "إعداد ترحيل تلف/كسر المعمل غير مكتمل. حدد حساب المخزون ومصروف التلف في إعدادات المحاسبة وفعّل ملف ترحيل المعمل."
                        : $"يجب وجود Posting Profile فعال واحد للموديول '{module}' والمستند '{documentType}'.";

                throw new ConflictException("accounting_posting_profile_invalid", message);
            }

            var lineSpec = new Specification<PostingProfileLine>().Where(x => x.PostingProfileId == matches[0].Id);
            configured = await profileLines.ListAsync(lineSpec, ct);
            cache[key] = configured;
        }

        var roleMatches = configured.Where(x => string.Equals(x.AccountRole, role, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (roleMatches.Length != 1)
            throw new ConflictException("accounting_posting_role_invalid", $"يجب تعريف حساب واحد فقط للدور '{role}'.");
        var account = await EnsurePostingAccountAsync(roleMatches[0].AccountId, ct);
        AccountingRoleAccountPolicy.Validate(role, account);
        await mappingGuard.EnsureConfiguredAsync(role, account.Id, ct);
        if (string.Equals(module, "Purchasing", StringComparison.OrdinalIgnoreCase))
        {
            var problem = PurchasingPostingAccountRolePolicy.Validate(role, account);
            if (problem is not null)
                throw new ConflictException(problem.Value.Code, problem.Value.Message);
        }
        if (string.Equals(module, "Inventory", StringComparison.OrdinalIgnoreCase) && documentType == "InventoryOpening")
        {
            var config = await settings.GetByIdAsync(AccountingSettings.SingletonId, ct);
            if (account.AccountType == AccountType.Subledger ||
                (role == "Inventory" && (account.AccountClass != AccountClass.Asset || account.Id != config?.InventoryAccountId)) ||
                (role == "OpeningOffset" && account.AccountClass != AccountClass.Equity))
                throw new ConflictException("opening_accounts_invalid", "حسابات ترحيل الرصيد الافتتاحي غير صالحة.");
        }
        return account.Id;
    }


    private async Task<(Supplier Supplier, Account Account)> ResolveSupplierAccountAsync(Guid supplierId, CancellationToken ct)
    {
        var supplier = await suppliers.GetByIdAsync(supplierId, ct) ?? throw new NotFoundException(nameof(Supplier), supplierId);
        if (!supplier.IsActive) throw new ConflictException("accounting_supplier_inactive", "المورد غير فعال.");
        if (supplier.AccountId == Guid.Empty) throw new ConflictException("accounting_supplier_account_missing", "لا يوجد حساب محاسبي صالح للمورد.");
        var account = await EnsurePostingAccountAsync(supplier.AccountId, ct);
        var parent = account.ParentAccountId.HasValue
            ? await accounts.GetByIdAsync(account.ParentAccountId.Value, ct)
            : null;
        var problem = SupplierSubledgerPostingPolicy.Validate(account, parent);
        if (problem is not null)
            throw new ConflictException(problem.Value.Code, problem.Value.Message);
        return (supplier, account);
    }

    private async Task<Account> EnsurePostingAccountAsync(Guid accountId, CancellationToken ct)
    {
        var account = await accounts.GetByIdAsync(accountId, ct) ?? throw new NotFoundException(nameof(Account), accountId);
        if (!account.CanReceivePosting()) throw new ConflictException("accounting_account_not_postable", $"الحساب '{account.Code}' غير صالح للترحيل.");
        return account;
    }
}
