using Askyl.Dsm.WebHosting.Data.Results;

namespace Askyl.Dsm.WebHosting.Data.Domain.WebSites;

/// <summary>
/// A save's outcome: the saved site, what its runtime lacks as that save detected it, and why the start that followed
/// failed, null when it did not.
/// </summary>
public sealed record SavedWebSite(WebSiteInstance Instance, RuntimeWarning RuntimeWarning, string? StartFailure = null);
