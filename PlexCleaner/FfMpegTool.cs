using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CliWrap;
using CliWrap.Buffered;

// https://ffmpeg.org/ffmpeg.html

// ffmpeg [global_options] {[input_file_options] -i input_url} ... {[output_file_options] output_url}

// TODO: When using quickscan select a portion of the middle of the file

namespace PlexCleaner;

public partial class FfMpeg
{
    public const string DefaultVideoOptions = "libx264 -crf 22 -preset medium";
    public const string DefaultAudioOptions = "ac3";

    // Common format tags
    private const string H264Format = "h264";
    private const string H265Format = "hevc";
    private const string MPEG2Format = "mpeg2video";

    // SEI NAL units for EIA-608 and CTA-708 content
    private static readonly List<(string format, int nalunit)> s_sEINalUnitList =
    [
        (H264Format, 6),
        (H265Format, 39),
        (MPEG2Format, 178),
    ];

    public static int GetNalUnit(string format) =>
        // Get SEI NAL unit based on video format
        // H264 = 6, H265/HEVC = 39, MPEG2 = 178
        // Return default(int) if not found
        s_sEINalUnitList
            .FirstOrDefault(item => item.format.Equals(format, StringComparison.OrdinalIgnoreCase))
            .nalunit;

    public partial class Tool : MediaTool
    {
        public override ToolFamily GetToolFamily() => ToolFamily.FfMpeg;

        public override ToolType GetToolType() => ToolType.FfMpeg;

        protected override string GetToolNameWindows() => "ffmpeg.exe";

        protected override string GetToolNameLinux() => "ffmpeg";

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
            return result is { ExitCode: 0 } && GetVersion(result.StandardOutput, mediaToolInfo)
                ? mediaToolInfo
                : null;
        }

        public static bool GetVersion(string text, MediaToolInfo mediaToolInfo)
        {
            // Get file info
            if (File.Exists(mediaToolInfo.FileName))
            {
                FileInfo fileInfo = new(mediaToolInfo.FileName);
                mediaToolInfo.ModifiedTime = fileInfo.LastWriteTimeUtc;
                mediaToolInfo.Size = fileInfo.Length;
            }

            // "ffmpeg version 4.3.1-2020-11-19-full_build-www.gyan.dev Copyright (c) 2000-2020 the FFmpeg developers"
            // "ffmpeg version 4.3.1-1ubuntu0~20.04.sav1 Copyright (c) 2000-2020 the FFmpeg developers"
            // "ffprobe version 7.1.1-full_build-www.gyan.dev Copyright (c) 2007-2025 the FFmpeg developers"
            // "ffprobe version 5.1.6-0+deb12u1 Copyright (c) 2007-2024 the FFmpeg developers"
            // "ffmpeg version N-121061-g0123456789 Copyright (c) 2000-2025 the FFmpeg developers"

            // Parse version
            string[] lines = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Match match = InstalledVersionRegex().Match(lines[0]);
            if (!match.Success)
            {
                match = BuildVersionRegex().Match(lines[0]);
            }
            Debug.Assert(match.Success);
            mediaToolInfo.Version = match.Groups["version"].Value;
            return true;
        }

        protected override async Task<MediaToolInfo?> GetLatestVersionWindowsAsync(
            CancellationToken stopToken
        )
        {
            MediaToolInfo mediaToolInfo = new(this);
            try
            {
                // Get the latest release version number from github releases
                // https://github.com/GyanD/codexffmpeg
                const string repo = "GyanD/codexffmpeg";
                string? version = await GetLatestGitHubReleaseAsync(repo, stopToken);
                if (version == null)
                {
                    return null;
                }
                mediaToolInfo.Version = version;

                // Create the filename using the version number
                // ffmpeg-6.0-full_build.7z
                mediaToolInfo.FileName = $"ffmpeg-{mediaToolInfo.Version}-full_build.7z";

                // Get the GitHub download Uri
                mediaToolInfo.Url = GitHubRelease.GetDownloadUri(
                    repo,
                    mediaToolInfo.Version,
                    mediaToolInfo.FileName
                );
            }
            catch (Exception e)
                when (Log.Logger.LogAndHandle(
                        e,
                        OperationName(nameof(GetLatestVersionWindowsAsync))
                    )
                )
            {
                return null;
            }
            return mediaToolInfo;
        }

