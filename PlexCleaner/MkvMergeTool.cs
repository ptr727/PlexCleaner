using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CliWrap;
using CliWrap.Buffered;
using ptr727.Utilities;

// https://mkvtoolnix.download/doc/mkvmerge.html

// mkvmerge [global options] {-o out} [options1] {file1} [[options2] {file2}] [@options-file.json]

// https://codeberg.org/mbunkus/mkvtoolnix/wiki/About-track-UIDs,-track-numbers-and-track-IDs

// Error output goes to stdout not stderr

namespace PlexCleaner;

internal partial class MkvMerge
{
    internal partial class Tool : MediaTool
    {
        public override ToolFamily GetToolFamily() => ToolFamily.MkvToolNix;

        public override ToolType GetToolType() => ToolType.MkvMerge;

        protected override string GetToolNameWindows() => "mkvmerge.exe";

        protected override string GetToolNameLinux() => "mkvmerge";

        public IGlobalOptions GetBuilder() => Builder.Create(GetToolPath());

        // mkvmerge reports errors on stdout, not stderr
        protected override string GetErrorOutput(BufferedCommandResult result) =>
            result.StandardOutput;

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

            // "mkvmerge v51.0.0 ('I Wish') 64-bit"
            // "mkvpropedit v92.0 ('Everglow') 64-bit"

            // Parse version
            string[] lines = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Match match = InstalledVersionRegex().Match(lines[0]);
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
                // Download latest release file
                // https://mkvtoolnix.download/latest-release.json
                const string uri = "https://mkvtoolnix.download/latest-release.json";
                Log.Debug("{Tool} : Reading latest version from : {Uri}", GetToolFamily(), uri);
                (bool success, string json) = await Download.DownloadStringAsync(
                    new Uri(uri),
                    stopToken
                );
                if (!success)
                {
                    return null;
                }

                // Get the version number from JSON
                MkvToolJsonSchema.LatestRelease latestRelease =
                    MkvToolJsonSchema.LatestRelease.FromJson(json);
                Debug.Assert(
                    !string.IsNullOrEmpty(latestRelease.MkvToolnixReleases.LatestSource.Version)
                );
                mediaToolInfo.Version = latestRelease.MkvToolnixReleases.LatestSource.Version;

                // Create download URL and the output fileName using the version number
                // E.g. https://mkvtoolnix.download/windows/releases/18.0.0/mkvtoolnix-64-bit-18.0.0.7z
                mediaToolInfo.FileName = $"mkvtoolnix-64-bit-{mediaToolInfo.Version}.7z";
                mediaToolInfo.Url =
                    $"https://mkvtoolnix.download/windows/releases/{mediaToolInfo.Version}/{mediaToolInfo.FileName}";
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                Log.Warning("{Tool} : Cancelled reading latest version", GetToolFamily());
                return null;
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
            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.NormalizeLanguageIetfExtended())
                .InputOptions(options => options.Identify(fileName))
                .OutputOptions(output => output.IdentificationFormatJson())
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
            // Ignore "if (result.StandardError.Length > 0)" pattern, mkv tools only emit to stdout

