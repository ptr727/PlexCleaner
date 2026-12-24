using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using ptr727.Utilities;

namespace PlexCleaner;

internal static class Program
{
    // Set once the logger is created, so a bypassed run logs no exit summary
    private static bool s_loggerCreated;

    // Serilog to Microsoft.Extensions.Logging bridge shared with library loggers
    private static Microsoft.Extensions.Logging.ILoggerFactory? s_libraryLoggerFactory;

    public static readonly TimeSpan SnippetTimeSpan = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan QuickScanTimeSpan = TimeSpan.FromMinutes(3);
    public const int QuickScanFrameCount = 1000;

    public static CommandLineOptions Options { get; set; } = null!;
    public static ConfigFileJsonSchema Config { get; set; } = null!;

    private static int MakeExitCode(ExitCode exitCode) => (int)exitCode;

    private static int MakeExitCode(bool success) =>
        success ? (int)ExitCode.Success : (int)ExitCode.Error;

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The entry point turns any failure into the error exit status."
    )]
    private static async Task<int> Main(string[] args)
    {
        // The owner comes first so every stop is handled, the help and version path included
        Lifetime lifetime = new();
        int exitCode = Lifetime.ErrorExitCode;
        try
        {
            // Wait for debugger to attach
            if (args.Any(arg => arg == "--debug"))
            {
                await WaitForDebuggerAsync(lifetime.StopToken);
                // Continue
            }

            // Parse commandline options
            CommandLineParser commandLineParser = new(args, lifetime);
            commandLineParser.Result.InvocationConfiguration.EnableDefaultExceptionHandler = false;
            commandLineParser.Result.InvocationConfiguration.ProcessTerminationTimeout = null;
            exitCode = commandLineParser.BypassStartup
                ? await commandLineParser
                    .Result.InvokeAsync(cancellationToken: lifetime.StopToken)
                    .ConfigureAwait(false)
                : await RunAsync(commandLineParser, lifetime).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.StopRequested)
        {
            Log.Information("Stopped before the run finished");
            exitCode = Lifetime.ErrorExitCode;
        }
        catch (Exception e)
        {
            if (!s_loggerCreated)
            {
                await Console.Error.WriteLineAsync($"Run failed: {e}").ConfigureAwait(false);
            }
            Log.Error(e, "Run failed");
            exitCode = Lifetime.ErrorExitCode;
        }
        finally
        {
            // Cleanup
            int decided = lifetime.Decide(exitCode);
            if (s_loggerCreated)
            {
                Log.Logger.LogOverrideContext().Information("Exit Code : {ExitCode}", decided);
            }
            await Log.CloseAndFlushAsync().ConfigureAwait(false);
            s_libraryLoggerFactory?.Dispose();
            Metrics.Dispose();
        }

        // The one exit decision, after the log is flushed
        return lifetime.Exit();
    }

    private static async Task<int> RunAsync(CommandLineParser commandLineParser, Lifetime lifetime)
    {
        // Bind all commandline options
        Options = commandLineParser.Bind();

        // Create the logger from the bound options
        Log.Logger = LoggerFactory.Create(LoggerFactory.FromCommandLine(Options));
        s_loggerCreated = true;

        // Propagate the logger to the libraries so their output shares the same sinks; both take a
        // Microsoft.Extensions.Logging factory bridged from the Serilog logger
        s_libraryLoggerFactory = LoggerFactory.CreateLoggerFactory(Log.Logger);
        LogOptions.LoggerFactory = s_libraryLoggerFactory;
        ptr727.LanguageTags.LogOptions.SetFactory(s_libraryLoggerFactory);

        // Warn about deprecated options, single-threaded here before any command is invoked so the
        // warning is emitted once; routed through the override context so it shows at any log level
        if (Options.LogWarning)
        {
            Log.Logger.LogOverrideContext()
                .Warning(
                    "--logwarning is deprecated and will be removed; use --loglevel Warning (add --logelevate to restore per-file elevation)"
                );
        }
        if (Options.LogAppend)
        {
            Log.Logger.LogOverrideContext()
                .Warning(
                    "--logappend is deprecated and will be removed; appending is now the default, use --logclear to clear the log file"
                );
        }

        // Keep the system from going to sleep
        KeepAwake.PreventSleep();
        using System.Timers.Timer keepAwakeTimer = new(30 * 1000);
        keepAwakeTimer.Elapsed += (_, _) => KeepAwake.OnTimedEvent(lifetime);
        keepAwakeTimer.AutoReset = true;
        keepAwakeTimer.Start();
        try
        {
            // Invoke command
            return await commandLineParser
                .Result.InvokeAsync(cancellationToken: lifetime.StopToken)
                .ConfigureAwait(false);
        }
        finally
        {
            keepAwakeTimer.Stop();
            KeepAwake.AllowSleep();
        }
    }

    public static async Task VerifyLatestVersionAsync(CancellationToken stopToken)
    {
        if (!Config.ToolsOptions.AutoUpdate)
        {
            // Skip
            return;
        }

        // Get the latest release version from github releases, skip on download failure (already logged)
        // E.g. 1.2.3
        const string repo = "ptr727/PlexCleaner";
        string? latest = await GitHubRelease.GetLatestReleaseAsync(repo, stopToken);
        if (latest == null)
        {
            return;
        }

        try
        {
            Version latestVersion = new(latest);

            // Get this version
            Version thisVersion = new(AssemblyVersion.GetReleaseVersion());

            // Compare the versions
            if (thisVersion.CompareTo(latestVersion) < 0)
            {
                Log.Warning(
                    "Current version is older than latest version : {CurrentVersion} < {LatestVersion}",
                    thisVersion.ToString(),
                    latestVersion.ToString()
                );
            }
        }
        catch (Exception e)
            when (Log.Logger.LogAndHandle(
                    e,
                    MediaTool.OperationName(nameof(VerifyLatestVersionAsync))
                )
            )
        {
            // Nothing to do
        }
    }

    [SuppressMessage(
        "Globalization",
        "CA1303:Do not pass literals as localized parameters",
        Justification = "The console text is not localized"
    )]
    private static async Task WaitForDebuggerAsync(CancellationToken stopToken)
    {
        // Wait for a debugger to be attached
        Console.WriteLine("Waiting for debugger to attach...");
        while (!Debugger.IsAttached)
        {
            stopToken.ThrowIfCancellationRequested();
            // Wait a bit and try again
            await Task.Delay(100, stopToken);
        }
        Console.WriteLine("Debugger attached.");

        // Break into the debugger
        Debugger.Break();
    }

    public static Task<int> DefaultSettingsCommandAsync()
    {
        // Save default config
        Debug.Assert(!string.IsNullOrEmpty(Options.SettingsFile));
        Log.Information("Writing default settings to {SettingsFile}", Options.SettingsFile);
        ConfigFileJsonSchema.WriteDefaultsToFile(Options.SettingsFile);

        return Task.FromResult(MakeExitCode(ExitCode.Success));
    }

    public static Task<int> CreateSchemaCommandAsync()
    {
        // Write schema
        Debug.Assert(!string.IsNullOrEmpty(Options.SchemaFile));
        Log.Information("Writing settings JSON schema to {SchemaFile}", Options.SchemaFile);
        ConfigFileJsonSchema.WriteSchemaToFile(Options.SchemaFile);

        return Task.FromResult(MakeExitCode(ExitCode.Success));
    }

    public static async Task<int> CheckForNewToolsCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Create but do not verify tools
        if (!await CreateAsync(false, killToken, stopToken))
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Update tools
        // Make sure that the tools exist
        return MakeExitCode(
            await Tools.CheckForNewToolsAsync(killToken, stopToken)
                && await Tools.VerifyToolsAsync(killToken, stopToken)
        );
    }

    public static async Task<int> ProcessCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        !await CreateAsync(true, killToken, stopToken)
            ? MakeExitCode(ExitCode.Error)
            : await RunProcessAsync(Options.MediaFiles, killToken, stopToken);

    internal static async Task<int> RunProcessAsync(
        List<string> mediaFiles,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Get file and directory list
        (bool success, List<string> directoryList, List<string> fileList) = ProcessDriver.GetFiles(
            mediaFiles,
            stopToken
        );
        if (!success)
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Process files
        (bool processed, bool writeFailed) = await Process.ProcessFilesAsync(
            fileList,
            killToken,
            stopToken
        );
        if (!processed)
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Delete empty folders, a settings or results write failure does not skip this
        if (!Process.DeleteEmptyFolders(directoryList, stopToken))
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Done, a write failure was logged and still fails the exit code
        return MakeExitCode(writeFailed ? ExitCode.Error : ExitCode.Success);
    }

