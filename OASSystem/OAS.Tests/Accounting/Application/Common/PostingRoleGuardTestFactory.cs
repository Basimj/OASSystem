using OAS.Application.Abstractions.Persistence;
using OAS.Application.Accounting.PostingProfiles;
using OAS.Domain.Accounting.Entities;

namespace OAS.Tests.Accounting.Application.Common;

public static class PostingRoleGuardTestFactory
{
    public static PostingRoleMappingGuard Create(IReadRepository<AccountingSettings, Guid>? settings = null,
        IReadRepository<CashAccount, Guid>? cash = null) => new(
        settings ?? new FakeRepository<AccountingSettings, Guid>(), cash ?? new FakeRepository<CashAccount, Guid>(),
        new FakeRepository<BankAccount, Guid>(), new FakeRepository<Customer, Guid>(),
        new FakeRepository<Supplier, Guid>(), new FakeRepository<EmployeeAccount, Guid>());
}
