using OAS.Application.Accounting.Authorization;
using OAS.Application.Accounting.CashAccounts;
using OAS.Application.Accounting.Accounts.Commands.CreateAccount;
using OAS.Contracts.Accounting.Accounts;
using OAS.Application.Accounting.CostCenters.Commands.CreateCostCenter;
using OAS.Contracts.Accounting.CostCenters;
using OAS.Application.Accounting.CashAccounts.Commands.CreateCashAccount;
using OAS.Contracts.Accounting.CashAccounts;
using OAS.Application.Accounting.BankAccounts.Commands.CreateBankAccount;
using OAS.Contracts.Accounting.BankAccounts;
using OAS.Application.Accounting.PostingProfiles.Commands.CreatePostingProfile;
using OAS.Application.Accounting.PostingProfiles;
using OAS.Contracts.Accounting.PostingProfiles;
using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Security;
using OAS.Application.Common.Exceptions;
using OAS.Application.Spreadsheets;
using OAS.Application.Accounting.Expenses.ExpenseTypes.Commands.CreateExpenseType;
using OAS.Application.Accounting.Journals.Commands.CreateJournalEntry;
using OAS.Application.Accounting.Customers.Commands.CreateCustomer;
using OAS.Application.Accounting.Currencies.Commands.CreateCurrency;
using OAS.Contracts.Accounting.Currencies;
using OAS.Application.Accounting.ExchangeRates.Commands.CreateExchangeRate;
using OAS.Contracts.Accounting.ExchangeRates;
using OAS.Application.Accounting.Suppliers.Commands.CreateSupplier;
using OAS.Contracts.Accounting.Expenses;
using OAS.Contracts.Accounting.Journals;
using OAS.Contracts.Accounting.Customers;
using OAS.Contracts.Accounting.Suppliers;
using OAS.Contracts.Accounting.Enums;
using OAS.Contracts.Spreadsheets;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Common.Entities;
namespace OAS.Application.Accounting.Spreadsheets;
public sealed partial class AccountingSpreadsheetService(
    ISpreadsheetWorkbook workbook, IServiceProvider services, ISender sender,
    IUnitOfWork unitOfWork, IPermissionChecker permissions)
{
    private async Task Authorize(string section, string action, CancellationToken ct)
    {
        if (!AccountingSpreadsheetDefinitions.ExportSections.Contains(section))
            throw new NotFoundException("spreadsheet", section);

        var permission = section switch
        {
            "currencies" => action == "view"
                ? AccountingPermissions.Currencies.View
                : AccountingPermissions.Currencies.Manage,
            "exchange-rates" => action == "view"
                ? AccountingPermissions.ExchangeRates.View
                : AccountingPermissions.ExchangeRates.Manage,
            _ => $"accounting.{section.Replace('-', '_')}.{action}"
        };

        if (!await permissions.HasPermissionAsync(permission, ct))
            throw new ForbiddenException();
    }
    public async Task<byte[]> TemplateAsync(string section, CancellationToken ct)
    {
        await Authorize(section,"create",ct);
        return workbook.Write(AccountingSpreadsheetDefinitions.Get(section).Select(x=>new SpreadsheetTable(x,[])).ToArray(),true);
    }
    private Task<IReadOnlyList<T>> List<T>(CancellationToken ct) where T:Entity<Guid> => services.GetRequiredService<IReadRepository<T,Guid>>().ListAsync(cancellationToken:ct);
    private sealed class Row(SpreadsheetRow source)
    {
        public SpreadsheetRow Source { get; } = source;
        public List<string> Errors { get; } = [];
        public List<string> Warnings { get; } = [];
        public string Get(string key) => Source.Values.GetValueOrDefault(key)?.Trim() ?? "";
        public string? Optional(string key) => Get(key) is { Length: > 0 } value ? value : null;
        public bool Bool(string key,bool fallback=false)
        {
            var value=Get(key);
            if(value.Length==0) return fallback;
            return value.Trim().ToLowerInvariant() switch { "نعم" or "yes" or "true" or "1" => true, "لا" or "no" or "false" or "0" => false, _ => throw new FormatException($"{key}: قيمة منطقية غير صالحة.") };
        }
        public T Enum<T>(string key) where T:struct,Enum => System.Enum.Parse<T>(Get(key),true);
        public DateOnly Date(string key) => DateOnly.ParseExact(Get(key),"yyyy-MM-dd",CultureInfo.InvariantCulture);
        public decimal Decimal(string key) => decimal.Parse(Get(key),NumberStyles.Number,CultureInfo.InvariantCulture);
        public SpreadsheetRowResult Result() => new(Source.Sheet,Source.Number,Source.Values,Errors,Warnings);
    }
    private sealed record Prepared(IReadOnlyList<Row> Rows,IReadOnlyList<object> Commands);
    public async Task<SpreadsheetPreview> PreviewAsync(string section,byte[] bytes,CancellationToken ct)
    {
        await Authorize(section,"create",ct);
        try
        {
            var plan=await Prepare(section,bytes,ct);
            return new(plan.Rows.Select(x=>x.Result()).ToArray());
        }
        catch(RequestValidationException ex)
        {
            return FileValidationPreview(ex);
        }
        catch(Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or FormatException or InvalidOperationException or System.Xml.XmlException)
        {
            return FileValidationPreview("تعذر قراءة ملف Excel. استخدم قالب Excel الخاص بهذه الشاشة.");
        }
    }
    private static SpreadsheetPreview FileValidationPreview(RequestValidationException ex)
        => FileValidationPreview(ex.Errors.SelectMany(x=>x.Value).FirstOrDefault() ?? "ملف Excel غير صالح.");
    private static SpreadsheetPreview FileValidationPreview(string message)
        => new([new SpreadsheetRowResult("الملف",1,new Dictionary<string,string>(),[message],[])]);
    public async Task<SpreadsheetPreview> ImportAsync(string section,byte[] bytes,CancellationToken ct)
    {
        await Authorize(section,"create",ct);
        // Re-parse and validate authoritative bytes on every confirmation; never trust client preview.
        return await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            Prepared plan;
            try { plan=await Prepare(section,bytes,token); }
            catch(RequestValidationException ex) { return FileValidationPreview(ex); }
            catch(Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or FormatException or InvalidOperationException or System.Xml.XmlException)
            { return FileValidationPreview("تعذر قراءة ملف Excel. استخدم قالب Excel الخاص بهذه الشاشة."); }
            var preview=new SpreadsheetPreview(plan.Rows.Select(x=>x.Result()).ToArray());
            if(!preview.CanImport) return preview;
            var accountIds=new Dictionary<string,Guid>(StringComparer.OrdinalIgnoreCase);
            var centerIds=new Dictionary<string,Guid>(StringComparer.OrdinalIgnoreCase);
            foreach(var original in plan.Commands)
            {
                object command=original;
                if(original is CreateAccountCommand a)
                {
                    var row=plan.Rows.Single(x=>x.Get("Code")==a.Data.Code);
                    if(accountIds.TryGetValue(row.Get("ParentCode"),out var parent)) command=new CreateAccountCommand(a.Data with { ParentAccountId=parent });
                }
                if(original is CreateCostCenterCommand c)
                {
                    var row=plan.Rows.Single(x=>x.Get("Code")==c.Data.Code);
                    if(centerIds.TryGetValue(row.Get("ParentCode"),out var parent)) command=new CreateCostCenterCommand(c.Data with { ParentCostCenterId=parent });
                }
                var result=await sender.Send(command,token);
                if(result is Account account) accountIds[account.Code]=account.Id;
                if(result is CostCenter center) centerIds[center.Code]=center.Id;
            }
            return preview with { ImportedRecords=plan.Commands.Count };
        },ct);
    }
    private async Task<Prepared> Prepare(string section,byte[] bytes,CancellationToken ct)
    {
        var definitions=AccountingSpreadsheetDefinitions.Get(section);
        var rows=workbook.Read(bytes,definitions).Select(x=>new Row(x)).ToList();
        foreach(var row in rows)
        {
            var definition=definitions.Single(x=>x.Name==row.Source.Sheet);
            foreach(var column in definition.Columns)
            {
                var value=row.Get(column.Key);
                if(value.Length==0) { if(column.Required) row.Errors.Add($"{column.Header ?? column.Key}: مطلوب."); continue; }
                if(column.DataType=="bool" && value.Trim().ToLowerInvariant() is not ("نعم" or "لا" or "yes" or "no" or "true" or "false" or "1" or "0")) row.Errors.Add($"{column.Header ?? column.Key}: استخدم نعم أو لا.");
                if(column.DataType=="date" && !DateOnly.TryParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _)) row.Errors.Add($"{column.Header ?? column.Key}: التاريخ غير صالح؛ استخدم yyyy-MM-dd.");
                if(column.DataType=="decimal")
                {
                    if(!decimal.TryParse(value,NumberStyles.Number,CultureInfo.InvariantCulture,out var amount)) row.Errors.Add($"{column.Header ?? column.Key}: رقم غير صالح.");
                    else if(amount<0 || amount>999999999999999m || decimal.Round(amount,4)!=amount) row.Errors.Add($"{column.Header ?? column.Key}: استخدم مبلغاً موجباً لا يتجاوز 15 رقماً و4 منازل عشرية.");
                }
                if(column.DataType!="bool" && column.AllowedValues is not null && !column.AllowedValues.Contains(value,StringComparer.OrdinalIgnoreCase)) row.Errors.Add($"{column.Header ?? column.Key}: قيمة غير مسموحة.");
            }
        }
        var accounts=await List<Account>(ct);
        var centers=await List<CostCenter>(ct);
        var currencies=await List<Currency>(ct);
        var accountMap=accounts.ToDictionary(x=>x.Code,StringComparer.OrdinalIgnoreCase);
        var centerMap=centers.ToDictionary(x=>x.Code,StringComparer.OrdinalIgnoreCase);
        var currencyMap=currencies.ToDictionary(x=>x.Code,StringComparer.OrdinalIgnoreCase);
        var codeLabel=section switch { "accounts"=>"كود الحساب", "cost-centers"=>"كود مركز التكلفة", "cash-accounts"=>"كود الصندوق", "bank-accounts"=>"كود الحساب البنكي", "expense-types"=>"كود نوع المصروف", "posting-profiles"=>"كود ملف الترحيل",  "customers"=>"كود العميل", "suppliers"=>"كود المورد", "currencies"=>"كود العملة", _=>"الكود" };
        var headers=rows.Where(x=>x.Source.Sheet==definitions[0].Name).ToList();
        IReadOnlyList<string> existing=section switch
        {
            "accounts"=>accounts.Select(x=>x.Code).ToArray(),
            "cost-centers"=>centers.Select(x=>x.Code).ToArray(),
            "cash-accounts"=>(await List<CashAccount>(ct)).Select(x=>x.Code).ToArray(),
            "bank-accounts"=>(await List<BankAccount>(ct)).Select(x=>x.Code).ToArray(),
            "expense-types"=>(await List<ExpenseType>(ct)).Select(x=>x.Code).ToArray(),
            "posting-profiles"=>(await List<PostingProfile>(ct)).Select(x=>x.Code).ToArray(),
            "currencies"=>currencies.Select(x=>x.Code).ToArray(),
            _=>[]
        };
        if(section is not ("journals" or "customers" or "suppliers" or "cash-accounts" or "bank-accounts" or "exchange-rates"))
            foreach(var group in headers.GroupBy(x=>x.Get("Code"),StringComparer.OrdinalIgnoreCase))
                foreach(var row in group)
                {
                    if(group.Count()>1) row.Errors.Add($"الكود {group.Key} مكرر داخل الملف.");
                    if(existing.Contains(group.Key,StringComparer.OrdinalIgnoreCase)) row.Errors.Add($"{codeLabel} {group.Key} مستخدم مسبقاً.");
                }
        if(section=="customers")
        {
            var existingCustomers=await List<Customer>(ct);
            foreach(var row in headers)
            {
                if(row.Get("CustomerCode").Length>0) row.Warnings.Add("كود العميل في الملف للعرض فقط؛ سيتم توليد كود جديد عند الاستيراد.");
                if(row.Get("AccountCode").Length>0) row.Warnings.Add("كود الحساب في الملف للعرض فقط؛ سيُنشأ حساب محاسبي جديد تلقائياً.");
                var parent=row.Get("ParentAccountCode");
                if(!accountMap.TryGetValue(parent,out var parentAccount) || !parentAccount.IsActive || parentAccount.AccountClass!=OAS.Domain.Accounting.Enums.AccountClass.Asset || parentAccount.AccountType!=OAS.Domain.Accounting.Enums.AccountType.Control || !parentAccount.IsControlAccount || parentAccount.NormalBalance!=OAS.Domain.Accounting.Enums.NormalBalance.Debit)
                    row.Errors.Add($"حساب العملاء الرئيسي {parent} غير موجود أو غير مؤهل.");
            }
            ValidateOptionalUnique(headers,existingCustomers.Select(x=>x.NationalId),"NationalId","رقم الهوية");
            ValidateOptionalUnique(headers,existingCustomers.Select(x=>x.TaxNumber),"TaxNumber","الرقم الضريبي");
            ValidateOptionalUnique(headers,existingCustomers.Select(x=>x.CommercialRegistrationNo),"CommercialRegistrationNo","السجل التجاري");
        }
        if(section=="suppliers")
        {
            var existingSuppliers=await List<Supplier>(ct);
            foreach(var row in headers)
            {
                if(row.Get("SupplierCode").Length>0) row.Warnings.Add("كود المورد في الملف للعرض فقط؛ سيتم توليد كود جديد عند الاستيراد.");
                if(row.Get("AccountCode").Length>0) row.Warnings.Add("كود الحساب في الملف للعرض فقط؛ سيُنشأ حساب محاسبي جديد تلقائياً.");
                var parent=row.Get("ParentAccountCode");
                if(!accountMap.TryGetValue(parent,out var parentAccount) || !parentAccount.IsActive || parentAccount.AccountClass!=OAS.Domain.Accounting.Enums.AccountClass.Liability || parentAccount.AccountType!=OAS.Domain.Accounting.Enums.AccountType.Control || !parentAccount.IsControlAccount || parentAccount.NormalBalance!=OAS.Domain.Accounting.Enums.NormalBalance.Credit)
                    row.Errors.Add($"حساب الموردين الرئيسي {parent} غير موجود أو غير مؤهل.");
            }
            ValidateOptionalUnique(headers,existingSuppliers.Select(x=>x.NationalId),"NationalId","رقم الهوية");
            ValidateOptionalUnique(headers,existingSuppliers.Select(x=>x.TaxNumber),"TaxNumber","الرقم الضريبي");
            ValidateOptionalUnique(headers,existingSuppliers.Select(x=>x.CommercialRegistrationNo),"CommercialRegistrationNo","السجل التجاري");
        }
        if(section=="cash-accounts")
        {
            foreach(var row in headers)
                if(row.Get("Code").Length>0)
                    row.Warnings.Add("كود الصندوق في الملف للعرض فقط؛ سيتم توليد كود جديد عند الاستيراد.");
        }
        if(section=="bank-accounts")
        {
            var banks=await List<BankAccount>(ct);
            foreach(var row in headers)
                if(row.Get("Code").Length>0)
                    row.Warnings.Add("كود الحساب البنكي في الملف للعرض فقط؛ سيتم توليد كود جديد عند الاستيراد.");
            foreach(var group in headers.GroupBy(x=>x.Get("AccountNumber"),StringComparer.OrdinalIgnoreCase))
                foreach(var row in group)
                    if(group.Count()>1 || banks.Any(x=>string.Equals(x.AccountNumber,group.Key,StringComparison.OrdinalIgnoreCase))) row.Errors.Add("رقم الحساب البنكي مستخدم مسبقاً.");
        }
        if(section is "cash-accounts" or "bank-accounts")
        {
            foreach(var row in headers)
            {
                var currencyCode=row.Get("CurrencyCode");
                if(!currencyMap.TryGetValue(currencyCode,out var currency) || !currency.IsActive)
                    row.Errors.Add($"العملة {currencyCode} غير موجودة أو غير نشطة.");
            }
        }
        if(section=="currencies")
        {
            foreach(var row in headers)
            {
                var places=row.Decimal("DecimalPlaces");
                if(places<0 || places>6 || decimal.Truncate(places)!=places)
                    row.Errors.Add("المنازل العشرية يجب أن تكون عدداً صحيحاً من 0 إلى 6.");
            }
        }
        if(section=="exchange-rates")
        {
            var existingRates=await List<ExchangeRate>(ct);
            foreach(var row in headers)
            {
                var code=row.Get("CurrencyCode");
                if(!currencyMap.TryGetValue(code,out var currency) || !currency.IsActive)
                {
                    row.Errors.Add($"العملة {code} غير موجودة أو غير نشطة.");
                    continue;
                }
                if(row.Decimal("Rate")<=0) row.Errors.Add("سعر الصرف يجب أن يكون أكبر من صفر.");
                if(DateOnly.TryParseExact(row.Get("RateDate"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var rateDate)
                   && Enum.TryParse<OAS.Contracts.Accounting.Enums.ExchangeRateType>(row.Get("RateType"),true,out var rateType))
                {
                    var domainType=(OAS.Domain.Accounting.Enums.ExchangeRateType)(byte)rateType;
                    var duplicateInFile=headers.Count(x =>
                        string.Equals(x.Get("CurrencyCode"),code,StringComparison.OrdinalIgnoreCase)
                        && x.Get("RateDate")==row.Get("RateDate")
                        && string.Equals(x.Get("RateType"),row.Get("RateType"),StringComparison.OrdinalIgnoreCase))>1;
                    if(duplicateInFile || existingRates.Any(x=>x.CurrencyId==currency.Id && x.RateDate==rateDate && x.RateType==domainType))
                        row.Errors.Add("يوجد سعر صرف لنفس العملة والتاريخ ونوع السعر مسبقاً.");
                }
            }
        }
        void ValidateOptionalUnique(IEnumerable<Row> source,IEnumerable<string?> existingValues,string key,string label)
        {
            var existingSet=existingValues.Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x!.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(var group in source.Where(x=>x.Get(key).Length>0).GroupBy(x=>x.Get(key),StringComparer.OrdinalIgnoreCase))
                foreach(var row in group)
                {
                    if(group.Count()>1) row.Errors.Add($"{label} {group.Key} مكرر داخل الملف.");
                    if(existingSet.Contains(group.Key)) row.Errors.Add($"{label} {group.Key} مستخدم مسبقاً.");
                }
        }
        var levels=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        if(section is "accounts" or "cost-centers")
        {
            var parents=headers.GroupBy(x=>x.Get("Code"),StringComparer.OrdinalIgnoreCase).ToDictionary(x=>x.Key,x=>x.First(),StringComparer.OrdinalIgnoreCase);
            foreach(var row in headers)
            {
                var path=new HashSet<string>(StringComparer.OrdinalIgnoreCase) { row.Get("Code") };
                var current=row;var depth=1;
                while(current.Get("ParentCode") is { Length:>0 } parent)
                {
                    if(!path.Add(parent)) { row.Errors.Add("تسلسل الآباء يحتوي دورة أو الحساب أب لنفسه."); break; }
                    if(parents.TryGetValue(parent,out var next)) { current=next;depth++;continue; }
                    if(section=="accounts" && accountMap.TryGetValue(parent,out var a)) { depth+=a.Level;break; }
                    if(section=="cost-centers" && centerMap.ContainsKey(parent)) break;
                    row.Errors.Add($"الأب {parent} غير موجود.");break;
                }
                if(depth>255) row.Errors.Add("تجاوز الحد الأقصى لمستوى الحساب.");
                levels[row.Get("Code")]=depth;
            }
            if(section=="accounts")
            {
                var directory=accounts.ToDictionary(x=>x.Id);
                foreach(var row in headers.Where(x=>x.Errors.Count==0))
                {
                    var cls=row.Enum<AccountClass>("AccountClass");
                    var parent=row.Get("ParentCode");
                    var category=row.Optional("FinancialStatementCategory") is null ? (FinancialStatementCategory?)null : row.Enum<FinancialStatementCategory>("FinancialStatementCategory");
                    if(parent.Length==0)
                    {
                        if(category is null && cls!=AccountClass.Equity) row.Errors.Add("تصنيف القوائم المالية مطلوب للحساب المستقل.");
                        else if(category.HasValue && !OAS.Contracts.Accounting.Enums.FinancialStatementCategories.IsCompatible(cls,category.Value)) row.Errors.Add("تصنيف القوائم المالية غير متوافق مع تصنيف الحساب.");
                    }
                    else
                    {
                        if(category.HasValue) row.Errors.Add("اترك تصنيف القوائم المالية فارغاً للحساب الفرعي؛ يرث التصنيف من الأب.");
                        if(parents.TryGetValue(parent,out var parentRow) && parentRow.Errors.Count==0 && parentRow.Enum<AccountClass>("AccountClass")!=cls) row.Errors.Add("تصنيف الحساب لا يطابق الحساب الأب.");
                        if(accountMap.TryGetValue(parent,out var existingParent) && (existingParent.AccountClass!=(OAS.Domain.Accounting.Enums.AccountClass)cls || OAS.Domain.Accounting.Enums.FinancialStatementCategories.Resolve(existingParent.AccountClass,existingParent.FinancialStatementCategory,existingParent.ParentAccountId,directory) is null)) row.Errors.Add("الحساب الأب غير مصنف أو لا يطابق تصنيف الحساب.");
                    }
                }
            }
            headers=headers.OrderBy(x=>levels[x.Get("Code")]).ToList();
        }
        Guid? Resolve(Row row,string field,bool optional=false)
        {
            var code=row.Get(field);
            if(code.Length==0 && optional) return null;
            if(!accountMap.TryGetValue(code,out var account)) { row.Errors.Add($"الحساب العام {code} غير موجود ({field})."); return null; }
            return account.Id;
        }
        foreach(var row in rows)
        {
            if(section is not ("customers" or "suppliers") && row.Source.Values.ContainsKey("AccountCode")) Resolve(row,"AccountCode");
            if(row.Source.Values.ContainsKey("DefaultExpenseAccountCode")) Resolve(row,"DefaultExpenseAccountCode",true);
        }
        var commands=new List<object>();
        async Task Add(Row row,object command)
        {
            var validatorType=typeof(IValidator<>).MakeGenericType(command.GetType());
            foreach(var validator in services.GetServices(validatorType).Cast<IValidator>())
            {
                var contextType=typeof(ValidationContext<>).MakeGenericType(command.GetType());
                var validation=await validator.ValidateAsync((IValidationContext)Activator.CreateInstance(contextType,command)!,ct);
                row.Errors.AddRange(validation.Errors.Select(x=>$"{x.PropertyName}: {x.ErrorMessage}"));
            }
            commands.Add(command);
        }
        if(section=="posting-profiles")
        {
            foreach(var line in rows.Where(x=>x.Source.Sheet=="Lines"))
                if(!headers.Any(x=>string.Equals(x.Get("Code"),line.Get("ProfileCode"),StringComparison.OrdinalIgnoreCase))) line.Errors.Add("ProfileCode غير موجود في ورقة PostingProfiles.");
        }
        var periods=section=="journals"?await List<FiscalPeriod>(ct):Array.Empty<FiscalPeriod>();
        if(section=="journals")
        {
            foreach(var group in headers.GroupBy(x=>x.Get("JournalKey"),StringComparer.OrdinalIgnoreCase))
            {
                var first=group.First();
                foreach(var row in group)
                {
                    foreach(var key in new[]{"JournalType","PostingDate","DocumentDate","Description"})
                        if(row.Get(key)!=first.Get(key)) row.Errors.Add($"{key} يجب أن يتطابق لجميع أسطر JournalKey.");
                    if(accountMap.TryGetValue(row.Get("AccountCode"),out var account) && (!account.CanReceiveManualPosting() || (account.EffectiveDate.HasValue && DateOnly.TryParse(row.Get("PostingDate"),out var posting) && account.EffectiveDate.Value>posting))) row.Errors.Add("الحساب لا يسمح بالترحيل اليدوي في هذا التاريخ.");
                    if(row.Get("CostCenterCode").Length>0 && (!centerMap.TryGetValue(row.Get("CostCenterCode"),out var center) || !center.IsActive)) row.Errors.Add("مركز التكلفة غير موجود أو غير نشط.");
                    if(row.Errors.Count==0 && (row.Decimal("Debit")<0 || row.Decimal("Credit")<0 || (row.Decimal("Debit")==0)==(row.Decimal("Credit")==0))) row.Errors.Add("السطر يجب أن يحتوي مبلغاً موجباً في المدين أو الدائن فقط.");
                }
                if(group.Any(x=>x.Errors.Count>0)) continue;
                if(group.Sum(x=>x.Decimal("Debit"))!=group.Sum(x=>x.Decimal("Credit"))) { foreach(var row in group) row.Errors.Add("القيد غير متوازن: مجموع المدين لا يساوي مجموع الدائن.");continue; }
                var matching=periods.Where(x=>x.StartDate<=first.Date("PostingDate") && x.EndDate>=first.Date("PostingDate")).ToArray();
                if(matching.Length!=1 || !matching[0].CanPostAccounting() || matching[0].Status!=OAS.Domain.Accounting.Enums.FiscalPeriodStatus.Open) { foreach(var row in group) row.Errors.Add("لا توجد فترة مالية واحدة مفتوحة مناسبة لتاريخ الترحيل.");continue; }
                var lines=group.Select(x=>
                {
                    Guid? currencyId=null;
                    if(x.Optional("CurrencyCode") is { } currencyCode)
                    {
                        if(!currencyMap.TryGetValue(currencyCode,out var currency) || !currency.IsActive)
                        {
                            x.Errors.Add($"العملة {currencyCode} غير موجودة أو غير نشطة.");
                        }
                        else currencyId=currency.Id;
                    }
                    return new CreateJournalEntryLineRequest(
                        accountMap[x.Get("AccountCode")].Id,
                        x.Decimal("Debit"),
                        x.Decimal("Credit"),
                        currencyId,
                        x.Optional("ExchangeRate") is null ? null : x.Decimal("ExchangeRate"),
                        OAS.Contracts.Accounting.Enums.ExchangeRateType.Accounting,
                        x.Optional("LineDescription"),
                        null,
                        null,
                        null,
                        x.Optional("CostCenterCode") is { } code?centerMap[code].Id:null);
                }).ToArray();
                if(group.Any(x=>x.Errors.Count>0)) continue;
                await Add(first,new CreateJournalEntryCommand(new(first.Enum<JournalType>("JournalType"),first.Date("PostingDate"),first.Date("DocumentDate"),matching[0].Id,first.Get("Description"),null,null,null,lines)));
            }
        }
        else if(section=="cash-accounts")
        {
            // A supplied key groups rows in this import only. Never attach to an existing live box implicitly.
            var grouped=headers.Where(x=>x.Get("CashBoxCode").Length>0).GroupBy(x=>x.Get("CashBoxCode"),StringComparer.OrdinalIgnoreCase);
            CashAccountMovementType Movement(Row row)=>row.Optional("MovementType") is null?CashAccountMovementType.ReceiptAndPayment:row.Enum<CashAccountMovementType>("MovementType");
            string BoxName(Row row)=>row.Optional("CashBoxName")??row.Get("Name");
            foreach(var group in grouped)
            {
                var first=group.First();
                if(group.Select(x=>x.Get("CurrencyCode")).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=group.Count()||group.Any(x=>BoxName(x)!=BoxName(first)||x.Bool("RequiresOpenShift")!=first.Bool("RequiresOpenShift"))||
                   (group.Count()>1&&!group.Any(x=>x.Bool("IsActive",true))))
                    foreach(var row in group)row.Errors.Add("عملات الصندوق مكررة أو بيانات الصندوق المشترك غير متطابقة أو لا توجد عملة نشطة.");
                if(group.Any(x=>x.Errors.Count>0))continue;
                await Add(first,new CreateCashBoxCommand(new(BoxName(first),first.Bool("RequiresOpenShift"),group.Select(x=>new CashBoxCurrencyRequest(currencyMap[x.Get("CurrencyCode")].Id,Movement(x),x.Bool("IsDefault"),x.Bool("IsActive",true))).ToArray())));
            }
            foreach(var row in headers.Where(x=>x.Get("CashBoxCode").Length==0&&x.Errors.Count==0))
                await Add(row,new CreateCashAccountCommand(new(null,BoxName(row),currencyMap[row.Get("CurrencyCode")].Id,row.Bool("IsDefault"),row.Bool("IsActive",true),row.Bool("RequiresOpenShift"),Movement(row))));
        }
        else foreach(var row in headers.Where(x=>x.Errors.Count==0))
        {
            var code=row.Get("Code");var parent=row.Get("ParentCode");
            object? command=section switch
            {
                "accounts"=>new CreateAccountCommand(new(code,row.Get("NameAr"),row.Optional("NameEn"),accountMap.GetValueOrDefault(parent)?.Id,(byte)levels[code],row.Enum<AccountClass>("AccountClass"),row.Enum<AccountType>("AccountType"),row.Enum<NormalBalance>("NormalBalance"),row.Bool("IsPostingAccount",true),row.Bool("IsControlAccount"),row.Bool("AllowManualPosting",true),row.Bool("IsSystemAccount"),row.Bool("IsActive",true),row.Optional("EffectiveDate") is null?null:row.Date("EffectiveDate"),row.Optional("FinancialStatementCategory") is null?null:row.Enum<FinancialStatementCategory>("FinancialStatementCategory"))),
                "cost-centers"=>new CreateCostCenterCommand(new(code,row.Get("NameAr"),row.Optional("NameEn"),centerMap.GetValueOrDefault(parent)?.Id,row.Bool("IsActive",true))),
                "cash-accounts"=>new CreateCashAccountCommand(new(null,row.Get("Name"),currencyMap[row.Get("CurrencyCode")].Id,row.Bool("IsDefault"),row.Bool("IsActive",true))),
                "bank-accounts"=>new CreateBankAccountCommand(new(null,row.Get("BankName"),row.Get("AccountName"),row.Get("AccountNumber"),row.Optional("IBAN"),currencyMap[row.Get("CurrencyCode")].Id,row.Bool("IsActive",true))),
                "expense-types"=>new CreateExpenseTypeCommand(new(code,row.Get("NameAr"),row.Optional("NameEn"),Resolve(row,"DefaultExpenseAccountCode",true),row.Bool("IsActive",true))),
                "currencies"=>new CreateCurrencyCommand(new CreateCurrencyRequest(code,row.Get("NameAr"),row.Optional("NameEn"),row.Optional("Symbol"),checked((byte)row.Decimal("DecimalPlaces")),row.Bool("IsActive",true))),
                "exchange-rates"=>new CreateExchangeRateCommand(new CreateExchangeRateRequest(currencyMap[row.Get("CurrencyCode")].Id,row.Date("RateDate"),row.Decimal("Rate"),row.Enum<OAS.Contracts.Accounting.Enums.ExchangeRateType>("RateType"),row.Bool("IsActive",true))),
                "customers"=>new CreateCustomerCommand(new CreateCustomerRequest(null,accountMap[row.Get("ParentAccountCode")].Id,row.Enum<OAS.Contracts.Accounting.Enums.PartyEntityType>("EntityType"),row.Get("NameAr"),row.Optional("NameEn"),row.Optional("TradeName"),row.Optional("NationalId"),row.Optional("CommercialRegistrationNo"),row.Optional("TaxNumber"),row.Optional("DateOfBirth") is null?null:row.Date("DateOfBirth"),row.Enum<OAS.Contracts.Accounting.Enums.Gender>("Gender"),row.Optional("ContactPersonName"),row.Optional("ContactPersonTitle"),row.Optional("Phone"),row.Optional("Mobile"),row.Optional("AlternatePhone"),row.Optional("WhatsAppNumber"),row.Optional("Email"),row.Optional("Website"),row.Enum<OAS.Contracts.Accounting.Enums.ContactMethod>("PreferredContactMethod"),row.Optional("Country"),row.Optional("Governorate"),row.Optional("City"),row.Optional("District"),row.Optional("Street"),row.Optional("Building"),row.Optional("PostalCode"),row.Optional("AddressDetails"),row.Bool("IsCreditAllowed"),row.Decimal("CreditLimit"),decimal.ToInt32(row.Decimal("PaymentTermDays")),row.Optional("CustomerSince") is null?null:row.Date("CustomerSince"),row.Bool("IsActive",true),row.Optional("Notes"))),
                "suppliers"=>new CreateSupplierCommand(new CreateSupplierRequest(null,accountMap[row.Get("ParentAccountCode")].Id,row.Enum<OAS.Contracts.Accounting.Enums.PartyEntityType>("EntityType"),row.Enum<OAS.Contracts.Accounting.Enums.SupplierScope>("SupplierScope"),row.Get("NameAr"),row.Optional("NameEn"),row.Optional("TradeName"),row.Optional("NationalId"),row.Optional("CommercialRegistrationNo"),row.Optional("TaxNumber"),row.Optional("ContactPersonName"),row.Optional("ContactPersonTitle"),row.Optional("Phone"),row.Optional("Mobile"),row.Optional("AlternatePhone"),row.Optional("WhatsAppNumber"),row.Optional("Email"),row.Optional("Website"),row.Enum<OAS.Contracts.Accounting.Enums.ContactMethod>("PreferredContactMethod"),row.Optional("Country"),row.Optional("Governorate"),row.Optional("City"),row.Optional("District"),row.Optional("Street"),row.Optional("Building"),row.Optional("PostalCode"),row.Optional("AddressDetails"),row.Decimal("CreditLimit"),decimal.ToInt32(row.Decimal("PaymentTermDays")),row.Optional("DefaultLeadTimeDays") is null?null:decimal.ToInt32(row.Decimal("DefaultLeadTimeDays")),row.Optional("SupplierSince") is null?null:row.Date("SupplierSince"),row.Bool("IsActive",true),row.Optional("Notes"))),
                _=>null
            };
            if(section=="posting-profiles")
            {
                var lines=rows.Where(x=>x.Source.Sheet=="Lines" && string.Equals(x.Get("ProfileCode"),code,StringComparison.OrdinalIgnoreCase)).ToArray();
                if(row.Bool("IsActive",false)) row.Errors.Add("يُستورد ملف الترحيل معطلاً؛ فعّله بعد مراجعة الحسابات الموروثة.");
                foreach(var duplicate in lines.GroupBy(x=>x.Get("AccountRole"),StringComparer.OrdinalIgnoreCase).Where(x=>x.Count()>1)) foreach(var line in duplicate) line.Errors.Add("الدور المحاسبي مكرر داخل ملف الترحيل.");
                if(lines.Any(x=>x.Errors.Count>0) || row.Errors.Count>0) continue;
                var config = (await List<AccountingSettings>(ct)).SingleOrDefault();
                var roles = AccountingRoleAccountPolicy.Roles(row.Get("Module"), row.Get("DocumentType"));
                if (roles.Count == 0) row.Errors.Add("نوع المستند غير مدعوم.");
                foreach (var line in lines)
                {
                    var role = line.Get("AccountRole");
                    var inherited = config is null ? null : AccountingRoleAccountPolicy.AccountId(config, role);
                    if (!roles.Contains(role,StringComparer.OrdinalIgnoreCase) || inherited is null || inherited != Resolve(line,"AccountCode"))
                        line.Errors.Add("الحساب لا يطابق الدور الموروث من إعدادات المحاسبة.");
                }
                if(lines.Any(x=>x.Errors.Count>0) || row.Errors.Count>0) continue;
                command=new CreatePostingProfileCommand(new(code,row.Get("Name"),row.Get("Module"),row.Get("DocumentType"),Array.Empty<CreatePostingProfileLineRequest>(),false));
            }
            if(command is not null) await Add(row,command);
        }
        return new(rows,commands);
    }
}
