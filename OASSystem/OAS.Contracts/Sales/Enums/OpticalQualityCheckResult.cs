namespace OAS.Contracts.Sales.Enums;

public enum OpticalQualityCheckResult : byte
{
    Pending = 1,
    Passed = 2,
    Failed = 3,
    Interrupted = 4,
    AcceptedWithRemarks = 5
}
