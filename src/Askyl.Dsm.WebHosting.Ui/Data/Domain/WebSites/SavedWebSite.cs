using Askyl.Dsm.WebHosting.Data.Results;

namespace Askyl.Dsm.WebHosting.Data.Domain.WebSites;

/// <summary>
/// A save's outcome: the saved site, and what its runtime lacks as that save detected it.
/// </summary>
public sealed record SavedWebSite(WebSiteInstance Instance, RuntimeWarning RuntimeWarning);