            // Get JSON from stdout
            return result.StandardOutput;
        }

        public static MediaProps? GetMediaPropsFromJson(string json, string fileName)
        {
            // Populate the MediaProps object from the JSON string
            MediaProps mediaProps = new(ToolType.MkvMerge, fileName);
            try
            {
                // Deserialize
                MkvToolJsonSchema.MkvMerge mkvMerge = MkvToolJsonSchema.MkvMerge.FromJson(json);
                if (!mkvMerge.Container.Supported || mkvMerge.Tracks.Count == 0)
                {
                    Log.Error(
                        "{ToolType} : Container not supported : Container:  {Container}, Tracks: {Tracks} : {FileName}",
                        mediaProps.Parser,
                        mkvMerge.Container.Type,
                        mkvMerge.Tracks.Count,
                        fileName
                    );
                    return null;
                }

                // Container type
                mediaProps.Container = mkvMerge.Container.Type;

                // Tracks
                foreach (MkvToolJsonSchema.Track track in mkvMerge.Tracks)
                {
                    // Process by track type
                    switch (track.Type.ToUpperInvariant())
                    {
                        case "VIDEO":
                            VideoProps videoProps = new(mediaProps);
                            if (videoProps.Create(track))
                            {
                                mediaProps.Video.Add(videoProps);
                            }
                            break;
                        case "AUDIO":
                            AudioProps audioProps = new(mediaProps);
                            if (audioProps.Create(track))
                            {
                                mediaProps.Audio.Add(audioProps);
                            }
                            break;
                        case "SUBTITLES":
                            // Some variants of DVBSUB are not supported by MkvToolNix
                            // https://gitlab.com/mbunkus/mkvtoolnix/-/issues/1648
                            // https://github.com/ietf-wg-cellar/matroska-specification/pull/77/
                            // https://gitlab.com/mbunkus/mkvtoolnix/-/issues/3258
                            // TODO: Reported fixed, to be verified
                            SubtitleProps subtitleProps = new(mediaProps);
                            if (subtitleProps.Create(track))
                            {
                                mediaProps.Subtitle.Add(subtitleProps);
                            }
                            break;
                        default:
                            Log.Warning(
                                "MkvToolJsonSchema : Unknown track type : {TrackType} : {FileName}",
                                track.Type,
                                fileName
                            );
                            break;
                    }
                }

                // Attachments
                mediaProps.Attachments = mkvMerge.Attachments.Count;

                // Chapters
                mediaProps.Chapters = mkvMerge.Chapters.Count;

                // Errors, any unsupported tracks
                mediaProps.HasErrors = mediaProps.Unsupported;

                // Unwanted tags
                mediaProps.HasTags =
                    mkvMerge.GlobalTags.Count > 0
                    || mkvMerge.TrackTags.Count > 0
                    || mediaProps.Attachments > 0
                    || !string.IsNullOrEmpty(mkvMerge.Container.Properties.Title);

                // Duration in nanoseconds
                mediaProps.Duration = TimeSpan.FromSeconds(
                    mkvMerge.Container.Properties.Duration / 1000000.0
                );
            }
            catch (Exception e) when (Log.Logger.LogAndHandle(e))
            {
                return null;
            }
            return mediaProps;
        }

        public async Task<bool> ReMuxToMkvAsync(
            string inputName,
            SelectMediaProps selectMediaProps,
            string outputName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Delete output file
            File.Delete(outputName);

            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options =>
                    options
                        .Default()
                        .SelectTracks(selectMediaProps.Selected)
                        .SetDefaultAndOriginalFlags(selectMediaProps.Selected)
                        .InputFile(inputName)
                )
                .OutputOptions(options => options.OutputFile(outputName))
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                false,
                true,
                killToken,
                stopToken
            );
            return result != null && IsOutputWritten(result, inputName, stopToken);
        }

        public async Task<bool> ReMuxToMkvAsync(
            string inputName,
            string outputName,
            CancellationToken killToken,
            CancellationToken stopToken
        ) => (await ReMuxToMkvCutOffAsync(inputName, outputName, killToken, stopToken)).Success;

        public async Task<(
            bool Success,
            bool InputCutOff,
            bool TextReplaced
        )> ReMuxToMkvCutOffAsync(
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
                .GlobalOptions(options => options.Default())
                .InputOptions(options => options.Default().InputFile(inputName))
                .OutputOptions(options => options.OutputFile(outputName))
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                false,
                true,
                killToken,
                stopToken,
                nameof(ReMuxToMkvAsync)
            );
            return result == null
                ? (false, false, false)
                : (
                    IsOutputWritten(result, inputName, stopToken, nameof(ReMuxToMkvAsync)),
                    IsInputCutOff(result),
                    IsTextReplaced(result)
                );
        }

        public async Task<bool> RemoveSubtitlesAsync(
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
                .GlobalOptions(options => options.Default())
                .InputOptions(options => options.Default().NoSubtitles().InputFile(inputName))
                .OutputOptions(options => options.OutputFile(outputName))
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                false,
                true,
                killToken,
                stopToken
            );
            return result != null && IsOutputWritten(result, inputName, stopToken);
        }

        public async Task<bool> MergeToMkvAsync(
            string sourceOne,
            string sourceTwo,
            MediaProps keepTwo,
            string outputName,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Merge all tracks and the chapters from sourceOne with selected tracks in sourceTwo

            // Verify correct parser type
            Debug.Assert(keepTwo.Parser == ToolType.MkvMerge);

            // Delete output file
            File.Delete(outputName);

            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options =>
                    options
                        .Default()
                        .InputFile(sourceOne)
                        .Default()
                        .NoChapters()
                        .SelectTracks(keepTwo)
                        .InputFile(sourceTwo)
                )
                .OutputOptions(options => options.OutputFile(outputName))
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                false,
                true,
                killToken,
                stopToken
            );
            return result != null && IsOutputWritten(result, sourceOne, stopToken);
        }

        internal static Command GetConvertSubtitlesCommand(
            string toolPath,
            string inputName,
            string outputName,
            IEnumerable<long> convertIds,
            MediaProps? keepProps
        ) =>
            Builder
                .Create(toolPath)
                .GlobalOptions(options => options.Default())
                .InputOptions(options =>
                {
                    _ = options.Default();
                    foreach (long id in convertIds)
                    {
                        _ = options.SubCharset(id, SubtitleText.Windows1252CharSet);
                    }
                    if (keepProps != null)
                    {
                        _ = options.SelectTracks(keepProps).SetDefaultAndOriginalFlags(keepProps);
                    }
                    _ = options.InputFile(inputName);
                })
                .OutputOptions(options => options.OutputFile(outputName))
                .Build();

        public async Task<bool> ConvertSubtitlesAsync(
            string inputName,
            string outputName,
            IEnumerable<long> convertIds,
            MediaProps? keepProps,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            File.Delete(outputName);

            Command command = GetConvertSubtitlesCommand(
                GetToolPath(),
                inputName,
                outputName,
                convertIds,
                keepProps
            );
            BufferedCommandResult? result = await ExecuteAsync(
                command,
                false,
                true,
                killToken,
                stopToken
            );
            return result != null && IsOutputWritten(result, inputName, stopToken);
        }

        // MkvMerge exits 1 when it wrote the output with warnings, such as for a damaged part it left out
        internal bool IsOutputWritten(
            BufferedCommandResult result,
            string fileName,
            CancellationToken stopToken,
            [CallerMemberName] string operation = ""
        )
        {
            if (result.ExitCode is not (0 or 1))
            {
                return LogFailedResult(result, fileName, stopToken, operation);
            }
            bool textReplaced = IsTextReplaced(result);
            if (textReplaced)
            {
                ToolErrorScope.RecordRefusal();
            }
            if (textReplaced || IsInputCutOff(result))
            {
                return LogFailedResult(result, fileName, stopToken, operation);
            }
            if (result.ExitCode == 1)
            {
                string output = GetErrorOutput(result).Trim();
                Log.Warning(
                    "{ToolType} : Warning writing media : {Operation:l} : Lines: {Lines} : {Warning} : {FileName}",
                    GetToolType(),
                    OperationName(operation),
                    output.Split('\n').Length,
                    CleanForLog(Summarize(output)),
                    fileName
                );
            }
            return true;
        }

        // An MP4 file cut off between two samples plays to a clean end, so only the sample table shows the loss
        private bool IsInputCutOff(BufferedCommandResult result) =>
            result.ExitCode == 1
            && GetErrorOutput(result)
                .Contains(
                    "Quicktime/MP4 reader: Could not read chunk number",
                    StringComparison.OrdinalIgnoreCase
                );

        // MkvMerge writes U+FFFD over subtitle text that is not UTF-8
        private bool IsTextReplaced(BufferedCommandResult result) =>
            result.ExitCode == 1
            && GetErrorOutput(result)
                .Contains("contains invalid 8-bit characters", StringComparison.OrdinalIgnoreCase);

        [GeneratedRegex(
            @"([^\s]+)\ v(?<version>.*?)\ \(",
            RegexOptions.IgnoreCase | RegexOptions.Multiline
        )]
        public static partial Regex InstalledVersionRegex();

        [GeneratedRegex(
            @"<latest-source>.*?<version>(?<version>[\d.]+)</version>",
            RegexOptions.IgnoreCase | RegexOptions.Multiline
        )]
        public static partial Regex LatestVersionRegex();
    }
}