#if PLUGINS
    public static async Task<int> CustomCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Create
        if (!await CreateAsync(true, killToken, stopToken))
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Load the plugin after config and tools are initialized (the option is required, so the
        // path is always present here)
        if (Options.PluginAssembly == null)
        {
            Log.Error("Plugin assembly path is required");
            return MakeExitCode(ExitCode.Error);
        }
        IProcessPlugin? plugin = PluginLoader.Load(Options.PluginAssembly);
        if (plugin == null)
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Get file and directory list
        (bool success, _, List<string> fileList) = ProcessDriver.GetFiles(
            Options.MediaFiles,
            stopToken
        );
        return !success
            ? MakeExitCode(ExitCode.Error)
            : await RunCustomAsync(plugin, fileList, stopToken, killToken);
    }

    internal static async Task<int> RunCustomAsync(
        IProcessPlugin plugin,
        List<string> fileList,
        CancellationToken stopToken,
        CancellationToken killToken
    )
    {
        (bool processed, int errorCount) = await ProcessDriver.ProcessFilesAsync(
            fileList,
            plugin.Name,
            false,
            fileName => plugin.ProcessFileAsync(fileName, killToken, stopToken),
            stopToken
        );

        // A per-file failure fails only this command, process keeps exiting 0 on per-file errors
        return MakeExitCode(processed && errorCount == 0);
    }
