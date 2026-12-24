using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Stream;
using CliWrap;
using CliWrap.Buffered;

// https://ffmpeg.org/ffprobe.html

// ffprobe [options] input_url

namespace PlexCleaner;

public partial class FfProbe
{
    public class Tool : MediaTool
    {
        // "Undesirable" tags
        private static readonly List<string> s_undesirableTags = ["statistics"];

        // Skip empty stderr, e.g. a cancelled process, to avoid logging an empty "" line
        internal static void LogErrorOutput(string error)
        {
            if (!string.IsNullOrWhiteSpace(error))
            {
                Log.Error("{Error}", error);
            }
        }

        public override ToolFamily GetToolFamily() => ToolFamily.FfMpeg;

        public override ToolType GetToolType() => ToolType.FfProbe;

        protected override string GetToolNameWindows() => "ffprobe.exe";

        protected override string GetToolNameLinux() => "ffprobe";

        protected override string GetSubFolder() => "bin";

        public IGlobalOptions GetBuilder() => Builder.Create(GetToolPath());

        public override async Task<MediaToolInfo?> GetInstalledVersionAsync(
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Get version info
            MediaToolInfo mediaToolInfo = new(this) { FileName = GetToolPath() };
            Command command = Builder.Version(GetToolPath());
            BufferedCommandResult? result = await ExecuteAsync(command, killToken, stopToken);
            return
                result is { ExitCode: 0 }
                && FfMpeg.Tool.GetVersion(result.StandardOutput, mediaToolInfo)
                ? mediaToolInfo
                : null;
        }

        protected override Task<MediaToolInfo?> GetLatestVersionWindowsAsync(
            CancellationToken stopToken
        ) => throw new NotImplementedException();

        public async Task<(bool result, string error)> GetPacketsAsync(
            Command command,
            Func<FfMpegToolJsonSchema.Packet, Task<bool>> packetFunc,
            CancellationToken killToken,
            CancellationToken stopToken,
            [CallerMemberName] string operation = ""
        )
        {
            int processId = -1;
            long startTimestamp = Stopwatch.GetTimestamp();
            try
            {
                // Pipe target to deserialize JSON packets
                PipeTarget stdOutTarget = PipeTarget.Create(
                    async (stream, cancellationToken) =>
                    {
                        // Read the stream
                        using Utf8JsonAsyncStreamReader jsonStreamReader = new(stream);
                        ArgumentNullException.ThrowIfNull(jsonStreamReader);
                        while (await jsonStreamReader.ReadAsync(cancellationToken))
                        {
                            if (cancellationToken.IsCancellationRequested)
                            {
                                return;
                            }

                            // Read until packets property
                            if (
                                jsonStreamReader.TokenType == JsonTokenType.PropertyName
                                && jsonStreamReader
                                    .GetString()!
                                    .Equals("packets", StringComparison.OrdinalIgnoreCase)
                            )
                            {
                                // Expect array start
                                if (
                                    !await jsonStreamReader.ReadAsync(cancellationToken)
                                    || jsonStreamReader.TokenType != JsonTokenType.StartArray
                                )
                                {
                                    // Unexpected
                                    break;
                                }

                                // Read the packet objects
                                while (await jsonStreamReader.ReadAsync(cancellationToken))
                                {
                                    if (cancellationToken.IsCancellationRequested)
                                    {
                                        return;
                                    }

                                    // Expect object start
                                    if (jsonStreamReader.TokenType != JsonTokenType.StartObject)
                                    {
                                        // Or end of array if empty array
                                        if (jsonStreamReader.TokenType != JsonTokenType.EndArray)
                                        {
                                            break;
                                        }

                                        // Unexpected token
                                        break;
                                    }

                                    // Send packet to delegate
                                    // A false returns means delegate does not want any more packets
                                    FfMpegToolJsonSchema.Packet? packet =
                                        await jsonStreamReader.DeserializeAsync<FfMpegToolJsonSchema.Packet>(
                                            JsonReadOptions,
                                            cancellationToken
                                        );

                                    if (packet == null || !await packetFunc(packet))
                                    {
                                        // Done
                                        break;
                                    }
                                }

                                // Done
                                break;
                            }
                        }
                    }
                );

                // Pipe target to capture standard error
                StringBuilder stdErrBuilder = new();
                PipeTarget stdErrTarget = ToStringSummary(stdErrBuilder);

                // Setup redirection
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

                // Execute command
                CommandResult result = await task;
                if (EndedBySignal(result.ExitCode))
                {
                    ToolErrorScope.Record();
                }
                return (result.ExitCode == 0, stdErrBuilder.ToString().Trim());
            }
            catch (OperationCanceledException)
            {
                RecordCancelledExecution(operation, processId, command.Arguments);
                return (false, string.Empty);
            }
            catch (Exception e) when (Log.Logger.LogAndHandle(e))
            {
                ToolErrorScope.Record();
                return (false, string.Empty);
            }
            finally
            {
                Metrics.RecordToolDuration(
                    GetToolType(),
                    Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds
                );
            }
        }

