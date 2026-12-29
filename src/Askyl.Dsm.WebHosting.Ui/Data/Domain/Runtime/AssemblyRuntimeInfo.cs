namespace Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;

/// <summary>
/// The .NET runtime an assembly requires.
/// </summary>
/// <param name="Channel">The framework channel (e.g. "8.0").</param>
/// <param name="IsCompatible">Whether an installed runtime can run it, under the roll-forward policy it declares.</param>
public record AssemblyRuntimeInfo(
    string Channel,
    bool IsCompatible);
