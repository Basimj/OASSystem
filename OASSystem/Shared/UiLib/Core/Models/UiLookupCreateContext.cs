namespace OAS.UiLib.Core.Models;

/// <summary>Optional inline creation mode for a lookup popover.</summary>
public sealed record UiLookupCreateContext(Func<UiLookupItem, Task> SelectAsync, Func<Task> CancelAsync);
