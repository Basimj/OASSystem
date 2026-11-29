using MediatR;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Contracts.Accounting.Settings;
using OAS.Domain.Accounting.Entities;
using ContractRateType = OAS.Contracts.Accounting.Enums.ExchangeRateType;

namespace OAS.Application.Accounting.Settings.Queries.GetAccountingSettings;

public sealed class GetAccountingSettingsQueryHandler(
    IReadRepository<AccountingSettings, Guid> repository,
    IReadRepository<Currency, Guid> currencies,
    IReadRepository<JournalEntry, Guid> journals)
    : IRequestHandler<GetAccountingSettingsQuery, AccountingSettingsDto?>
{
    public async Task<AccountingSettingsDto?> Handle(
        GetAccountingSettingsQuery request,
        CancellationToken cancellationToken)
    {
        var entity = await repository.GetByIdAsync(
            AccountingSettings.SingletonId,
            cancellationToken);

        if (entity is null)
            return null;

        var currency = await currencies.GetByIdAsync(
            entity.BaseCurrencyId,
            cancellationToken);


        var postedJournals = await journals.CountAsync(
            new Specification<JournalEntry>().Where(j =>
                j.Status == OAS.Domain.Accounting.Enums.JournalEntryStatus.Posted ||
                j.Status == OAS.Domain.Accounting.Enums.JournalEntryStatus.Reversed), cancellationToken);

        return new AccountingSettingsDto(
            entity.Id,
            entity.BaseCurrencyId,
            currency?.Code ?? string.Empty,
            entity.EmployeeParentAccountId,
            entity.CashParentAccountId,
            entity.BankParentAccountId,
            entity.ExchangeGainAccountId,
            entity.ExchangeLossAccountId,
            entity.SalesRevenueAccountId,
            entity.TaxPayableAccountId,
            entity.CustomerAdvancesAccountId,
            entity.InventoryAccountId,
            entity.CogsAccountId,
            entity.GrniAccountId,
            entity.PurchaseTaxAccountId,
            entity.PurchasePriceVarianceAccountId,
            (ContractRateType)(byte)entity.DefaultExchangeRateType,
            Convert.ToBase64String(entity.RowVersion),
            entity.RetainedEarningsAccountId,
            postedJournals == 0, entity.OpeningOffsetAccountId, entity.ProductionDamageExpenseAccountId);
    }

}