        public async Task<bool?> GetClosedCaptionsAsync(
            string fileName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Detect EIA-608/CTA-708 closed captions embedded in the video stream
            // analyze_frames decodes frames to surface the stream-level closed_captions flag
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default().HideBanner().LogLevelError())
                .FfProbeOptions(options =>
                    options
                        .SelectStreams("v:0")
                        .AnalyzeFrames()
                        .ReadIntervalFrames(
                            Program.Options.QuickScan ? Program.QuickScanFrameCount : 0
                        )
                        .ShowEntries("stream=closed_captions")
                        .OutputFormatJson()
                        .InputFile(fileName)
                )
                .Build();

            // Execute command
            Metrics.OpStarted(Metrics.Operation.CaptionScan);
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                false,
                true,
                killToken,
                stopToken
            );
            if (result == null)
            {
                Metrics.OpAborted(Metrics.Operation.CaptionScan);
                return null;
            }
            Metrics.OpCompleted(Metrics.Operation.CaptionScan);
            if (result.ExitCode != 0)
            {
                _ = LogFailedResult(result, fileName, stopToken);
                return null;
            }

            // Any video stream reporting closed captions, FromJson throws on malformed output
            try
            {
                FfMpegToolJsonSchema.ClosedCaptionsProbe probe =
                    FfMpegToolJsonSchema.ClosedCaptionsProbe.FromJson(result.StandardOutput);
                return probe.Streams.Any(stream => stream.ClosedCaptions != 0);
            }
            catch (Exception e) when (Log.Logger.LogAndHandle(e))
            {
                return null;
            }
        }

        public async Task<bool> GetAnalysisPacketsAsync(
            string fileName,
            Func<FfMpegToolJsonSchema.Packet, bool> packetFunc,
            bool quickScan,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default().HideBanner().LogLevelError())
                .FfProbeOptions(options =>
                    options
                        .SeekStop(quickScan ? Program.QuickScanTimeSpan : TimeSpan.Zero)
                        .ShowPackets()
                        .OutputFormatJson()
                        .InputFile(fileName)
                )
                .Build();

            // Get packet list
            Metrics.OpStarted(Metrics.Operation.BitrateScan);
            (bool got, string error) = await GetPacketsAsync(
                command,
                packet => Task.FromResult(packetFunc(packet)),
                killToken,
                stopToken
            );
            // GetPacketsAsync is false on a non-zero exit where the scan still ran.
            // Count completion when it ran (exit 0 or stderr output), not on cancellation or a failure to start.
            if (got || !string.IsNullOrEmpty(error))
            {
                Metrics.OpCompleted(Metrics.Operation.BitrateScan);
            }
            else
            {
                Metrics.OpAborted(Metrics.Operation.BitrateScan);
            }
            if (!got)
            {
                if (stopToken.IsCancellationRequested)
                {
                    Log.Warning("Cancelled getting analysis packets : {FileName}", fileName);
                    return false;
                }
                Log.Error("Failed to get analysis packets : {FileName}", fileName);
                LogErrorOutput(error);
                return false;
            }
            return true;
        }

        internal static Command GetVerifySubtitlesCommand(string toolPath, string fileName) =>
            Builder
                .Create(toolPath)
                .GlobalOptions(options => options.Default().HideBanner().LogLevelError())
                // Counting frames decodes the selected tracks
                .FfProbeOptions(options =>
                    options
                        .SeekStop(
                            Program.Options.QuickScan ? Program.QuickScanTimeSpan : TimeSpan.Zero
                        )
                        .SelectStreams("s")
                        .CountFrames()
                        .ShowEntries("stream=index")
                        .InputFile(fileName)
                )
                .Build();

        public async Task<VerifyResult> VerifySubtitlesAsync(
            string fileName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            Command command = GetVerifySubtitlesCommand(GetToolPath(), fileName);
            VerifyClassifier.Accumulator classifier = new(true);
            Metrics.OpStarted(Metrics.Operation.Verify);
            if (
                await ExecuteStreamStdErrAsync(command, classifier.Add, killToken, stopToken)
                is not { } exitCode
            )
            {
                Metrics.OpAborted(Metrics.Operation.Verify);
                return VerifyResult.ToolError;
            }
            Metrics.OpCompleted(Metrics.Operation.Verify);

            // Any other non-zero exit is a file that FfProbe cannot read, which the media verify judges
            VerifyResult verifyResult = classifier.Result;
            if (EndedBySignal(exitCode))
            {
                ToolErrorScope.RecordSignal();
                verifyResult = VerifyResult.SubtitleError;
            }
            if (verifyResult == VerifyResult.SubtitleError)
            {
                _ = LogFailedExecution(
                    exitCode,
                    CleanForLog(string.Join(" | ", classifier.Errors)),
                    fileName,
                    nameof(VerifySubtitlesAsync),
                    stopToken
                );
            }
            return verifyResult;
        }

        public async Task<MediaProps?> GetMediaPropsAsync(
            string fileName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            string? json = await GetMediaPropsJsonAsync(fileName, killToken, stopToken);
            return json == null ? null : GetMediaPropsFromJson(json, fileName);
        }

        public async Task<string?> GetMediaPropsJsonAsync(
            string fileName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Do not use analyze_frames, it would add closed_captions, film_grain, nb_read_frames but forces full decode of every stream

            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default().HideBanner().LogLevelError())
                .FfProbeOptions(options =>
                    options.ShowStreams().ShowFormat().OutputFormatJson().InputFile(fileName)
                )
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                false,
                true,
                killToken,
                stopToken
            );
            if (result == null)
            {
                return null;
            }
            if (result.ExitCode != 0)
            {
                _ = LogFailedResult(result, fileName, stopToken);
                return null;
            }
            string warning = CleanForLog(result.StandardError.Trim());
            if (!string.IsNullOrEmpty(warning))
            {
                Log.Warning(
                    "{ToolType} : Warning getting media info : {Warning} : {FileName}",
                    GetToolType(),
                    warning,
                    fileName
                );
            }

            // Get JSON output
            return result.StandardOutput;
        }

        public static MediaProps? GetMediaPropsFromJson(string json, string fileName)
        {
            // Populate the MediaProps object from the JSON string
            MediaProps mediaProps = new(ToolType.FfProbe, fileName);
            try
            {
                // Deserialize
                FfMpegToolJsonSchema.FfProbe ffProbe = FfMpegToolJsonSchema.FfProbe.FromJson(json);
                if (ffProbe.Tracks.Count == 0)
                {
                    Log.Error(
                        "{ToolType} : Container not supported : Container: {Container}, Tracks: {Tracks} : {FileName}",
                        mediaProps.Parser,
                        ffProbe.Format.FormatName,
                        ffProbe.Tracks.Count,
                        fileName
                    );
                    return null;
                }

                // Container type
                mediaProps.Container = ffProbe.Format.FormatName;

                // Tracks
                foreach (FfMpegToolJsonSchema.Track track in ffProbe.Tracks)
                {
                    // Process by track type
                    switch (track.CodecType.ToLowerInvariant())
                    {
                        case "video":
                            VideoProps videoProps = new(mediaProps);
                            if (videoProps.Create(track))
                            {
                                mediaProps.Video.Add(videoProps);
                            }
                            break;
                        case "audio":
                            AudioProps audioProps = new(mediaProps);
                            if (audioProps.Create(track))
                            {
                                mediaProps.Audio.Add(audioProps);
                            }
                            break;
                        case "subtitle":
                            SubtitleProps subtitleProps = new(mediaProps);
                            if (subtitleProps.Create(track))
                            {
                                mediaProps.Subtitle.Add(subtitleProps);
                            }
                            break;
                        default:
                            Log.Warning(
                                "{Parser} : Unknown track type : {CodecType} : {FileName}",
                                mediaProps.Parser,
                                track.CodecType,
                                fileName
                            );
                            break;
                    }
                }

                // Errors, any unsupported tracks
                mediaProps.HasErrors = mediaProps.Unsupported;

                // Unwanted tags
                mediaProps.HasTags = HasUnwantedTags(ffProbe.Format.Tags);

                // Duration in seconds
                mediaProps.Duration = TimeSpan.FromSeconds(ffProbe.Format.Duration);

                // TODO: Chapters
                // TODO: Attachments
            }
            catch (Exception e) when (Log.Logger.LogAndHandle(e))
            {
                return null;
            }
            return mediaProps;
        }

        private static bool HasUnwantedTags(Dictionary<string, string> tags) =>
            // TODO: Find a more reliable method for determining what tags are expected or not

            // Format tags:
            // "encoder": "libebml v1.4.2 + libmatroska v1.6.4",
            // "creation_time": "2022-03-10T12:55:01.000000Z"

            // Stream tags:
            // "language": "eng",
            // "BPS": "4969575",
            // "DURATION": "00:42:30.648000000",
            // "NUMBER_OF_FRAMES": "76434",
            // "NUMBER_OF_BYTES": "1584454580",
            // "_STATISTICS_WRITING_APP": "mkvmerge v61.0.0 ('So') 64-bit",
            // "_STATISTICS_WRITING_DATE_UTC": "2022-03-10 12:55:01",
            // "_STATISTICS_TAGS": "BPS DURATION NUMBER_OF_FRAMES NUMBER_OF_BYTES"

            // Language and title are expected tags
            // Look for undesirable Tags
            tags.Keys.Any(key =>
                s_undesirableTags.Any(tag => tag.Equals(key, StringComparison.OrdinalIgnoreCase))
            );
    }

    public static readonly JsonSerializerOptions JsonReadOptions = new()
    {
        AllowTrailingCommas = true,
        IncludeFields = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
        ReadCommentHandling = JsonCommentHandling.Skip,
        TypeInfoResolver = FfMpegToolJsonContext.Default,
    };
}
