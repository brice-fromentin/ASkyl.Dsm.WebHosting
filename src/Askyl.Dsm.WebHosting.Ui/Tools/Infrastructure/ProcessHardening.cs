using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

/// <summary>
/// Keeps other processes of the same user out of this one's memory.
/// </summary>
/// <remarks>
/// DSM's kernel has no Yama: measured on DSM 7.2.2, a process of the same user reads the admin UI's
/// /proc/&lt;pid&gt;/mem, administrators' DSM session ids included. Hosted sites run as accounts of their own, so this
/// is a second barrier. Not dumpable, the process can be inspected by root only.
/// </remarks>
public static partial class ProcessHardening
{
    #region Constants

    // A Linux constant, not application configuration, so it stays out of Constants
    private const int PrSetDumpable = 4;

    #endregion

    /// <summary>
    /// Marks the process not dumpable; <paramref name="error"/> is the errno when the kernel refuses.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static bool TryForbidSameUserInspection(out int error)
    {
        var refused = Prctl(PrSetDumpable, 0, 0, 0, 0) != 0;
        error = refused ? Marshal.GetLastPInvokeError() : 0;

        return !refused;
    }

    [LibraryImport("libc", EntryPoint = "prctl", SetLastError = true)]
    private static partial int Prctl(
        int option, nuint arg2, nuint arg3, nuint arg4, nuint arg5);
}
