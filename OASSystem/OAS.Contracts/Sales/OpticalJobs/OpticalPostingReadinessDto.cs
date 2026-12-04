namespace OAS.Contracts.Sales.OpticalJobs;

public sealed record OpticalPostingReadinessDto(bool IsReady, string? Code = null, string? Message = null);
