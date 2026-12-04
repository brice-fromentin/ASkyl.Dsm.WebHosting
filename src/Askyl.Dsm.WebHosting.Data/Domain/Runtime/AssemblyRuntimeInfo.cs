using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Domain.Runtime;

/// <summary>
/// The .NET runtime an assembly requires.
/// </summary>
/// <param name="Channel">The framework channel (e.g. "8.0").</param>
/// <param name="IsCompatible">Whether the required runtime is installed on the system.</param>
public record AssemblyRuntimeInfo(
    string Channel,
    bool IsCompatible)
{
    [JsonConstructor]
    public AssemblyRuntimeInfo() : this("", false) { }
}
