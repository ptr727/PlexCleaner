# Console App Lifetime

This is a reference skeleton for `CODESTYLE.md` "Interrupts in .NET" and "Unhandled Exceptions in .NET". It builds on the .NET 11 line under the fleet's analyzer set with no warnings, and CSharpier and `dotnet format style` report nothing on it. Adapt the command, the tool, and the log sink, and keep the shape.

## Project

The repository selects the .NET 11 line, since `ProcessStartInfo.StartDetached` and `KillOnParentExit` need it. Its move to that line follows `CODESTYLE.md` "Toolchain Versions", with `TargetFramework` set to `net11.0` in `Directory.Build.props`. The code relies on `ImplicitUsings` being enabled there. The project references System.CommandLine, CliWrap, Serilog, and Serilog.Sinks.Console, with their versions in `Directory.Packages.props`. Its own `.csproj` sets `AllowUnsafeBlocks`, because the `LibraryImport` source generator requires it.

```xml
<PropertyGroup>
  <OutputType>Exe</OutputType>
  <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
</PropertyGroup>
```

## The Lifetime Owner

`Exit` is the one exit decision for a run that `Main` finishes, unless an unhandled exception has taken it. `Main` calls it last, after the log is flushed, and it also tells a waiting Windows close or shutdown handler that cleanup finished. Once `Exit` finds no fault and no signal recorded, a later signal is not cancelled, so it takes its default action. Every counted signal checks that decision first, so no repeat signal escapes it. After a fault, a later signal is recorded and the fault still decides the exit. The Windows console close and shutdown handlers wait for cleanup even when another stop came first, and the kill bound is armed once. The token sources are never disposed, which is what the CA1001 suppression records.

After an unhandled exception the runtime's abort is what ends the process. The handler sets a flag first, and `Exit` waits forever once the flag is set. Without that wait, the kill ends the tools and lets the main path finish. Its own exit code then ends the process while the handler is still flushing the log. The handler cancels the kill token through `CancelAsync` and waits at most 3 seconds for the kill callbacks. A plain `Cancel` can run the main path on the handler's own thread, which would then wait in `Exit` for itself.

The wait is on `_killDone`, since a second signal, a third signal, or the kill bound's timer can start the kill first. `CancelAsync` then returns a completed task while the callbacks still run. Callbacks run last-registered first, so the one the constructor registers runs after every tool's kill. It runs even when another callback throws. The handler then waits on the task as well, which rethrows what a callback threw in a kill the handler started. Where a kill callback continues the main path into `Exit`, that thread waits there and the event is never set. The handler's bound then ends the wait.

A tool that starts just as the kill runs registers its own kill too late for that wait. The late kill still runs at once, on the tool's own thread, and the handler does not wait for it. `KillOnParentExit` ends such a child on Linux and Windows. Tracking registrations closes nothing, since the child exists before its kill is registered.

The flag needs no atomic exchange with the exit decision. The handler sets it before it cancels anything, so a main path released by the handler's own kill always reads it set. A main path that read it unset had already finished its work, and an exchange would let that exit win too.

To test the handler with no test code in the app, name a startup hook assembly in `DOTNET_STARTUP_HOOKS`. The hook throws on a second thread while a tool runs. Just before it throws, it subscribes a second `UnhandledException` handler that sleeps for one second. That handler then runs after the app's own and holds the abort open. A main path that does not wait then has time to end the process first. An app that sets `PublishTrimmed` or `PublishAot` has startup hooks off, so its test build sets `StartupHookSupport` to true. A native AOT binary cannot load a hook.

An unhandled exception can lose the last log lines. The handler's `CloseAndFlush` silences the logger while the main path may still be logging. With a buffered or asynchronous sink, it also does nothing once `Main`'s own flush has started. The handler writes the exception to standard error itself, so the cause is not lost.

SIGHUP is registered like the other stop signals, with no check for a run started under `nohup`. System.Native installs no handler for a signal that is ignored when it is registered. So the signal stays ignored and the handler never runs. This is measured on Linux with glibc and musl, on .NET 10 and .NET 11. macOS was not run, and the runtime's code for it is the same. A launcher that catches SIGHUP itself, such as GNU `timeout`, starts the app with SIGHUP at its default, so a hangup then stops the app.