#else
    public static Task<int> CustomCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        Log.Error("Custom plugin support requires a non-AOT build");
        return Task.FromResult(MakeExitCode(ExitCode.Error));
    }
#endif

    public static async Task<int> MonitorCommandAsync(
        Action<Exception> fault,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Create
        if (!await CreateAsync(true, killToken, stopToken))
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Monitor and process changes in directories
        Monitor monitor = new() { Fault = fault };
        if (!await monitor.MonitorFoldersAsync(Options.MediaFiles, killToken, stopToken))
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Done
        return MakeExitCode(ExitCode.Success);
    }

    private static async Task<int> ProcessFileListAsync(
        Func<List<string>, Task<bool>> taskFunc,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Create
        if (!await CreateAsync(true, killToken, stopToken))
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Get file and directory list
        (bool success, _, List<string> fileList) = ProcessDriver.GetFiles(
            Options.MediaFiles,
            stopToken
        );
        if (!success)
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Call task function with file list
        if (!await taskFunc(fileList))
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Done
        return MakeExitCode(ExitCode.Success);
    }

    private static async Task<int> ProcessFilesAsync(
        bool mkvOnly,
        string taskName,
        Func<string, Task<bool>> taskFunc,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Create
        if (!await CreateAsync(true, killToken, stopToken))
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Get file and directory list
        (bool success, _, List<string> fileList) = ProcessDriver.GetFiles(
            Options.MediaFiles,
            stopToken
        );
        if (!success)
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Call task function for all files in list
        (bool processed, _) = await ProcessDriver.ProcessFilesAsync(
            fileList,
            taskName,
            mkvOnly,
            taskFunc,
            stopToken
        );
        if (!processed)
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Done
        return MakeExitCode(ExitCode.Success);
    }

    public static Task<int> ReMuxCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFilesAsync(
            false,
            MediaTool.OperationName(nameof(MkvProcess.ReMuxAsync)),
            fileName => MkvProcess.ReMuxAsync(fileName, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> ReEncodeCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFilesAsync(
            true,
            MediaTool.OperationName(nameof(MkvProcess.ReEncodeAsync)),
            fileName => MkvProcess.ReEncodeAsync(fileName, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> DeInterlaceCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFilesAsync(
            true,
            MediaTool.OperationName(nameof(MkvProcess.DeInterlaceAsync)),
            fileName => MkvProcess.DeInterlaceAsync(fileName, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> VerifyCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFilesAsync(
            true,
            MediaTool.OperationName(nameof(MkvProcess.VerifyAsync)),
            fileName => MkvProcess.VerifyAsync(fileName, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> CreateSidecarCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFilesAsync(
            true,
            MediaTool.OperationName(nameof(SidecarFile.CreateAsync)),
            fileName => SidecarFile.CreateAsync(fileName, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> GetSidecarInfoCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFilesAsync(
            true,
            nameof(SidecarFile.GetInformation),
            fileName => Task.FromResult(SidecarFile.GetInformation(fileName)),
            killToken,
            stopToken
        );

    public static Task<int> UpdateSidecarCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFilesAsync(
            true,
            MediaTool.OperationName(nameof(SidecarFile.UpdateAsync)),
            fileName => SidecarFile.UpdateAsync(fileName, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> RemoveSubtitlesCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFilesAsync(
            true,
            MediaTool.OperationName(nameof(MkvProcess.RemoveSubtitlesAsync)),
            fileName => MkvProcess.RemoveSubtitlesAsync(fileName, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> GetTagMapCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFileListAsync(
            fileList => ProcessDriver.GetTagMapAsync(fileList, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> GetMediaInfoCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFileListAsync(
            fileList => ProcessDriver.GetMediaInfoAsync(fileList, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> TestMediaInfoCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFileListAsync(
            fileList => ProcessDriver.TestMediaInfoAsync(fileList, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> GetToolInfoCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFileListAsync(
            fileList => ProcessDriver.GetToolInfoAsync(fileList, killToken, stopToken),
            killToken,
            stopToken
        );

    public static Task<int> RemoveClosedCaptionsCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        ProcessFilesAsync(
            true,
            MediaTool.OperationName(nameof(MkvProcess.RemoveClosedCaptionsAsync)),
            fileName => MkvProcess.RemoveClosedCaptionsAsync(fileName, killToken, stopToken),
            killToken,
            stopToken
        );

    public static async Task<int> GetVersionInfoCommandAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Creating the program object will report all version information
        if (!await CreateAsync(false, killToken, stopToken))
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Verify tools to get tool version information
        if (!await Tools.VerifyToolsAsync(killToken, stopToken))
        {
            return MakeExitCode(ExitCode.Error);
        }

        // Done
        return MakeExitCode(ExitCode.Success);
    }

    private static bool LoadSettings()
    {
        // Load config settings from JSON
        Log.Information("Loading settings from : {SettingsFile}", Options.SettingsFile);
        if (!File.Exists(Options.SettingsFile))
        {
            Log.Error("Settings file not found : {SettingsFile}", Options.SettingsFile);
            return false;
        }

        try
        {
            // Load the settings file
            ConfigFileJsonSchema config = ConfigFileJsonSchema.OpenAndUpgrade(Options.SettingsFile);

            // Verify the settings
            if (!config.VerifyValues())
            {
                Log.Error(
                    "Settings file contains incorrect or missing values : {FileName}",
                    Options.SettingsFile
                );
                return false;
            }

            // Set the static config
            Config = config;
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            Log.Error("Error opening settings file : {FileName}", Options.SettingsFile);
            return false;
        }
        return true;
    }

    private static async Task<bool> CreateAsync(
        bool verifyTools,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Load config settings from JSON
        if (!LoadSettings())
        {
            return false;
        }

        // Log runtime information
        Log.Logger.LogOverrideContext()
            .Information("Commandline : {Commandline}", Environment.CommandLine);
        Log.Logger.LogOverrideContext()
            .Information("Application Version : {AppVersion}", AssemblyVersion.GetAppVersion());
        Log.Logger.LogOverrideContext()
            .Information(
                "Runtime Version : {RuntimeVersions}",
                AssemblyVersion.GetRuntimeVersion()
            );
        Log.Logger.LogOverrideContext()
            .Information("OS Version : {OsDescription}", RuntimeInformation.OSDescription);

        // Warn if a newer version has been released
        await VerifyLatestVersionAsync(stopToken);
        if (stopToken.IsCancellationRequested)
        {
            return false;
        }

        // Configure thread count for parallel processing
        Options.ThreadCount = Options.Parallel
            ? Options.ThreadCount == 0
                ? Math.Clamp(Environment.ProcessorCount / 2, 1, 4)
                : Math.Clamp(Options.ThreadCount, 1, Environment.ProcessorCount)
            : 1;
        Log.Logger.LogOverrideContext()
            .Information(
                "Parallel Processing: {Parallel} : Thread Count: {ThreadCount}, Processor Count: {ProcessorCount}",
                Options.Parallel,
                Options.ThreadCount,
                Environment.ProcessorCount
            );

        // Verify tools
        if (verifyTools)
        {
            // Upgrade tools if auto update is enabled
            if (
                Config.ToolsOptions.AutoUpdate
                && !await Tools.CheckForNewToolsAsync(killToken, stopToken)
            )
            {
                if (stopToken.IsCancellationRequested)
                {
                    return false;
                }

                // Ignore error, do not stop execution in case of e.g. a site being down
                Log.Error(
                    "Checking for new tools failed but continuing with existing tool versions"
                );
            }

            // Verify tools
            if (!await Tools.VerifyToolsAsync(killToken, stopToken))
            {
                // Error
                return false;
            }
        }

        // Done
        return true;
    }

    private enum ExitCode
    {
        Success = 0,
        Error = 1,
    }
}
