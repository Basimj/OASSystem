using OAS.Application.Abstractions.Messaging;
using OAS.Application.Abstractions.Security;
using OAS.Application.Accounting.Authorization;
using OAS.Contracts.Accounting.Settings;

namespace OAS.Application.Accounting.Settings.Commands.ReclassifyCustomerAdvanceAccount;

public sealed record ReclassifyCustomerAdvanceAccountCommand(ReclassifyCustomerAdvanceAccountRequest Request) : ICommand, IAuthorizedRequest
{
    public IReadOnlyCollection<string> RequiredPermissions { get; } =
        [AccountingPermissions.Settings.Manage, AccountingPermissions.Journals.Create,
         AccountingPermissions.Journals.Approve, AccountingPermissions.Journals.Post];
}