```csharp
using System.Runtime.InteropServices;
using Serilog;

namespace ConsoleApp;

[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "A signal handler can still run after its registration is disposed."
)]
internal sealed partial class Lifetime
{
    public const int ErrorExitCode = 1;

    // Exit stores this when it finds no fault or signal, so a later signal keeps its default action.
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
        _registrations =
        [
            PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal),
            PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal),
            PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnSignal),
        ];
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

    public int Exit(int exitCode)
    {
        // The runtime aborts once the exception handler returns, and a normal exit would hide that.
        if (_aborting)
        {
            Thread.Sleep(Timeout.Infinite);
        }
        _cleanupDone.Set();
        if (Volatile.Read(ref _fault) is not null)
        {
            return ErrorExitCode;
        }
        int number = Interlocked.CompareExchange(ref _signalNumber, ExitDecided, 0);
        if (number == 0)
        {
            return exitCode;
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
        return 128 + number;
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
                Log.Warning(
                    "{Signal} received, the process ends when this returns",
                    context.Signal
                );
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
                Log.Warning("{Signal} received a third time, ending now", context.Signal);
                _kill.Cancel();
                return;
            }
            context.Cancel = true;
            if (count == 2)
            {
                Log.Warning("{Signal} received again, killing tools", context.Signal);
                _ = _kill.CancelAsync();
                return;
            }
            Log.Warning("{Signal} received, stopping", context.Signal);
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
            // The stopped run can continue on the cancelling thread, and it waits in Exit for this one.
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

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Style",
        "IDE0072:Populate switch",
        Justification = "Only these signals are registered, and the discard arm throws on another"
    )]
    private static int SignalNumber(PosixSignal signal) =>
        signal switch
        {
            PosixSignal.SIGHUP => 1,
            PosixSignal.SIGINT => 2,
            PosixSignal.SIGTERM => 15,
            _ => throw new ArgumentOutOfRangeException(nameof(signal), signal, null),
        };

    [LibraryImport("libc", EntryPoint = "signal")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint SetSignalHandler(int signalNumber, nint handler);

    [LibraryImport("libc", EntryPoint = "kill")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Kill(int processId, int signalNumber);
}
```

## The Entry Point

The logger is created after the lifetime owner, so a signal before then logs to Serilog's silent default rather than failing. The skeleton keeps `Program.Main` rather than top-level statements, because the CA1031 `SuppressMessage` attribute needs `Main` as its target. IDE0210 then reports nothing on it. A callback off the main flow, such as a `FileSystemWatcher` event handler, wraps its body in a catch-all that calls `lifetime.Fault(exception)`. Ahead of it, `catch (OperationCanceledException) when (lifetime.StopRequested)` returns quietly. A stop then ends the callback without recording a fault, which `Exit` would put ahead of the signal.

```csharp
using System.CommandLine;
using System.Globalization;
using Serilog;

namespace ConsoleApp;

internal static class Program
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The entry point turns any failure into the error exit status."
    )]
    private static async Task<int> Main(string[] args)
    {
        Lifetime lifetime = new();
        int exitCode;
        try
        {
            Log.Logger = new LoggerConfiguration()
                .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture)
                .CreateLogger();
            ParseResult parseResult = CreateRootCommand(lifetime).Parse(args);
            parseResult.InvocationConfiguration.EnableDefaultExceptionHandler = false;
            parseResult.InvocationConfiguration.ProcessTerminationTimeout = null;
            exitCode = await parseResult
                .InvokeAsync(cancellationToken: lifetime.StopToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.StopRequested)
        {
            Log.Information("Stopped before the run finished");
            exitCode = Lifetime.ErrorExitCode;
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Run failed");
            exitCode = Lifetime.ErrorExitCode;
        }
        finally
        {
            await Log.CloseAndFlushAsync().ConfigureAwait(false);
        }
        return lifetime.Exit(exitCode);
    }

    private static RootCommand CreateRootCommand(Lifetime lifetime)
    {
        Argument<FileInfo> tool = new("tool") { Description = "The tool to run on each file" };
        Argument<string[]> files = new("files")
        {
            Description = "The files to run the tool on",
            Arity = ArgumentArity.OneOrMore,
        };
        // The with(...) collection expression argument needs C# 15, which a net11.0 target selects on the .NET 11 SDK.
        RootCommand root = [with("Runs a tool on each file"), tool, files];
        root.SetAction(
            (parseResult, cancellationToken) =>
                RunAsync(
                    parseResult.GetRequiredValue(tool).FullName,
                    parseResult.GetRequiredValue(files),
                    lifetime.KillToken,
                    cancellationToken
                )
        );
        return root;
    }

    private static async Task<int> RunAsync(
        string tool,
        IReadOnlyList<string> files,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        int succeeded = 0;
        int failed = 0;
        try
        {
            foreach (string file in files)
            {
                // An unhandled exception cancels only the kill token, and no further tool may start.
                if (stopToken.IsCancellationRequested || killToken.IsCancellationRequested)
                {
                    break;
                }
                ToolOutcome outcome = await ToolRunner
                    .RunAsync(tool, [file], killToken, stopToken)
                    .ConfigureAwait(false);
                Log.Information("{File}: {Outcome}", file, outcome);
                if (outcome == ToolOutcome.Succeeded)
                {
                    succeeded++;
                }
                else if (outcome == ToolOutcome.Failed)
                {
                    failed++;
                }
            }
        }
        finally
        {
            Log.Information(
                "Summary: {Succeeded} succeeded, {Failed} failed, stopped {Stopped}",
                succeeded,
                failed,
                stopToken.IsCancellationRequested || killToken.IsCancellationRequested
            );
        }
        return failed == 0 ? 0 : Lifetime.ErrorExitCode;
    }
}
```

## The Tool Runner

