using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using Serilog.Events;

namespace PlexCleaner;

public class CommandLineOptions
{
    public bool Debug { get; set; }
    public bool LogElevate { get; set; }
    public bool LogClear { get; set; }
    public bool LogAppend { get; set; }
    public bool LogWarning { get; set; }
    public bool Parallel { get; set; }
    public bool PreProcess { get; set; }
    public bool QuickScan { get; set; }
    public bool TestSnippets { get; set; }
    public int ThreadCount { get; set; }
    public LogEventLevel LogLevel { get; set; } = LogEventLevel.Information;
    public List<string> MediaFiles { get; set; } = [];
    public FileInfo? LogFile { get; set; }
    public string ResultsFile { get; set; } = string.Empty;
    public string SchemaFile { get; set; } = string.Empty;
    public string SettingsFile { get; set; } = string.Empty;
    public FileInfo? PluginAssembly { get; set; }
}

public class CommandLineParser
{
    internal CommandLineParser(string[] args, Lifetime lifetime)
    {
        Root = CreateRootCommand(lifetime);
        Result = Root.Parse(args);
    }

    public ParseResult Result { get; init; }
    public bool BypassStartup =>
        Result.Errors.Count > 0
        || Result.CommandResult.Children.Any(symbolResult =>
            symbolResult is OptionResult optionResult
            && s_cliBypassList.Contains(optionResult.Option.Name, StringComparer.OrdinalIgnoreCase)
        );

    private static readonly List<string> s_cliBypassList = ["--help", "--version"];
    private RootCommand Root { get; init; }

    private sealed class CommandHandler(
        Lifetime lifetime,
        Func<Lifetime, CancellationToken, Task<int>> action
    ) : AsynchronousCommandLineAction
    {
        public override Task<int> InvokeAsync(
            ParseResult parseResult,
            CancellationToken cancellationToken = default
        ) => action(lifetime, cancellationToken);
    }

    private readonly Option<LogEventLevel> _logLevelOption = new("--loglevel")
    {
        Description = "Log level: Verbose, Debug, Information, Warning, Error, Fatal",
        HelpName = "level",
        DefaultValueFactory = _ => LogEventLevel.Information,
        Recursive = true,
    };

    private readonly Option<FileInfo?> _logFileOption = new("--logfile")
    {
        Description = "Path to log file",
        HelpName = "filepath",
        Recursive = true,
    };

    private readonly Option<bool> _logClearOption = new("--logclear")
    {
        Description = "Clear the log file before writing (default appends)",
        HelpName = "boolean",
        Recursive = true,
    };

    private readonly Option<bool> _logElevateOption = new("--logelevate")
    {
        Description = "Raise a file's log level to Information after a warning or error",
        HelpName = "boolean",
        Recursive = true,
    };

    private readonly Option<bool> _logAppendOption = new("--logappend")
    {
        Description = "(Deprecated) Appending is now the default, use --logclear to clear",
        HelpName = "boolean",
        Recursive = true,
    };

    private readonly Option<bool> _logWarningOption = new("--logwarning")
    {
        Description =
            "(Deprecated) Use --loglevel Warning (add --logelevate for per-file elevation)",
        HelpName = "boolean",
        Recursive = true,
    };

    private readonly Option<bool> _debugOption = new("--debug")
    {
        Description = "Wait for debugger to attach",
        HelpName = "boolean",
        Recursive = true,
    };

    private readonly Option<string> _schemaFileOption = new("--schemafile")
    {
        Description = "Path to schema file",
        HelpName = "filepath",
        Required = true,
    };

    private readonly Option<string> _resultsFileOption = new("--resultsfile")
    {
        Description = "Path to results file",
        HelpName = "filepath",
    };

    private readonly Option<bool> _testSnippetsOption = new("--testsnippets")
    {
        Description =
            "Shorten re-encoded output to a clip to speed up testing (does not affect remux or copy operations)",
        HelpName = "boolean",
    };

    private readonly Option<bool> _preProcessOption = new("--preprocess")
    {
        Description = "Pre-process all monitored folders",
        HelpName = "boolean",
    };

    private readonly Option<List<string>> _mediaFilesOption = new("--mediafiles")
    {
        Description = "Path to media file or folder",
        HelpName = "filepath",
        Required = true,
    };

    private readonly Option<string> _settingsFileOption = new("--settingsfile")
    {
        Description = "Path to settings file",
        HelpName = "filepath",
        Required = true,
    };

    private readonly Option<bool> _parallelOption = new("--parallel")
    {
        Description = "Enable parallel file processing",
        HelpName = "boolean",
    };

    private readonly Option<int> _threadCountOption = new("--threadcount")
    {
        Description = "Number of threads for parallel file processing",
        HelpName = "integer",
    };

    private readonly Option<bool> _quickScanOption = new("--quickscan")
    {
        Description = "Scan only part of the file",
        HelpName = "boolean",
    };

    // FileInfo with AcceptExistingOnly validates the path exists at parse time, so the plugin loader
    // does not need to re-check it. Both Required and the existence check are gated to non-AOT builds so
    // that under AOT the custom command reaches CustomCommandAsync and emits the non-AOT error.
#if PLUGINS
    private readonly Option<FileInfo> _pluginAssemblyOption = new Option<FileInfo>(
        "--pluginassembly"
    )
    {
        Description = "Path to a plugin assembly implementing IProcessPlugin",
        HelpName = "filepath",
        Required = true,
    }.AcceptExistingOnly();
#else
    private readonly Option<FileInfo> _pluginAssemblyOption = new("--pluginassembly")
    {
        Description = "Path to a plugin assembly implementing IProcessPlugin",
        HelpName = "filepath",
    };
#endif

