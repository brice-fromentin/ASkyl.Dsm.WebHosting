namespace Askyl.Dsm.WebHosting.Data.Domain.WebSites;

/// <summary>
/// Snapshot of a process, holding no live Process so it never serializes stale state.
/// </summary>
public record ProcessInfo(int Id);