CliWrap redirects every standard stream of the child on every run. Its `ExecuteAsync` takes the forceful token before the graceful one.

```csharp
using System.Diagnostics;
using CliWrap;
using Serilog;

namespace ConsoleApp;

internal static class ToolRunner
{
    public static async Task<ToolOutcome> RunAsync(
        string tool,
        IReadOnlyList<string> arguments,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        try
        {
            CommandResult result = await Cli.Wrap(tool)
                .WithArguments(arguments)
                .WithStandardOutputPipe(
                    PipeTarget.ToDelegate(line => Log.Information("{Line}", line))
                )
                .WithStandardErrorPipe(PipeTarget.ToDelegate(line => Log.Warning("{Line}", line)))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(ConfigureStartInfo, null, killToken, stopToken);
            return stopToken.IsCancellationRequested ? ToolOutcome.Cancelled
                : result.ExitCode == 0 ? ToolOutcome.Succeeded
                : ToolOutcome.Failed;
        }
        catch (OperationCanceledException)
            when (stopToken.IsCancellationRequested || killToken.IsCancellationRequested)
        {
            return ToolOutcome.Cancelled;
        }
    }

    private static void ConfigureStartInfo(ProcessStartInfo startInfo)
    {
        if (!OperatingSystem.IsWindows())
        {
            startInfo.StartDetached = true;
        }
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
        {
            startInfo.KillOnParentExit = true;
        }
    }
}
```

```csharp
namespace ConsoleApp;

internal enum ToolOutcome
{
    Succeeded,
    Failed,
    Cancelled,
}
```

## Measured Stop Matrix

The table holds results measured with a prototype of this design. The prototype runs on .NET 11 with System.CommandLine and CliWrap, in the .NET 11 SDK container image. Its child is a shell script that logs each signal it receives. The prototype has variants the skeleton does not show. Some run several children in parallel, signal a child directly, use a child that ignores the stop, or hang the cleanup. Others change the kill bound, the start options, or the exit status of a tool failure, or inject a fault. So a row can describe a variant rather than the skeleton as printed.

| Stop | Reaches | App result | Child |
| --- | --- | --- | --- |
| SIGINT to the app | App | Died by SIGINT after cleanup | One SIGINT, own session |
| SIGINT to the process group | App only, child detached | Died by SIGINT | One SIGINT |
| SIGINT to the process group, child not detached | App and child | Died by SIGINT | Two SIGINT |
| Ctrl-C typed at a pty, two children | App only | Died by SIGINT | One SIGINT each |
| SIGTERM, SIGHUP to the app | App | Died by that signal | One SIGINT |
| Child ignores SIGINT, bound 3 s | App | Died by SIGINT at 3 s | Killed at the bound |
| Second SIGINT after 1 s, bound 30 s | App | Died by SIGINT at once | Killed at the second |
| Third SIGINT while cleanup hangs | App | Died by SIGINT with no flush | Already killed |
| SIGKILL to the app, `KillOnParentExit` set | App | Killed | None left |
| SIGKILL to the app, not set | App | Killed | Left running |
| SIGQUIT to the app | App | Died by SIGQUIT, core | None left |
| Exception on a pool thread | n/a | Logged, flushed, died by SIGABRT | None left |
| Fault from a callback | n/a | Exit 1 after cleanup | One SIGINT |
| SIGINT to the child only | Child | Tool failure, exit 2 | Exit 130 |
| Calling `bash` loop, SIGINT to the group | App | Loop stopped | One SIGINT |
| `docker stop`, app as PID 1 | PID 1 | Exit 143 in 1.3 s | One SIGINT |
| `docker kill --signal INT` and `HUP`, PID 1 | PID 1 | Exit 130 and 129 | One SIGINT |
| `docker stop` under `--init` | App | Exit 143 | One SIGINT |
| `docker stop`, child ignores SIGINT, PID 1 | PID 1 | Exit 143 in 5.2 s | Killed at the bound |
| Third SIGINT while cleanup hangs, PID 1 | PID 1 | Exit 130 | Already killed |
| Exception on a pool thread, PID 1 | n/a | Logged, flushed, exit 139 | None left |
| Ctrl-C typed at `docker run -it` | PID 1 | Exit 130 | One SIGINT each |

No run covers Windows, so its console close, shutdown, Ctrl-C, and job object handling come from the .NET sources alone. macOS has no `KillOnParentExit`, so a child there outlives an app that is killed.

The skeleton as printed was also run on the .NET 11.0.101 SDK on Linux x64. A startup hook threw on a second thread while the tool ran, and held the abort open for one second. The app died by SIGABRT and started no tool for the files left. A normal finish exited 0, and one SIGINT to the app ended it by SIGINT.

The abort handler's wait was measured on the same SDK and platform, with a kill callback that takes 1.5 seconds. The exception was thrown while that callback ran, after a kill started by `CancelAsync`, by `Cancel`, or by the `CancelAfter` timer. In each case the handler returned only once the callback had finished. With a callback that takes 10 seconds, it stopped waiting at 3 seconds.