        public override async Task<bool> UpdateAsync(
            string updateFile,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // FfMpeg archives have versioned folders in the zip file
            // The 7Zip -spe option does not work for zip files
            // https://sourceforge.net/p/sevenzip/discussion/45798/thread/8cb61347/
            // We need to extract to the root tools folder, that will create a subdir, then rename to the destination folder
            string extractPath = Tools.GetToolsRoot();

            // Extract the update file
            Log.Information("Extracting {UpdateFile} ...", updateFile);
            if (!await Tools.SevenZip.UnZipAsync(updateFile, extractPath, killToken, stopToken))
            {
                return false;
            }

            // Delete the tool destination directory
            string toolPath = GetToolFolder();
            if (Directory.Exists(toolPath))
            {
                Directory.Delete(toolPath, true);
            }

            // Build the versioned out folder from the downloaded filename
            // E.g. ffmpeg-3.4-win64-static.zip to .\Tools\FFmpeg\ffmpeg-3.4-win64-static
            extractPath = Tools.CombineToolPath(Path.GetFileNameWithoutExtension(updateFile));

            // Rename the extract folder to the tool folder
            // E.g. ffmpeg-3.4-win64-static to .\Tools\FFMpeg
            Directory.Move(extractPath, toolPath);

            return true;
        }

        internal static Command GetVerifyMediaCommand(string toolPath, string fileName) =>
            Builder
                .Create(toolPath)
                // Exit on error
                .GlobalOptions(options => options.Default().ExitOnError())
                .InputOptions(options => options.Default().QuickScan().InputFile(fileName))
                // The default 1/framerate encoder time base rounds close frames onto one tick, a false non-monotonic DTS
                // The demuxer time base keeps decoded timestamps at native precision, so only a real repeat is reported
                .OutputOptions(options =>
                    options.Default().EncoderTimeBaseVideo("demux").NullOutput()
                )
                .Build();

        // FFmpeg exits 255 once it handles a signal
        // FFmpeg exits an error as its negative code cut to a byte, such as 183 for invalid data
        // A rare error that also exits 255 reads as a signal
        protected internal override bool EndedBySignal(int exitCode) =>
            base.EndedBySignal(exitCode) || (!OperatingSystem.IsWindows() && exitCode == 255);

        public async Task<VerifyResult> VerifyMediaAsync(
            string fileName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            Command command = GetVerifyMediaCommand(GetToolPath(), fileName);

            // Execute command: ffmpeg can exit 0 yet report stream errors on stderr
            // Classify stderr line by line as it streams to keep memory bounded, e.g. non-monotonic-DTS file emits a warning per packet
            VerifyClassifier.Accumulator classifier = new();
            Metrics.OpStarted();
            if (
                await ExecuteStreamStdErrAsync(command, classifier.Add, killToken, stopToken)
                is not { } exitCode
            )
            {
                // Process could not run
                Metrics.OpAborted();
                return VerifyResult.ToolError;
            }
            Metrics.OpCompleted();

            // A non-zero exit is always a failure, fail closed even if stderr shows only the timestamp warning
            VerifyResult verifyResult = classifier.Result;
            if (exitCode != 0)
            {
                verifyResult = VerifyResult.DecodeError;
            }
            if (EndedBySignal(exitCode))
            {
                ToolErrorScope.RecordSignal();
            }
            if (verifyResult == VerifyResult.DecodeError)
            {
                _ = LogFailedExecution(
                    exitCode,
                    CleanForLog(string.Join(" | ", classifier.Errors)),
                    fileName,
                    nameof(VerifyMediaAsync),
                    stopToken
                );
            }
            return verifyResult;
        }

