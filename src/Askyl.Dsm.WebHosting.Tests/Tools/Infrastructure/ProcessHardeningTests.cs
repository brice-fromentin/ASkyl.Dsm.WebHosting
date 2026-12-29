using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;

public class ProcessHardeningTests
{
    #region Constants

    // Linux's prctl options, from linux/prctl.h
    private const int PrGetDumpable = 3;

    private const int PrSetDumpable = 4;

    private const int Dumpable = 1;

    #endregion

    [LinuxFact]
    [SupportedOSPlatform("linux")]
    public void TryForbidSameUserInspection_LeavesTheProcessNotDumpable()
    {
        // The one line that keeps hosted sites, which run as the same user, out of the interface's memory: on DSM 7.2.2,
        // such a process read administrators' DSM session ids in /proc/<pid>/mem (measured)
        try
        {
            Assert.True(ProcessHardening.TryForbidSameUserInspection(out var error), $"prctl refused, errno {error}");
            Assert.Equal(0, Prctl(PrGetDumpable, 0, 0, 0, 0));
        }
        finally
        {
            // The test host must stay inspectable, as Program.cs keeps every host outside Production
            Prctl(PrSetDumpable, Dumpable, 0, 0, 0);
        }
    }

    // DllImport: LibraryImport would need unsafe code in the test project, for a call that marshals nothing
    [DllImport("libc", EntryPoint = "prctl")]
    private static extern int Prctl(int option, nuint arg2, nuint arg3, nuint arg4, nuint arg5);

    /// <summary>
    /// A test that runs on Linux only, skipped elsewhere: prctl is Linux's.
    /// </summary>
    private sealed class LinuxFactAttribute : FactAttribute
    {
        #region Constants

        private const string NotLinux = "prctl exists on Linux only";

        #endregion

        public LinuxFactAttribute()
        {
            if (!OperatingSystem.IsLinux())
            {
                Skip = NotLinux;
            }
        }
    }
}
