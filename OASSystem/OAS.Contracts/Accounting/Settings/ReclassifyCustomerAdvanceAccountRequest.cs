namespace OAS.Contracts.Accounting.Settings;

/// <summary>Explicit financial operation, not an accounting settings save.</summary>
public sealed record ReclassifyCustomerAdvanceAccountRequest(Guid TargetAccountId, string RowVersion, bool Confirmed);
