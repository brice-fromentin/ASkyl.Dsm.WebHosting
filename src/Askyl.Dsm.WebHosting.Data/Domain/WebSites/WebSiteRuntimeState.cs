namespace Askyl.Dsm.WebHosting.Data.Domain.WebSites;

/// <summary>
/// A website's runtime state, immutable so it crosses threads safely.
/// </summary>
public sealed record WebSiteRuntimeState(bool IsRunning, ProcessInfo? ProcessDetails);
