using System.Runtime.InteropServices;

namespace PlexCleaner;

internal static partial class KeepAwake
{
    public static void PreventSleep()
    {
        // Windows only
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            _ = SetThreadExecutionState(
                ExecutionState.EsContinuous | ExecutionState.EsSystemRequired
            );
        }
    }

    public static void AllowSleep()
    {
        // Windows only
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            _ = SetThreadExecutionState(ExecutionState.EsContinuous);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A failure of the keep-awake call is reported as a fault, so the run ends with the error status."
    )]
    internal static void OnTimedEvent(Lifetime lifetime)
    {
        try
        {
            PreventSleep();
        }
        catch (OperationCanceledException) when (lifetime.StopRequested)
        {
            // A stop ends the callback quietly
        }
        catch (Exception exception)
        {
            lifetime.Fault(exception);
        }
    }

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial ExecutionState SetThreadExecutionState(ExecutionState esFlags);

    [Flags]
    private enum ExecutionState : uint
    {
        // EsAwayModeRequired = 0x00000040,
        EsContinuous = 0x80000000,

        // EsDisplayRequired = 0x00000002,
        EsSystemRequired = 0x00000001,
    }
}