    private RootCommand CreateRootCommand(Lifetime lifetime)
    {
        RootCommand rootCommand =
        [
            with("Utility to optimize media files for Direct Play in Plex, Emby, Jellyfin, etc."),
        ];

        // Global options
        rootCommand.Options.Add(_logLevelOption);
        rootCommand.Options.Add(_logFileOption);
        rootCommand.Options.Add(_logClearOption);
        rootCommand.Options.Add(_logElevateOption);
        rootCommand.Options.Add(_logAppendOption);
        rootCommand.Options.Add(_logWarningOption);
        rootCommand.Options.Add(_debugOption);

        // Commands
        rootCommand.Subcommands.Add(
            new("defaultsettings")
            {
                Description = "Create default JSON settings file",
                Action = new CommandHandler(lifetime, (_, _) =>
                    Program.DefaultSettingsCommandAsync()
                ),
                Options = { _settingsFileOption },
            }
        );
        rootCommand.Subcommands.Add(
            new("checkfornewtools")
            {
                Description = "Check for and download new tool versions",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.CheckForNewToolsCommandAsync(owner.KillToken, stopToken)
                ),
                Options = { _settingsFileOption },
            }
        );
        rootCommand.Subcommands.Add(
            new("process")
            {
                Description = "Process media files",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.ProcessCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                    _quickScanOption,
                    _resultsFileOption,
                    _testSnippetsOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("monitor")
            {
                Description = "Monitor file changes and process changed files",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.MonitorCommandAsync(owner.Fault, owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                    _quickScanOption,
                    _preProcessOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("verify")
            {
                Description = "Verify media container and stream integrity",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.VerifyCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                    _quickScanOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("remux")
            {
                Description = "Conditionally re-multiplex media files",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.ReMuxCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("reencode")
            {
                Description = "Conditionally re-encode media files",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.ReEncodeCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("deinterlace")
            {
                Description = "Conditionally de-interlace media files",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.DeInterlaceCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                    _quickScanOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("removesubtitles")
            {
                Description = "Remove all subtitle tracks",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.RemoveSubtitlesCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("removeclosedcaptions")
            {
                Description = "Remove all closed caption tracks",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.RemoveClosedCaptionsCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                    _quickScanOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("createsidecar")
            {
                Description = "Create new sidecar files",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.CreateSidecarCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("updatesidecar")
            {
                Description = "Create or update sidecar files",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.UpdateSidecarCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("getsidecarinfo")
            {
                Description = "Print media sidecar information",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.GetSidecarInfoCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("getmediainfo")
            {
                Description = "Print media file information",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.GetMediaInfoCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("gettoolinfo")
            {
                Description = "Print media tool information",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.GetToolInfoCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("gettagmap")
            {
                Description = "Print media tool attribute mappings",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.GetTagMapCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("testmediainfo")
            {
                Description = "Test parsing media tool information",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.TestMediaInfoCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );
        rootCommand.Subcommands.Add(
            new("getversioninfo")
            {
                Description = "Print application and media tool version information",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.GetVersionInfoCommandAsync(owner.KillToken, stopToken)
                ),
                Options = { _settingsFileOption },
            }
        );
        rootCommand.Subcommands.Add(
            new("createschema")
            {
                Description = "Create JSON settings schema file",
                Action = new CommandHandler(lifetime, (_, _) => Program.CreateSchemaCommandAsync()),
                Options = { _schemaFileOption },
            }
        );
        rootCommand.Subcommands.Add(
            new("custom")
            {
                Description = "Process media files using a custom plugin assembly",
                Action = new CommandHandler(lifetime, (owner, stopToken) =>
                    Program.CustomCommandAsync(owner.KillToken, stopToken)
                ),
                Options =
                {
                    _settingsFileOption,
                    _mediaFilesOption,
                    _pluginAssemblyOption,
                    _parallelOption,
                    _threadCountOption,
                },
            }
        );

        return rootCommand;
    }

    public CommandLineOptions Bind()
    {
        CommandLineOptions options = new()
        {
            Debug = Result.GetValue(_debugOption),
            LogLevel = Result.GetValue(_logLevelOption),
            LogElevate = Result.GetValue(_logElevateOption),
            LogClear = Result.GetValue(_logClearOption),
            LogAppend = Result.GetValue(_logAppendOption),
            LogWarning = Result.GetValue(_logWarningOption),
            Parallel = Result.GetValue(_parallelOption),
            PreProcess = Result.GetValue(_preProcessOption),
            QuickScan = Result.GetValue(_quickScanOption),
            TestSnippets = Result.GetValue(_testSnippetsOption),
            ThreadCount = Result.GetValue(_threadCountOption),
            MediaFiles = [.. (Result.GetValue(_mediaFilesOption) ?? []).Select(TrimQuotes)],
            LogFile = Result.GetValue(_logFileOption),
            ResultsFile = Result.GetValue(_resultsFileOption) ?? string.Empty,
            SchemaFile = Result.GetValue(_schemaFileOption) ?? string.Empty,
            SettingsFile = Result.GetValue(_settingsFileOption) ?? string.Empty,
            PluginAssembly = Result.GetValue(_pluginAssemblyOption),
        };

        return options;
    }

    // Outside Windows a name can hold a quote, so only a pair around the whole path is removed
    private static string TrimQuotes(string path) =>
        OperatingSystem.IsWindows() ? path.Trim('"')
        : path.Length > 1 && path.StartsWith('"') && path.EndsWith('"') ? path[1..^1]
        : path;
}
