using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using CliWrap;
using CliWrap.Buffered;
using Serilog.Events;

namespace PlexCleaner;

internal abstract partial class MediaTool
{
    internal enum ToolFamily
    {
        None,
        FfMpeg,
        HandBrake,
        MediaInfo,
        MkvToolNix,
        SevenZip,
    }

    internal enum ToolType
    {
        None,
        FfMpeg,
        FfProbe,
        HandBrake,
        MediaInfo,
        MkvMerge,
        MkvPropEdit,
        SevenZip,
        MkvExtract,
    }

    // Default to 2 start lines and 8 end lines
    private const int StartLines = 2;
    private const int StopLines = 8;

    // The tool info must be set during initialization
    // Version information is used in the sidecar tool logic
    public MediaToolInfo Info { get; set; } = null!;

    public abstract ToolFamily GetToolFamily();
    public abstract ToolType GetToolType();

    // Tool binary name
    protected abstract string GetToolNameWindows();
    protected abstract string GetToolNameLinux();

    // Installed version information retrieved from the tool commandline
    public abstract Task<MediaToolInfo?> GetInstalledVersionAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    );

    // Latest downloadable version
    protected abstract Task<MediaToolInfo?> GetLatestVersionWindowsAsync(
        CancellationToken stopToken
    );

    public Version? MinimumVersion => GetMinimum()?.Version;

    // Release date of the minimum version, compared with dated development builds
    public DateOnly? MinimumDate => GetMinimum()?.Date;

    private (Version Version, DateOnly Date)? GetMinimum() =>
        GetToolFamily() switch
        {
            ToolFamily.FfMpeg => (new Version(8, 0), new DateOnly(2025, 8, 22)),
            ToolFamily.HandBrake => (new Version(1, 10, 0), new DateOnly(2025, 8, 9)),
            ToolFamily.MediaInfo => (new Version(25, 7), new DateOnly(2025, 7, 29)),
            ToolFamily.MkvToolNix => (new Version(94, 0), new DateOnly(2025, 7, 27)),
            ToolFamily.SevenZip => (new Version(25, 1), new DateOnly(2025, 8, 3)),
            ToolFamily.None => null,
            _ => null,
        };

    internal enum VersionGate
    {
        Supported,
        Unsupported,
        Unknown,
    }

    // Release versions compare directly, development builds compare by branch or build date
    public static VersionGate CheckVersion(
        string version,
        Version? minimumVersion,
        DateOnly? minimumDate
    )
    {
        if (minimumVersion == null)
        {
            return VersionGate.Supported;
        }

        if (Version.TryParse(version, out Version? parsed))
        {
            return parsed >= minimumVersion ? VersionGate.Supported : VersionGate.Unsupported;
        }

        // A release prefix with a suffix, such as "93.0-12-g1a2b3c4", compares by the prefix
        Match prefix = VersionPrefixRegex().Match(version);
        if (prefix.Success && Version.TryParse(prefix.Groups["version"].Value, out parsed))
        {
            return parsed >= minimumVersion ? VersionGate.Supported : VersionGate.Unsupported;
        }

        // HandBrake nightly "20230223192356-5c2b5d2d0-1.6.x" is a build of the 1.6 branch
        Match branch = HandBrakeBranchRegex().Match(version);
        if (
            branch.Success
            && Version.TryParse($"{branch.Groups["branch"].Value}.0", out Version? branchVersion)
        )
        {
            return branchVersion >= minimumVersion
                ? VersionGate.Supported
                : VersionGate.Unsupported;
        }

        // A build timestamp "20230223192356" or a build date "2025-08-25-git" is compared with the release date
        Match date = BuildDateRegex().Match(version);
        return
            minimumDate != null
            && date.Success
            && DateOnly.TryParseExact(
                date.Groups["date"].Value,
                ["yyyyMMdd", "yyyy-MM-dd"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateOnly buildDate
            )
            ? buildDate >= minimumDate
                ? VersionGate.Supported
                : VersionGate.Unsupported
            : VersionGate.Unknown;
    }

    // An unknown version is taken to be a current git build, so it passes the gate
    public static bool IsSupportedVersion(
        string version,
        Version? minimumVersion,
        DateOnly? minimumDate = null
    ) => CheckVersion(version, minimumVersion, minimumDate) != VersionGate.Unsupported;

    [GeneratedRegex(@"^(?<version>\d+(\.\d+)+)")]
    private static partial Regex VersionPrefixRegex();

    [GeneratedRegex(@"^\d{14}-[0-9a-f]+-(?<branch>\d+\.\d+)\.x$", RegexOptions.IgnoreCase)]
    private static partial Regex HandBrakeBranchRegex();

    [GeneratedRegex(@"^(?<date>\d{8}(?=\d{6}-)|\d{4}-\d{2}-\d{2}(?=-))")]
    private static partial Regex BuildDateRegex();

    // Tool subfolder, e.g. /x64, /bin
    protected virtual string GetSubFolder() => string.Empty;

    // The folder to extract into, it must match the archive's root folder when the archive has one
    protected virtual string GetArchiveFolder(string updateFile) => GetToolFamily().ToString();

    public async Task<bool> UpdateAsync(
        string updateFile,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // A failed extract keeps the installed tool
        // 7-Zip drops the archive's root folder only when the output folder has the same name
        string updatePath = Tools.CombineToolPath(Path.GetFileNameWithoutExtension(updateFile));
        string extractPath = Path.Combine(updatePath, GetArchiveFolder(updateFile));
        DeleteFolder(updatePath);

        try
        {
            // Extract the update file
            Log.Information("Extracting {UpdateFile} ...", updateFile);
            if (!await Tools.SevenZip.UnZipAsync(updateFile, extractPath, killToken, stopToken))
            {
                return false;
            }
            ReplaceToolFolder(extractPath);
            return true;
        }
        finally
        {
            DeleteFolder(updatePath);
        }
    }

    protected void ReplaceToolFolder(string extractPath)
    {
        // A failed move keeps the installed tool, such as when a file in it is in use
        string toolPath = GetToolFolder();
        string previousPath = toolPath + ".previous";
        DeleteFolder(previousPath);
        if (Directory.Exists(toolPath))
        {
            Directory.Move(toolPath, previousPath);
        }
        try
        {
            Directory.Move(extractPath, toolPath);
        }
        catch when (Directory.Exists(previousPath))
        {
            Directory.Move(previousPath, toolPath);
            throw;
        }

        // The next update deletes a folder left here
        if (Directory.Exists(previousPath))
        {
            _ = FileDelete.TryDelete(
                LogEventLevel.Debug,
                "folder",
                "Replaced",
                previousPath,
                path => Directory.Delete(path, true)
            );
        }
    }

    private static void DeleteFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
    }

    public string GetToolName() =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? GetToolNameWindows()
            : GetToolNameLinux();

    public string GetToolPath() =>
        Program.Config.ToolsOptions.UseSystem
            ? GetToolName()
            : Tools.CombineToolPath(GetToolFamily().ToString(), GetSubFolder(), GetToolName());

    protected string GetToolFolder() => Tools.CombineToolPath(GetToolFamily().ToString());

    public Task<MediaToolInfo?> GetLatestVersionAsync(CancellationToken stopToken) =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? GetLatestVersionWindowsAsync(stopToken)
            : throw new NotImplementedException();

    protected Task<string?> GetLatestGitHubReleaseAsync(string repo, CancellationToken stopToken)
    {
        Log.Debug("{Tool} : Getting latest version from GitHub : {Repo}", GetToolFamily(), repo);
        return GitHubRelease.GetLatestReleaseAsync(repo, stopToken);
    }

    // The one function that starts every child tool
    // The kill token ends the tool at once, the stop token asks it to stop and the kill token follows after the kill bound
    protected static CommandTask<CommandResult> RunTool(
        Command command,
        PipeTarget stdOutTarget,
        PipeTarget stdErrTarget,
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        command
            .WithStandardOutputPipe(stdOutTarget)
            .WithStandardErrorPipe(stdErrTarget)
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ConfigureStartInfo, null, killToken, stopToken);

    // A child in a session of its own receives a terminal's signal only through this app, and it does not outlive a killed app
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

    public Task<BufferedCommandResult?> ExecuteAsync(
        Command command,
        CancellationToken killToken,
        CancellationToken stopToken,
        [CallerMemberName] string operation = ""
    ) => ExecuteAsync(command, false, false, killToken, stopToken, operation);

    // Stream carrying tool error text; stderr by default, stdout for the mkvtoolnix tools
    protected virtual string GetErrorOutput(BufferedCommandResult result) => result.StandardError;

    // Signals 1 to 31 exit 129 to 159
    protected internal virtual bool EndedBySignal(int exitCode) =>
        !OperatingSystem.IsWindows() && exitCode is >= 129 and <= 159;

    // MkvMerge names its own text for any failed write, the other tools print the system error
    internal static bool IsDiskFullError(string line) =>
        line.Contains("No space left on device", StringComparison.OrdinalIgnoreCase)
        || line.Contains("The drive may be full", StringComparison.OrdinalIgnoreCase);

    protected bool LogFailedResult(
        BufferedCommandResult result,
        string fileName,
        CancellationToken stopToken,
        [CallerMemberName] string operation = ""
    )
    {
        // ffmpeg can exit 0 yet report a fatal error on stderr (see FfMpegTool), so failures may carry
        // an error summary. Log the summary as its own value with the " : " separator in the template.
        // Folding the separator into a quoted string value instead puts the quote right after the exit
        // code, rendering: ExitCode: 0" : ... instead of the correct ExitCode: 0 : "...".
        // Prefer the stream the tool writes errors to (GetErrorOutput); if it is empty, fall back to the
        // other captured stream so an error on an unexpected stream is still logged.
        string stdErr = result.StandardError.Trim();
        string stdOut = result.StandardOutput.Trim();
        string primary = GetErrorOutput(result).Trim();
        string error =
            !string.IsNullOrEmpty(primary) ? primary
            : !string.IsNullOrEmpty(stdErr) ? stdErr
            : stdOut;
        return LogFailedExecution(
            result.ExitCode,
            CleanForLog(Summarize(error)),
            fileName,
            operation,
            stopToken
        );
    }

    // A logged operation is the step name, without the Async suffix
    internal static string OperationName(string member) =>
        member.EndsWith("Async", StringComparison.Ordinal) ? member[..^"Async".Length] : member;

    protected void RecordCancelledExecution(string operation, int processId, string arguments)
    {
        Log.Warning(
            "Cancelled execution of {ToolType} : {Operation:l} : ProcessId: {ProcessId}, Arguments: {Arguments}",
            GetToolType(),
            OperationName(operation),
            processId,
            arguments
        );
        ToolErrorScope.Record();
    }

    protected bool LogFailedExecution(
        int exitCode,
        string summary,
        string fileName,
        string operation,
        CancellationToken stopToken
    )
    {
        if (stopToken.IsCancellationRequested)
        {
            Log.Warning(
                "Cancelled execution of {ToolType} : {Operation:l} : ExitCode: {ExitCode} : {FileName}",
                GetToolType(),
                OperationName(operation),
                exitCode,
                fileName
            );
        }
        else if (string.IsNullOrEmpty(summary))
        {
            Log.Error(
                "Failed execution of {ToolType} : {Operation:l} : ExitCode: {ExitCode} : {FileName}",
                GetToolType(),
                OperationName(operation),
                exitCode,
                fileName
            );
        }
        else
        {
            Log.Error(
                "Failed execution of {ToolType} : {Operation:l} : ExitCode: {ExitCode} : {Error} : {FileName}",
                GetToolType(),
                OperationName(operation),
                exitCode,
                summary,
                fileName
            );
        }
        return false;
    }

    // Join lines with " | " and drop other control characters so multi-line tool output stays a single structured log value; printable Unicode (e.g. media titles) is preserved
    protected static string CleanForLog(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }
        string joined = text.Trim().ReplaceLineEndings(" | ");
        StringBuilder builder = new(joined.Length);
        foreach (char character in joined)
        {
            _ = builder.Append(char.IsControl(character) ? ' ' : character);
        }
        return builder.ToString().Trim();
    }

    public async Task<BufferedCommandResult?> ExecuteAsync(
        Command command,
        bool stdOutSummary,
        bool stdErrSummary,
        CancellationToken killToken,
        CancellationToken stopToken,
        [CallerMemberName] string operation = ""
    )
    {
        int processId = -1;
        long startTimestamp = Stopwatch.GetTimestamp();
        try
        {
            // A summary can drop the line that names a full disk, so check each line as it arrives
            // Both streams run this at once, so it only ever sets the flag
            bool diskFull = false;
            void CheckLine(string line)
            {
                if (IsDiskFullError(line))
                {
                    diskFull = true;
                }
            }
            StringBuilder stdOutBuilder = new();
            PipeTarget stdOutTarget = stdOutSummary
                ? ToStringSummary(stdOutBuilder, CheckLine)
                : ToStringBuilder(stdOutBuilder, CheckLine);
            StringBuilder stdErrBuilder = new();
            PipeTarget stdErrTarget = stdErrSummary
                ? ToStringSummary(stdErrBuilder, CheckLine)
                : ToStringBuilder(stdErrBuilder, CheckLine);

            CommandTask<CommandResult> task = RunTool(
                command,
                stdOutTarget,
                stdErrTarget,
                killToken,
                stopToken
            );
            processId = task.ProcessId;
            Log.Debug(
                "Executing {ToolType} : {Operation:l} : ProcessId: {ProcessId}, Arguments: {Arguments}",
                GetToolType(),
                OperationName(operation),
                processId,
                command.Arguments
            );

            CommandResult commandResult = await task;
            BufferedCommandResult bufferedCommandResult = new(
                commandResult.ExitCode,
                commandResult.StartTime,
                commandResult.ExitTime,
                stdOutBuilder.ToString(),
                stdErrBuilder.ToString()
            );
            if (EndedBySignal(commandResult.ExitCode) || (commandResult.ExitCode != 0 && diskFull))
            {
                ToolErrorScope.Record();
            }
            return task.Task.IsCompletedSuccessfully ? bufferedCommandResult : null;
        }
        catch (OperationCanceledException)
        {
            RecordCancelledExecution(operation, processId, command.Arguments);
            return null;
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            ToolErrorScope.Record();
            return null;
        }
        finally
        {
            Metrics.RecordToolDuration(
                GetToolType(),
                Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds
            );
        }
    }

    // Classifies stderr line by line as it streams, a non-monotonic DTS file emits a warning per packet
    protected async Task<VerifyResult> ExecuteVerifyAsync(
        Command command,
        string fileName,
        VerifyResult failure,
        CancellationToken killToken,
        CancellationToken stopToken,
        IReadOnlySet<string>? ignoredDecoders = null,
        [CallerMemberName] string operation = ""
    )
    {
        VerifyClassifier.Accumulator classifier = new(failure, ignoredDecoders);
        Metrics.OpStarted(Metrics.Operation.Verify);
        if (
            await ExecuteStreamStdErrAsync(
                command,
                classifier.Add,
                killToken,
                stopToken,
                operation: operation
            )
            is not { } exitCode
        )
        {
            // Process could not run
            Metrics.OpAborted(Metrics.Operation.Verify);
            return VerifyResult.ToolError;
        }
        Metrics.OpCompleted(Metrics.Operation.Verify);

        bool signal = EndedBySignal(exitCode);
        if (signal)
        {
            ToolErrorScope.RecordSignal();
        }

        // A non-zero exit is always a failure, fail closed even if stderr shows only the timestamp warning
        VerifyResult verifyResult = exitCode == 0 ? classifier.Result : failure;
        if (!signal && classifier.IsUnknownContainer)
        {
            // The remux judges a file that FfProbe cannot open
            verifyResult = VerifyResult.Clean;
        }
        else if (failure != VerifyResult.DecodeError && exitCode != 0 && !classifier.HasErrors)
        {
            // FfProbe exits clean on damage in media it can open, so this run says nothing about the file
            verifyResult = VerifyResult.ToolError;
            if (!signal)
            {
                ToolErrorScope.Record();
            }
        }
        if (verifyResult == failure || exitCode != 0)
        {
            _ = LogFailedExecution(
                exitCode,
                CleanForLog(classifier.Summary),
                fileName,
                operation,
                stopToken
            );
        }
        return verifyResult;
    }

    public async Task<int?> ExecuteStreamStdErrAsync(
        Command command,
        Action<string> lineAction,
        CancellationToken killToken,
        CancellationToken stopToken,
        PipeTarget? stdOutTarget = null,
        [CallerMemberName] string operation = ""
    )
    {
        int processId = -1;
        long startTimestamp = Stopwatch.GetTimestamp();
        try
        {
            // Stream stderr line by line to the caller instead of buffering it
            PipeTarget stdErrTarget = PipeTarget.Create(
                async (stream, cancellationToken) =>
                {
                    using StreamReader reader = new(stream, Encoding.Default, false, 1024, true);
                    while (await reader.ReadLineAsync(cancellationToken) is { } line)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            return;
                        }
                        lineAction(line);
                    }
                }
            );

            // PipeTarget.Null closes the pipe, and a tool that then writes to it fails
            CommandTask<CommandResult> task = RunTool(
                command,
                stdOutTarget ?? PipeTarget.ToStream(Stream.Null),
                stdErrTarget,
                killToken,
                stopToken
            );
            processId = task.ProcessId;
            Log.Debug(
                "Executing {ToolType} : {Operation:l} : ProcessId: {ProcessId}, Arguments: {Arguments}",
                GetToolType(),
                OperationName(operation),
                processId,
                command.Arguments
            );

            CommandResult commandResult = await task;
            return task.Task.IsCompletedSuccessfully ? commandResult.ExitCode : null;
        }
        catch (OperationCanceledException)
        {
            RecordCancelledExecution(operation, processId, command.Arguments);
            return null;
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            ToolErrorScope.Record();
            return null;
        }
        finally
        {
            Metrics.RecordToolDuration(
                GetToolType(),
                Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds
            );
        }
    }

    public static PipeTarget ToStringBuilder(
        StringBuilder stringBuilder,
        Action<string>? lineAction = null
    ) =>
        PipeTarget.Create(
            async (stream, cancellationToken) =>
            {
                using StreamReader reader = new(
                    stream,
                    Encoding.Default,
                    false,
                    // BufferSizes.StreamReader
                    1024,
                    true
                );

                // Compare with CLiWrap.PipeTarget.ToStringBuilder() that reads character by character

                while (await reader.ReadLineAsync(cancellationToken) is { } line)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                    lineAction?.Invoke(line);
                    _ = stringBuilder.AppendLine(line);
                }
            }
        );

    public static PipeTarget ToStringSummary(
        StringBuilder stringBuilder,
        Action<string>? lineAction = null
    ) =>
        PipeTarget.Create(
            async (stream, cancellationToken) =>
            {
                using StreamReader streamReader = new(
                    stream,
                    Encoding.Default,
                    false,
                    // BufferSizes.StreamReader
                    1024,
                    true
                );

                List<string> stringList = [];
                while (await streamReader.ReadLineAsync(cancellationToken) is { } line)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    lineAction?.Invoke(line);
                    AddSummaryLine(stringList, line);
                }
                stringList.ForEach(item => stringBuilder.AppendLine(item));
            }
        );

    // Keeps the start lines and the latest end lines
    protected static void AddSummaryLine(List<string> lines, string line)
    {
        if (lines.Count == StartLines + StopLines)
        {
            lines.RemoveAt(StartLines);
        }
        lines.Add(line);
    }

    public static string Summarize(string text)
    {
        StringBuilder stringBuilder = new();
        using StringReader stringReader = new(text);
        List<string> stringList = [];
        while (stringReader.ReadLine() is { } line)
        {
            AddSummaryLine(stringList, line);
        }
        stringList.ForEach(item => stringBuilder.AppendLine(item));
        return stringBuilder.ToString();
    }
}
