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

internal partial class FfMpeg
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

    // FfMpeg logs the decoder name, which differs from the FfProbe codec name for these
    private static readonly List<(string format, string decoder)> s_decoderNameList =
    [
        ("av1", "libdav1d"),
        ("av1", "libaom-av1"),
        ("dts", "dca"),
        ("mp1", "mp1float"),
        ("mp2", "mp2float"),
        ("mp3", "mp3float"),
        ("msmpeg4v3", "msmpeg4"),
    ];

    private static IEnumerable<string> GetDecoderNames(string format) =>
        s_decoderNameList
            .Where(item => item.format.Equals(format, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.decoder)
            .Prepend(format);

    // The decoders that only the other tracks use
    internal static IReadOnlySet<string> GetOtherDecoderNames(
        string format,
        IEnumerable<string> allFormats
    )
    {
        HashSet<string> decoderNames = [.. allFormats.SelectMany(GetDecoderNames)];
        decoderNames.ExceptWith(GetDecoderNames(format));
        return decoderNames;
    }

    // A concealing line names only the decoder, so it names a video track only when one track uses that decoder
    internal static bool IsNamedDamaged(
        TrackProps trackProps,
        IReadOnlyList<TrackProps> allTracks,
        VerifyDamage damage
    ) =>
        damage.Streams.Contains(trackProps.Id)
        || (
            trackProps.Type == TrackProps.TrackType.Video
            && damage.ConcealingDecoders.Any(decoder =>
                GetDecoderNames(trackProps.Format).Contains(decoder, StringComparer.Ordinal)
                && allTracks.Count(item =>
                    GetDecoderNames(item.Format).Contains(decoder, StringComparer.Ordinal)
                ) == 1
            )
        );

    public static int GetNalUnit(string format) =>
        // Get SEI NAL unit based on video format
        // H264 = 6, H265/HEVC = 39, MPEG2 = 178
        // Return default(int) if not found
        s_sEINalUnitList
            .FirstOrDefault(item => item.format.Equals(format, StringComparison.OrdinalIgnoreCase))
            .nalunit;

    internal partial class Tool : MediaTool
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

        // The archive root is named after the archive, such as ffmpeg-6.0-full_build
        protected override string GetArchiveFolder(string updateFile) =>
            Path.GetFileNameWithoutExtension(updateFile);

        // The capital V leaves out cover art
        // Tracks that share an output wait for each other, so FfMpeg holds decoded media in memory until the last one starts
        internal static Command GetVerifyMediaCommand(
            string toolPath,
            string fileName,
            int audioTracks
        ) =>
            GetVerifyCommand(
                toolPath,
                fileName,
                true,
                ["0:V?", .. Enumerable.Range(0, audioTracks).Select(index => $"0:a:{index}")]
            );

        // A track that decodes clean by itself is copied whole, so a quick scan cannot judge it
        internal static Command GetVerifyTrackCommand(
            string toolPath,
            string fileName,
            long trackId
        ) => GetVerifyCommand(toolPath, fileName, false, [$"0:{trackId}"]);

        // VerifyClassifier.ConcealingRegex() says why the run keeps its threads and logs at info level
        private static Command GetVerifyCommand(
            string toolPath,
            string fileName,
            bool quickScan,
            IReadOnlyList<string> maps
        ) =>
            Builder
                .Create(toolPath)
                // Exit on error
                .GlobalOptions(options => options.DefaultLevelInfo().ExitOnError())
                .InputOptions(options =>
                    (quickScan ? options.Default().QuickScan() : options.Default()).InputFile(
                        fileName
                    )
                )
                // The default 1/framerate encoder time base rounds close frames onto one tick, a false non-monotonic DTS
                // The demuxer time base keeps decoded timestamps at native precision, so only a real repeat is reported
                .OutputOptions(options =>
                {
                    foreach (string map in maps)
                    {
                        _ = options.Map(map).Default().EncoderTimeBaseVideo("demux").NullOutput();
                    }
                })
                .Build();

        // FFmpeg exits 255 once it handles a signal
        // FFmpeg exits an error as its negative code cut to a byte, such as 183 for invalid data
        // A rare error that also exits 255 reads as a signal
        protected internal override bool EndedBySignal(int exitCode) =>
            base.EndedBySignal(exitCode) || (!OperatingSystem.IsWindows() && exitCode == 255);

        public async Task<(VerifyResult Result, VerifyDamage Damage)> VerifyMediaAsync(
            string fileName,
            int audioTracks,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            VerifyClassifier.Accumulator classifier = new();
            VerifyResult verifyResult = await ExecuteVerifyAsync(
                GetVerifyMediaCommand(GetToolPath(), fileName, audioTracks),
                fileName,
                classifier,
                killToken,
                stopToken,
                // The other verify runs only read a container or decode one track, which is much faster
                measuresRate: true
            );
            return (verifyResult, classifier.Damage);
        }

        // FfMpeg decodes the start of every track to identify the file, so it also logs the damage of the others
        public Task<VerifyResult> VerifyTrackAsync(
            string fileName,
            TrackProps trackProps,
            IEnumerable<TrackProps> allTracks,
            CancellationToken killToken,
            CancellationToken stopToken
        ) =>
            ExecuteVerifyAsync(
                GetVerifyTrackCommand(GetToolPath(), fileName, trackProps.Id),
                fileName,
                new VerifyClassifier.Accumulator(
                    VerifyResult.DecodeError,
                    GetOtherDecoderNames(trackProps.Format, allTracks.Select(item => item.Format))
                ),
                killToken,
                stopToken
            );

        // Both muxers write the packet bytes as stored
        // An SRT packet has no line end, and two joined packets can read as another encoding
        // The srt muxer puts an ASCII timing line between packets, an ASS or SSA packet starts with a digit
        internal static Command GetReadSubtitleCommand(
            string toolPath,
            string fileName,
            int index,
            string codec
        ) =>
            Builder
                .Create(toolPath)
                // No abort on empty output, since a track can be empty
                .GlobalOptions(options =>
                    options.NoStdIn().LogLevel("level+warning").HideBanner().NoStats()
                )
                .InputOptions(options => options.Default().InputFile(fileName))
                .OutputOptions(options =>
                    options
                        .Map(string.Create(CultureInfo.InvariantCulture, $"0:s:{index}"))
                        .CodecCopy()
                        .Format(codec == "S_TEXT/UTF8" ? "srt" : "data")
                        .OutputFile("pipe:1")
                )
                .Build();

        // The index counts the subtitle tracks only
        // FfMpeg exits 0 after it read a damaged file in part, and only the demuxer lines say so
        public async Task<(byte[] Text, bool Clean)?> ReadSubtitleAsync(
            string fileName,
            int index,
            string codec,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            (byte[] Text, bool Clean)? read = await ReadAsync();
            return read is { Clean: false } ? await ReadAsync() : read;

            async Task<(byte[] Text, bool Clean)?> ReadAsync()
            {
                using MemoryStream output = new();
                VerifyClassifier.Accumulator classifier = new(VerifyResult.ContainerError);
                if (
                    await ExecuteStreamStdErrAsync(
                        GetReadSubtitleCommand(GetToolPath(), fileName, index, codec),
                        classifier.Add,
                        killToken,
                        stopToken,
                        PipeTarget.ToStream(output),
                        nameof(ReadSubtitleAsync)
                    )
                    is not { } exitCode
                )
                {
                    return null;
                }
                if (EndedBySignal(exitCode))
                {
                    ToolErrorScope.RecordSignal();
                }
                bool clean = classifier.Result == VerifyResult.Clean;
                if (exitCode != 0 || !clean)
                {
                    _ = LogFailedExecution(
                        exitCode,
                        CleanForLog(classifier.Summary),
                        fileName,
                        nameof(ReadSubtitleAsync),
                        stopToken
                    );
                }
                return exitCode == 0 ? (output.ToArray(), clean) : null;
            }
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
            int separator = line.IndexOf('=', StringComparison.Ordinal);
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

        // A null selection encodes every video and audio track
        public async Task<bool> ConvertToMkvAsync(
            string inputName,
            SelectMediaProps? selectMediaProps,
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
                    AddEncodeTracks(options, selectMediaProps)
                        .Default()
                        .FormatMatroska()
                        .OutputFile(outputName)
                )
                .Build();

            // Execute command
            using Metrics.RunningOperation running = Metrics.StartOperation(
                Metrics.Operation.ReEncode
            );
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                true,
                true,
                killToken,
                stopToken
            );
            if (result == null)
            {
                return false;
            }
            // Encoding only audio is much faster
            running.Complete(
                result.ExitCode == 0 && selectMediaProps is not { Selected.Video.Count: 0 }
            );
            return result.ExitCode == 0 || LogFailedResult(result, inputName, stopToken);
        }

        private static OutputOptions AddEncodeTracks(
            OutputOptions options,
            SelectMediaProps? selectMediaProps
        )
        {
            if (selectMediaProps == null)
            {
                return options
                    .MapAll()
                    .CodecVideo(Program.Config.ConvertOptions.FfMpegOptions.Video)
                    .CodecAudio(Program.Config.ConvertOptions.FfMpegOptions.Audio)
                    .CodecSubtitle("copy");
            }

            // Selected has the ReEncode action
            // NotSelected is copied
            (string inputMap, string outputMap) = CreateTrackArgs(selectMediaProps);
            return options.Add(inputMap).Add(outputMap);
        }

        // Losslessly rewrite audio packet timestamps to be monotonic using the setts bitstream filter
        // https://ffmpeg.org/ffmpeg-bitstream-filters.html#setts
        // Audio only, since a monotonic PTS is safe where it equals the DTS but would reorder video B-frames
        // The comma inside max() is escaped, since a bare comma starts the next bitstream filter
        // No TestSnippets, so the hash gate and the re-verify judge the whole file
        internal static Command GetSetTimestampsCommand(
            string toolPath,
            string inputName,
            string outputName,
            IReadOnlyDictionary<long, int> audioRepairSteps
        ) =>
            Builder
                .Create(toolPath)
                .GlobalOptions(options => options.Default().CopyTimestamps())
                .InputOptions(options => options.Default().InputFile(inputName))
                .OutputOptions(options =>
                    audioRepairSteps
                        .Aggregate(options.MapAllCodecCopy(), (output, item) =>
                            output.BitstreamFilterStream(
                                item.Key,
                                $"\"setts=pts=max(PTS\\,PREV_OUTPTS+{item.Value}):dts=max(DTS\\,PREV_OUTDTS+{item.Value})\""
                            )
                        )
                        .Default()
                        .FormatMatroska()
                        .OutputFile(outputName)
                )
                .Build();

        public async Task<bool> SetTimestampsAsync(
            string inputName,
            string outputName,
            IReadOnlyDictionary<long, int> audioRepairSteps,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Delete output file
            File.Delete(outputName);

            // Build command line
            Command command = GetSetTimestampsCommand(
                GetToolPath(),
                inputName,
                outputName,
                audioRepairSteps
            );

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

        // https://ffmpeg.org/ffmpeg-filters.html#idet
        // The default intl_thres of 1.04 reads weak combing in progressive video as interlaced
        // Measured with FFmpeg 8.1.2, as multi frame counts of top field first and progressive at 1.04, then at 1.10
        // - A progressive 1080p film source: 317 and 164, then 30 and 451
        // - A real interlaced broadcast: 1069 and 130, then 968 and 231
        // - A generated interlaced clip: 463 and 0, then 459 and 0
        // Higher values lose more real interlaced frames, as the generated clip reads 340 and 94 at 1.50
        // Measure again if FFmpeg changes the filter or its default
        private const string IdetFilter = "idet=intl_thres=1.1";

        internal static Command GetIdetCommand(string toolPath, string fileName) =>
            Builder
                .Create(toolPath)
                // Leave loglevel at default to get idet output, do not use -loglevel error
                // Counting can report stream errors, keep going, do not use -xerror
                .GlobalOptions(options => options.HideBanner().NoStats().AbortOnEmptyOutput())
                .InputOptions(options => options.Default().InputFile(fileName).QuickScan())
                .OutputOptions(options =>
                    options.NoAudio().NoSubtitles().NoData().VideoFilter(IdetFilter).NullOutput()
                )
                .Build();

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
            Command command = GetIdetCommand(GetToolPath(), fileName);

            // Execute command
            // Every segment's counts are kept, and of the rest, such as a warning per packet, only the first and last lines
            List<string> counts = [];
            List<string> others = [];
            void AddLine(string line)
            {
                if (line.Contains("[Parsed_idet_", StringComparison.Ordinal))
                {
                    counts.Add(line);
                    return;
                }
                AddSummaryLine(others, line);
            }
            using Metrics.RunningOperation running = Metrics.StartOperation(
                Metrics.Operation.InterlaceScan
            );
            if (
                await ExecuteStreamStdErrAsync(command, AddLine, killToken, stopToken)
                is not { } exitCode
            )
            {
                return (false, string.Empty, false);
            }
            running.Complete(exitCode == 0);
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
