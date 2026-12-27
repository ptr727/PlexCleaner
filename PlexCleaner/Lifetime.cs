using System.Runtime.InteropServices;

namespace PlexCleaner;

[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "A signal handler can still run after its registration is disposed."
)]
internal sealed partial class Lifetime
{
    public const int ErrorExitCode = 1;

    // Decide stores this once no signal is recorded, so a later signal keeps its default action.
    private const int ExitDecided = -1;

    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationTokenSource _kill = new();
    private readonly ManualResetEventSlim _cleanupDone = new();
    private readonly ManualResetEventSlim _killDone = new();
    private readonly PosixSignalRegistration[] _registrations;
    private int _stopCount;
    private int _killArmed;
    private int _signalNumber;
    private Exception? _fault;
    private bool _decided;
    private int _decision;
    private int _decisionSignal;
    private volatile bool _aborting;

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The registrations live for the whole run, and Exit disposes them before re-sending a signal."
    )]
    public Lifetime()
    {
        // Callbacks run last-registered first, so this one runs after every tool's kill.
        _ = _kill.Token.Register(_killDone.Set);
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        List<PosixSignalRegistration> registrations =
        [
            PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal),
            PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal),
        ];
        // A SIGHUP ignored at start, as under nohup, stays ignored
        if (!IsHangupIgnored())
        {
            registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnSignal));
        }
        _registrations = [.. registrations];
    }

    private static bool IsHangupIgnored()
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }
        const int sigHup = 1;
        const nint sigIgnore = 1;
        nint previous = SetSignalHandler(sigHup, sigIgnore);
        _ = SetSignalHandler(sigHup, previous);
        return previous == sigIgnore;
    }

    public TimeSpan KillBound { get; set; } = TimeSpan.FromSeconds(5);

    public CancellationToken StopToken => _stop.Token;

    public CancellationToken KillToken => _kill.Token;

    public bool StopRequested => _stop.IsCancellationRequested;

    public void Fault(Exception exception)
    {
        _ = Interlocked.CompareExchange(ref _fault, exception, null);
        Log.Error(exception, "Stopping on a fault");
        RequestStop();
    }

    internal Action? DecisionWindowHook { get; set; }

    public int Decide(int exitCode)
    {
        // The caller logs this status, and an abort replaces it.
        WaitIfAborting();
        if (_decided)
        {
            return _decision;
        }
        int number = Interlocked.CompareExchange(ref _signalNumber, ExitDecided, 0);
        DecisionWindowHook?.Invoke();
        if (Volatile.Read(ref _fault) is not null)
        {
            _decision = ErrorExitCode;
        }
        else if (number > 0)
        {
            _decision = 128 + number;
            _decisionSignal = number;
        }
        else
        {
            _decision = exitCode;
        }
        _decided = true;
        return _decision;
    }

    public int Exit()
    {
        WaitIfAborting();
        _cleanupDone.Set();
        int status = Decide(ErrorExitCode);
        int number = _decisionSignal;
        if (number == 0)
        {
            return status;
        }
        foreach (PosixSignalRegistration registration in _registrations)
        {
            registration.Dispose();
        }
        if (!OperatingSystem.IsWindows() && Environment.ProcessId != 1)
        {
            _ = SetSignalHandler(number, 0);
            _ = Kill(Environment.ProcessId, number);
        }
        return status;
    }

    // The runtime aborts once the exception handler returns, and a normal exit would hide that.
    private void WaitIfAborting()
    {
        if (_aborting)
        {
            Thread.Sleep(Timeout.Infinite);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "An exception escaping a signal handler ends the process."
    )]
    private void OnSignal(PosixSignalContext context)
    {
        try
        {
            if (
                OperatingSystem.IsWindows()
                && context.Signal is PosixSignal.SIGHUP or PosixSignal.SIGTERM
            )
            {
                _ = Interlocked.CompareExchange(ref _signalNumber, SignalNumber(context.Signal), 0);
                Log.Warning("Operation interrupted : {Signal}", context.Signal);
                RequestStop();
                _ = _kill.CancelAsync();
                _ = _cleanupDone.Wait(TimeSpan.FromSeconds(4));
                return;
            }
            if (
                Interlocked.CompareExchange(ref _signalNumber, SignalNumber(context.Signal), 0)
                == ExitDecided
            )
            {
                return;
            }
            int count = Interlocked.Increment(ref _stopCount);
            if (count >= 3)
            {
                Log.Warning("Operation interrupted a third time : {Signal}", context.Signal);
                _kill.Cancel();
                return;
            }
            context.Cancel = true;
            if (count == 2)
            {
                Log.Warning("Operation interrupted again : {Signal}", context.Signal);
                _ = _kill.CancelAsync();
                return;
            }
            Log.Warning("Operation interrupted : {Signal}", context.Signal);
            RequestStop();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Signal handler failed: {exception.Message}");
        }
    }

    private void RequestStop()
    {
        if (Interlocked.Exchange(ref _killArmed, 1) == 0)
        {
            _kill.CancelAfter(KillBound);
        }
        _ = _stop.CancelAsync();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The process aborts after this handler, so a failure here only loses the kill."
    )]
    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        _aborting = true;
        Console.Error.WriteLine($"Unhandled exception: {e.ExceptionObject}");
        try
        {
            // Stop outcomes are decided on the stop token, so cancel it before a tool can end.
            _ = _stop.CancelAsync();
            // The stopped run can continue on the cancelling thread, and it waits in Decide or Exit for this one.
            Task kill = _kill.CancelAsync();
            if (_killDone.Wait(TimeSpan.FromSeconds(3)))
            {
                _ = kill.Wait(TimeSpan.FromSeconds(3));
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Killing the tools failed: {exception.Message}");
        }
        Thread flush = new(Log.CloseAndFlush) { IsBackground = true };
        flush.Start();
        _ = flush.Join(TimeSpan.FromSeconds(3));
    }

    private static void OnUnobservedTaskException(
        object? sender,
        UnobservedTaskExceptionEventArgs e
    ) => Log.Error(e.Exception, "Unobserved task exception");

    private static int SignalNumber(PosixSignal signal) =>
        signal == PosixSignal.SIGHUP ? 1
        : signal == PosixSignal.SIGINT ? 2
        : signal == PosixSignal.SIGTERM ? 15
        : throw new ArgumentOutOfRangeException(nameof(signal), signal, null);

    [LibraryImport("libc", EntryPoint = "signal")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint SetSignalHandler(int signalNumber, nint handler);

    [LibraryImport("libc", EntryPoint = "kill")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Kill(int processId, int signalNumber);
}
