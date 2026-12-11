namespace Askyl.Dsm.WebHosting.Data.Domain.WebSites;

/// <summary>
/// How a hosted site's garbage collector is set, through its process environment. Its first value is the default, so a
/// site saved before the setting existed gets it. The DOTNET_ variables are read from .NET 6 on: an older runtime keeps
/// its own collector whatever the mode.
/// </summary>
public enum GarbageCollectorMode
{
    /// <summary>
    /// Workstation garbage collection without background collections: the least memory, what a NAS needs by default.
    /// </summary>
    LowMemory = 0,

    /// <summary>
    /// Server garbage collection with background collections: more memory, for throughput.
    /// </summary>
    Throughput = 1,

    /// <summary>
    /// Nothing set: the application's own runtime configuration decides.
    /// </summary>
    Application = 2
}