        public Task<bool> ReMuxToMkvAsync(
            string inputName,
            string outputName,
            CancellationToken killToken,
            CancellationToken stopToken
        ) => ReMuxToFormatAsync(inputName, outputName, "matroska", killToken, stopToken);

        public async Task<bool> ReMuxToFormatAsync(
            string inputName,
            string outputName,
            string format,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Delete output file
            File.Delete(outputName);

            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options => options.Default().InputFile(inputName))
                .OutputOptions(options =>
                    options.MapAllCodecCopy().Default().Format(format).OutputFile(outputName)
                )
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                true,
                true,
                killToken,
                stopToken
            );
            return result != null
                && (result.ExitCode == 0 || LogFailedResult(result, inputName, stopToken));
        }

        internal static (string InputMap, string OutputMap) CreateTrackArgs(
            SelectMediaProps selectMediaProps
        )
        {
            // TODO: Add to builder

            // Verify correct media type
            Debug.Assert(selectMediaProps.Selected.Parser == ToolType.FfProbe);
            Debug.Assert(selectMediaProps.NotSelected.Parser == ToolType.FfProbe);

            // Create a list of all the tracks ordered by Id
            List<TrackProps> trackList = selectMediaProps.GetTrackList();

            // Create the input map using all tracks referenced by id
            // https://trac.ffmpeg.org/wiki/Map
            StringBuilder sb = new();
            trackList.ForEach(item =>
                sb.Append(CultureInfo.InvariantCulture, $"-map 0:{item.Id} ")
            );
            string inputMap = sb.ToString().Trim();

            // Create the output map using the same order as the input map
            // Output tracks are referenced by the track type relative index
            // http://ffmpeg.org/ffmpeg.html#Stream-specifiers
            _ = sb.Clear();
            int videoIndex = 0;
            int audioIndex = 0;
            int subtitleIndex = 0;
            foreach (TrackProps trackProps in trackList)
            {
                // Copy or encode
                _ = trackProps switch
                {
                    VideoProps videoProps => sb.Append(
                        videoProps.Actions.HasFlag(TrackProps.ActionsType.ReEncode)
                            ? $"-c:v:{videoIndex++} {Program.Config.ConvertOptions.FfMpegOptions.Video} "
                            : $"-c:v:{videoIndex++} copy "
                    ),
                    AudioProps audioProps => sb.Append(
                        audioProps.Actions.HasFlag(TrackProps.ActionsType.ReEncode)
                            ? $"-c:a:{audioIndex++} {Program.Config.ConvertOptions.FfMpegOptions.Audio} "
                            : $"-c:a:{audioIndex++} copy "
                    ),
                    SubtitleProps => sb.Append(
                        CultureInfo.InvariantCulture,
                        $"-c:s:{subtitleIndex++} copy "
                    ),
                    _ => throw new NotImplementedException(),
                };
            }
            string outputMap = sb.ToString().Trim();
            return (inputMap, outputMap);
        }

        // Parse an ffmpeg -progress line to a fraction, or null. out_time_us and out_time_ms are microseconds.
        internal static double? ParseProgressFraction(string line, long durationUs)
        {
            int separator = line.IndexOf('=');
            if (separator <= 0)
            {
                return null;
            }
            string value = line[(separator + 1)..];
            return line[..separator] switch
            {
                "progress" when value == "end" => 1.0,
                "out_time_us"
                or "out_time_ms"
                    when durationUs > 0
                        && long.TryParse(value, CultureInfo.InvariantCulture, out long microseconds)
                        && microseconds > 0 => (double)microseconds / durationUs,
                _ => null,
            };
        }

        public async Task<bool> ConvertToMkvAsync(
            string inputName,
            SelectMediaProps? selectMediaProps,
            string outputName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            if (selectMediaProps == null)
            {
                // No track selection, use default conversion
                return await ConvertToMkvAsync(inputName, outputName, killToken, stopToken);
            }

            // Delete output file
            File.Delete(outputName);

            // Create an input and output ignore or copy or convert track map
            // Selected has the ReEncode action
            // NotSelected is copied
            (string inputMap, string outputMap) = CreateTrackArgs(selectMediaProps);

            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options =>
                    options.Default().Add(Program.Config.ConvertOptions.FfMpegOptions.Global)
                )
                .InputOptions(options => options.Default().TestSnippets().InputFile(inputName))
                .OutputOptions(options =>
                    options
                        .Add(inputMap)
                        .Add(outputMap)
                        .Default()
                        .FormatMatroska()
                        .OutputFile(outputName)
                )
                .Build();

            // Execute command
            Metrics.OpStarted();
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                true,
                true,
                killToken,
                stopToken
            );
            if (result == null)
            {
                Metrics.OpAborted();
                return false;
            }
            Metrics.OpCompleted();
            return result.ExitCode == 0 || LogFailedResult(result, inputName, stopToken);
        }

        public async Task<bool> ConvertToMkvAsync(
            string inputName,
            string outputName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Delete output file
            File.Delete(outputName);

            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options =>
                    options.Default().Add(Program.Config.ConvertOptions.FfMpegOptions.Global)
                )
                .InputOptions(options => options.Default().TestSnippets().InputFile(inputName))
                .OutputOptions(options =>
                    options
                        .MapAll()
                        .CodecVideo(Program.Config.ConvertOptions.FfMpegOptions.Video)
                        .CodecAudio(Program.Config.ConvertOptions.FfMpegOptions.Audio)
                        .CodecSubtitle("copy")
                        .Default()
                        .FormatMatroska()
                        .OutputFile(outputName)
                )
                .Build();

            // Execute command
            Metrics.OpStarted();
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                true,
                true,
                killToken,
                stopToken
            );
            if (result == null)
            {
                Metrics.OpAborted();
                return false;
            }
            Metrics.OpCompleted();
            return result.ExitCode == 0 || LogFailedResult(result, inputName, stopToken);
        }

        public async Task<bool> SetTimestampsAsync(
            string inputName,
            string outputName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Losslessly rewrite audio packet timestamps to be strictly monotonic using the setts bitstream filter
            // https://ffmpeg.org/ffmpeg-bitstream-filters.html#setts
            // Audio only, the expression forces PTS monotonic which is safe where PTS equals DTS, applying
            // it to video would reorder B-frames, a video-only DTS break instead fails the caller's re-verify

            // Delete output file
            File.Delete(outputName);

            // Build command line, the escaped comma separates the setts option arguments
            // No TestSnippets: this lossless stream-copy repair must produce the full file so the
            // byte-identical gate and re-verify validate the whole file, not an unrepresentative snippet
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options => options.Default().InputFile(inputName))
                .OutputOptions(options =>
                    options
                        .MapAllCodecCopy()
                        .BitstreamFilterAudio(
                            "\"setts=pts=max(PTS\\,PREV_OUTPTS+1):dts=max(DTS\\,PREV_OUTDTS+1)\""
                        )
                        .Default()
                        .FormatMatroska()
                        .OutputFile(outputName)
                )
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                true,
                true,
                killToken,
                stopToken
            );
            return result != null
                && (result.ExitCode == 0 || LogFailedResult(result, inputName, stopToken));
        }

        public async Task<Dictionary<int, string>?> GetStreamHashesAsync(
            string fileName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Streamhash muxer hashes payload only, not timestamps, so an identical hash proves the repair left the media payload unchanged
            Dictionary<int, string> streamHashes = [];

            // Stream copy the media streams to the streamhash muxer, the MkvMerge pass drops attachments and cover art
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options => options.Default().InputFile(fileName))
                .OutputOptions(options =>
                    options
                        .MapAllCodecCopy()
                        .Map("-0:t")
                        .Map("-0:disp:attached_pic")
                        .Format("streamhash")
                        .Add("-hash")
                        .Add("md5")
                        .Add("-")
                )
                .Build();

            // Execute command, capturing full stdout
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

            // Parse lines of the form "index,type,md5=value"
            foreach (
                string line in result.StandardOutput.Split(
                    '\n',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                )
            )
            {
                string[] parts = line.Split(',', 3);
                if (
                    parts.Length == 3
                    && int.TryParse(parts[0], out int index)
                    && !streamHashes.ContainsKey(index)
                )
                {
                    // Keep type and hash so a stream reorder or payload change is detected
                    streamHashes[index] = $"{parts[1]},{parts[2]}";
                }
            }
            return streamHashes.Count > 0 ? streamHashes : null;
        }

        public async Task<bool> RemoveNalUnitsAsync(
            string inputName,
            int nalUnit,
            string outputName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Remove SEI NAL units e.g. EIA-608 and CTA-708 content
            // https://ffmpeg.org/ffmpeg-bitstream-filters.html#filter_005funits

            // Delete output file
            File.Delete(outputName);

            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options => options.Default().InputFile(inputName))
                .OutputOptions(options =>
                    options
                        .MapAllCodecCopy()
                        .BitstreamFilterVideo($"\"filter_units=remove_types={nalUnit}\"")
                        .Default()
                        .FormatMatroska()
                        .OutputFile(outputName)
                )
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                true,
                true,
                killToken,
                stopToken
            );
            return result != null
                && (result.ExitCode == 0 || LogFailedResult(result, inputName, stopToken));
        }

        private const int DecodeErrorRateExceededExitCode = 69;

        public async Task<(
            bool Success,
            string Text,
            bool DecodeErrorRateExceeded
        )> GetIdetTextAsync(
            string fileName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Use Idet to get frame statistics
            // https://ffmpeg.org/ffmpeg-filters.html#idet

            // Build command line
            Command command = GetBuilder()
                // Leave loglevel at default to get idet output, do not use -loglevel error
                // Counting can report stream errors, keep going, do not use -xerror
                .GlobalOptions(options => options.HideBanner().NoStats().AbortOnEmptyOutput())
                .InputOptions(options => options.Default().InputFile(fileName).QuickScan())
                .OutputOptions(options =>
                    options.NoAudio().NoSubtitles().NoData().VideoFilter("idet").NullOutput()
                )
                .Build();

            // Execute command
            // Every segment's counts are kept, and of the rest, such as a warning per packet, only the last lines
            const int otherLines = 8;
            List<string> counts = [];
            Queue<string> others = [];
            void AddLine(string line)
            {
                if (line.Contains("[Parsed_idet_", StringComparison.Ordinal))
                {
                    counts.Add(line);
                    return;
                }
                others.Enqueue(line);
                if (others.Count > otherLines)
                {
                    _ = others.Dequeue();
                }
            }
            Metrics.OpStarted();
            if (
                await ExecuteStreamStdErrAsync(command, AddLine, killToken, stopToken)
                is not { } exitCode
            )
            {
                Metrics.OpAborted();
                return (false, string.Empty, false);
            }
            Metrics.OpCompleted();
            if (EndedBySignal(exitCode))
            {
                ToolErrorScope.Record();
            }
            string text = string.Join('\n', [.. counts, .. others]);
            if (exitCode == DecodeErrorRateExceededExitCode)
            {
                Log.Warning(
                    "Decode error rate exceeded, skipping interlace detection : {FileName}",
                    fileName
                );
                return (true, text, true);
            }
            return (
                exitCode == 0
                    || LogFailedExecution(
                        exitCode,
                        CleanForLog(string.Join('\n', others)),
                        fileName,
                        nameof(GetIdetTextAsync),
                        stopToken
                    ),
                text,
                false
            );
        }

        [GeneratedRegex(
            @"version\D+(?<version>([0-9]+(\.[0-9]+)+))",
            RegexOptions.IgnoreCase | RegexOptions.Multiline
        )]
        public static partial Regex InstalledVersionRegex();

        // Development builds "N-121061-g0123456789" and "2025-08-25-git-abc-full_build-www.gyan.dev"
        [GeneratedRegex(@"version\s+(?<version>\S+)", RegexOptions.IgnoreCase)]
        public static partial Regex BuildVersionRegex();
    }
}
