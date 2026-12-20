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

        public override bool GetInstalledVersion(
            out MediaToolInfo mediaToolInfo,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Get version info
            mediaToolInfo = new MediaToolInfo(this) { FileName = GetToolPath() };
            Command command = Builder.Version(GetToolPath());
            return Execute(command, out BufferedCommandResult result, killToken, stopToken)
                && result.ExitCode == 0
                && FfMpeg.Tool.GetVersion(result.StandardOutput, mediaToolInfo);
        }

        protected override bool GetLatestVersionWindows(out MediaToolInfo mediaToolInfo) =>
            throw new NotImplementedException();

        public bool GetPackets(
            Command command,
            Func<FfMpegToolJsonSchema.Packet, bool> packetFunc,
            out string error,
            CancellationToken killToken,
            CancellationToken stopToken,
            [CallerMemberName] string operation = ""
        )
        {
            // Run the async worker synchronously; deconstruct so the tuple does not shadow the error out-param
            (bool ok, string packetError) = GetPacketsAsync(
                    command,
                    async packet => await Task.FromResult(packetFunc(packet)),
                    killToken,
                    stopToken,
                    operation
                )
                .GetAwaiter()
                .GetResult();
            error = packetError;
            return ok;
        }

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
                    operation,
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

        public bool GetClosedCaptions(
            string fileName,
            out bool hasClosedCaptions,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Detect EIA-608/CTA-708 closed captions embedded in the video stream
            // analyze_frames decodes frames to surface the stream-level closed_captions flag
            hasClosedCaptions = false;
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
            Metrics.OpStarted();
            bool executed = Execute(
                command,
                false,
                true,
                out BufferedCommandResult result,
                killToken,
                stopToken
            );
            if (!executed)
            {
                Metrics.OpAborted();
                return false;
            }
            Metrics.OpCompleted();
            if (result.ExitCode != 0)
            {
                return LogFailedResult(result, fileName, stopToken);
            }

            // Any video stream reporting closed captions, FromJson throws on malformed output
            try
            {
                FfMpegToolJsonSchema.ClosedCaptionsProbe probe =
                    FfMpegToolJsonSchema.ClosedCaptionsProbe.FromJson(result.StandardOutput);
                hasClosedCaptions = probe.Streams.Any(stream => stream.ClosedCaptions != 0);
            }
            catch (Exception e) when (Log.Logger.LogAndHandle(e))
            {
                return false;
            }
            return true;
        }

        public bool GetStreamTimings(
            string fileName,
            out Dictionary<int, (double Start, double Duration)> timings,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Per-stream start and duration, used to verify a timestamp repair preserved A/V sync
            timings = [];
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default().HideBanner().LogLevelError())
                .FfProbeOptions(options =>
                    options
                        .ShowStreams()
                        .ShowEntries(
                            "stream=index,codec_type,start_time,duration:stream_disposition=attached_pic"
                        )
                        .OutputFormatJson()
                        .InputFile(fileName)
                )
                .Build();

            // Execute command
            if (
                !Execute(
                    command,
                    false,
                    true,
                    out BufferedCommandResult result,
                    killToken,
                    stopToken
                )
            )
            {
                return false;
            }
            if (result.ExitCode != 0)
            {
                return LogFailedResult(result, fileName, stopToken);
            }

            // FromJson throws on malformed output
            try
            {
                timings = FfMpegToolJsonSchema
                    .StreamTimingsProbe.FromJson(result.StandardOutput)
                    .MediaStreamTimings();
            }
            catch (Exception e) when (Log.Logger.LogAndHandle(e))
            {
                return false;
            }
            return true;
        }

        public bool GetAnalysisPackets(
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
            Metrics.OpStarted();
            bool got = GetPackets(command, packetFunc, out string error, killToken, stopToken);
            // GetPackets is false on a non-zero exit where the scan still ran, count completion when it ran (exit 0 or stderr output), not on cancellation or a failure to start
            if (got || !string.IsNullOrEmpty(error))
            {
                Metrics.OpCompleted();
            }
            else
            {
                Metrics.OpAborted();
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

        public bool GetMediaProps(
            string fileName,
            out MediaProps mediaProps,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            mediaProps = null!;
            return GetMediaPropsJson(fileName, out string json, killToken, stopToken)
                && GetMediaPropsFromJson(json, fileName, out mediaProps);
        }

        public bool GetMediaPropsJson(
            string fileName,
            out string json,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Do not use analyze_frames, it would add closed_captions, film_grain, nb_read_frames but forces full decode of every stream

            // Build command line
            json = string.Empty;
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default().HideBanner().LogLevelError())
                .FfProbeOptions(options =>
                    options.ShowStreams().ShowFormat().OutputFormatJson().InputFile(fileName)
                )
                .Build();

            // Execute command
            if (
                !Execute(
                    command,
                    false,
                    true,
                    out BufferedCommandResult result,
                    killToken,
                    stopToken
                )
            )
            {
                return false;
            }
            if (result.ExitCode != 0)
            {
                return LogFailedResult(result, fileName, stopToken);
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
            json = result.StandardOutput;
            return true;
        }

        public static bool GetMediaPropsFromJson(
            string json,
            string fileName,
            out MediaProps mediaProps
        )
        {
            // Populate the MediaProps object from the JSON string
            mediaProps = new MediaProps(ToolType.FfProbe, fileName);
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
                    return false;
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
                return false;
            }
            return true;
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
