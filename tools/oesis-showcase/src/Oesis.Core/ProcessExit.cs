using System.Runtime.InteropServices;

namespace Oesis.Core;

/// <summary>
/// Ending the process safely on macOS and Linux.
///
/// Known SDK engine defect: on macOS and Linux, once GetSecurityScore (method 111) has run,
/// the process cannot shut down normally. wa_api_teardown is followed by SIGABRT, and skipping
/// it gives SIGSEGV in libstdc++ while the process exits. All results are complete and correct;
/// only the exit faults. A delay before teardown does not help.
///
/// The containment, the same as OPSWAT's OESIS Lite: on macOS and Linux, do not tear the SDK
/// down at exit, and end the process with _exit(), which skips the C++ shutdown code where the
/// fault happens. Save everything that matters first. Windows is not affected and exits normally.
/// </summary>
public static class ProcessExit
{
    /// <summary>True where the defect applies, so the SDK is not torn down at exit.</summary>
    public static bool Contained => !OperatingSystem.IsWindows();

    /// <summary>
    /// On macOS and Linux, ends the process now with the given exit code. Does nothing on Windows.
    /// Call it last: nothing after it runs, not even "finally" blocks.
    /// </summary>
    public static void Now(int exitCode)
    {
        if (!Contained) return;

        OesisLog.Write($"Exiting with code {exitCode} (process ended directly: SDK engine exit defect on this platform)");
        Console.Out.Flush();
        Console.Error.Flush();
        QuickExit(exitCode);
    }

    [DllImport("libc", EntryPoint = "_exit")]
    private static extern void QuickExit(int status);
}
