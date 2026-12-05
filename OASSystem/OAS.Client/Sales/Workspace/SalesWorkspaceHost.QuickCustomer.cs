using Microsoft.AspNetCore.Components;
using OAS.Client.Services.Http;
using OAS.Contracts.Accounting.Customers;
using OAS.Contracts.Sales.Lookups;
using OAS.UiLib.Core.Models;
using OAS.UiLib.Core.Models.Sales;

namespace OAS.Client.Sales.Workspace;

public partial class SalesWorkspaceHost
{
    [Inject] private OasApiClient QuickCustomerApi { get; set; } = default!;
    private bool _canQuickCreateCustomer;

    private async Task LoadQuickCustomerAccessAsync()
    {
        _canQuickCreateCustomer = false;
        try
        {
            _canQuickCreateCustomer = await QuickCustomerApi.GetAsync<bool>("api/accounting/customers/quick-create-access");
        }
        catch (Exception) { /* Optional action: fail closed if permission could not be checked. */ }
    }

    private RenderFragment<UiLookupCreateContext> QuickCustomerContent(UiSalesInvoiceFormModel invoice) => creation => builder =>
    {
        builder.OpenComponent<InvoiceQuickCustomerForm>(0);
        builder.AddAttribute(1, nameof(InvoiceQuickCustomerForm.OnCreated), (Func<CustomerDto, Task>)(customer => SelectQuickCustomerAsync(invoice, customer, creation)));
        builder.AddAttribute(2, nameof(InvoiceQuickCustomerForm.OnCancel), creation.CancelAsync);
        builder.CloseComponent();
    };

    private RenderFragment<UiLookupCreateContext> QuickOrderCustomerContent(UiCustomerOrderFormModel order) => creation => builder =>
    {
        builder.OpenComponent<InvoiceQuickCustomerForm>(0);
        builder.AddAttribute(1, nameof(InvoiceQuickCustomerForm.OnCreated), (Func<CustomerDto, Task>)(async customer =>
        {
            _customers[customer.Id] = new SalesCustomerLookupDto(customer.Id, customer.CustomerCode, customer.NameAr,
                customer.NameEn, customer.Mobile, customer.Phone, customer.IsCreditAllowed, customer.CreditLimit, customer.PaymentTermDays, customer.IsActive);
            if (!ReferenceEquals(ActiveTab?.Model, order) || ActiveTab?.IsEditMode != true) return;
            await creation.SelectAsync(new UiLookupItem(customer.Id.ToString(), $"{customer.CustomerCode} - {customer.NameAr}", customer.Mobile, "fa-regular fa-user"));
        }));
        builder.AddAttribute(2, nameof(InvoiceQuickCustomerForm.OnCancel), creation.CancelAsync);
        builder.CloseComponent();
    };

    private RenderFragment<UiLookupCreateContext> QuickPrescriptionCustomerContent(UiPrescriptionFormModel prescription) => creation => builder =>
    {
        builder.OpenComponent<InvoiceQuickCustomerForm>(0);
        builder.AddAttribute(1, nameof(InvoiceQuickCustomerForm.OnCreated), (Func<CustomerDto, Task>)(async customer =>
        {
            _customers[customer.Id] = new SalesCustomerLookupDto(customer.Id, customer.CustomerCode, customer.NameAr,
                customer.NameEn, customer.Mobile, customer.Phone, customer.IsCreditAllowed, customer.CreditLimit, customer.PaymentTermDays, customer.IsActive);
            // Do not change the customer of an existing prescription or another tab.
            if (!ReferenceEquals(ActiveTab?.Model, prescription) || ActiveTab?.IsEditMode != true || prescription.Id.HasValue) return;
            await creation.SelectAsync(new UiLookupItem(customer.Id.ToString(), $"{customer.CustomerCode} - {customer.NameAr}", customer.Mobile, "fa-regular fa-user"));
        }));
        builder.AddAttribute(2, nameof(InvoiceQuickCustomerForm.OnCancel), creation.CancelAsync);
        builder.CloseComponent();
    };

    private async Task SelectQuickCustomerAsync(UiSalesInvoiceFormModel invoice, CustomerDto customer, UiLookupCreateContext creation)
    {
        _customers[customer.Id] = new SalesCustomerLookupDto(customer.Id, customer.CustomerCode,
            customer.NameAr, customer.NameEn, customer.Mobile, customer.Phone, customer.IsCreditAllowed,
            customer.CreditLimit, customer.PaymentTermDays, customer.IsActive);
        // Never select a newly created customer into a different invoice tab.
        if (!ReferenceEquals(ActiveTab?.Model, invoice) || InvoiceReadOnly(invoice)) return;
        await creation.SelectAsync(new UiLookupItem(customer.Id.ToString(),
            $"{customer.CustomerCode} - {customer.NameAr}", customer.Mobile, "fa-regular fa-user"));
    }
}
