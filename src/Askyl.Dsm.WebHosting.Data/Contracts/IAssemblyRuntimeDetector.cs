using Askyl.Dsm.WebHosting.Data.Domain.Runtime;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Detects the required .NET runtime framework from assembly files.
/// </summary>
public interface IAssemblyRuntimeDetector
{
    /// <summary>
    /// Detects the target framework of an assembly; null if the file is not a .NET assembly or cannot be read.
    /// </summary>
    AssemblyRuntimeInfo? Detect(string assemblyPath);
}
