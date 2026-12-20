using System.Runtime.InteropServices;
using System.Timers;

namespace PlexCleaner;

public static partial class KeepAwake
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
    public static void OnTimedEvent(object? sender, ElapsedEventArgs e)
    {
        try
        {
            PreventSleep();
        }
        catch (OperationCanceledException) when (Program.IsCancelled())
        {
            // A stop ends the callback quietly
        }
        catch (Exception exception)
        {
            Program.Fault(exception);
        }
    }

    [LibraryImport("kernel32.dll")]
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
