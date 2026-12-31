// The runtime runs this class in the app when DOTNET_STARTUP_HOOKS names this assembly.
// It finds the class by this exact name, outside any namespace.
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1050:Declare types in namespaces",
    Justification = "The runtime finds a startup hook only outside any namespace."
)]
internal static class StartupHook
{
    internal const string ThrowFileVariable = "PLEXCLEANER_TEST_THROW_FILE";
    internal const string ThrowDuringKillVariable = "PLEXCLEANER_TEST_THROW_DURING_KILL";
    internal const string Message = "Thrown by the startup hook";
    internal const string KillFinished = "Kill finished before the abort";

    // Throws once the file exists, on a thread that no catch in the app covers
    public static void Initialize()
    {
        if (Environment.GetEnvironmentVariable(ThrowDuringKillVariable) is not null)
        {
            ThrowDuringKill();
        }
        string? path = Environment.GetEnvironmentVariable(ThrowFileVariable);
        if (path is null)
        {
            return;
        }
        Thread thread = new(() =>
        {
            while (!File.Exists(path))
            {
                Thread.Sleep(50);
            }

            // Added after the app's own handler, so it runs after that one and holds the abort open
            AppDomain.CurrentDomain.UnhandledException += (_, _) =>
                Thread.Sleep(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException(Message);
        })
        {
            IsBackground = true,
        };
        thread.Start();
    }

    // Never returns, so the app's own Main does not start
    private static void ThrowDuringKill()
    {
        using ManualResetEventSlim abortStarted = new();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => abortStarted.Set();
        PlexCleaner.Lifetime lifetime = new() { KillBound = TimeSpan.Zero };
        using ManualResetEventSlim killStarted = new();
        using ManualResetEventSlim killFinished = new();
        _ = lifetime.KillToken.Register(() =>
        {
            killStarted.Set();
            abortStarted.Wait();
            Thread.Sleep(TimeSpan.FromSeconds(1));
            killFinished.Set();
        });

        // Added after the handler under test, so it runs once that one has returned
        AppDomain.CurrentDomain.UnhandledException += (_, _) =>
            Console.Error.WriteLine(killFinished.IsSet ? KillFinished : "Kill still running");

        lifetime.Fault(new InvalidOperationException("Stop requested by the startup hook"));
        killStarted.Wait();
        Thread thread = new(() => throw new InvalidOperationException(Message));
        thread.Start();
        Thread.Sleep(Timeout.Infinite);
    }
}
