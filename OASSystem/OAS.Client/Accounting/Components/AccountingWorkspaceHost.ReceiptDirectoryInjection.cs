using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace OAS.Client.Accounting.Components;

public partial class AccountingWorkspaceHost
{
    // Use this property only when the Razor host does not already declare
    // @inject IJSRuntime ReceiptDirectoryJs.
    [Inject] private IJSRuntime ReceiptDirectoryJs { get; set; } = default!;
}
