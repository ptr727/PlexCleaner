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
    internal const string Message = "Thrown by the startup hook";

    // Throws once the file exists, on a thread that no catch in the app covers
    public static void Initialize()
    {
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
}
