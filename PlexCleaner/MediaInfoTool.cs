using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using CliWrap;
using CliWrap.Buffered;

// http://manpages.ubuntu.com/manpages/zesty/man1/mediainfo.1.html

namespace PlexCleaner;

internal partial class MediaInfo
{
    // Common format tags
    public const string HDR10Format = "SMPTE ST 2086";
    public const string HDR10PlusFormat = "SMPTE ST 2094";
    public const string H264Format = "h264";
    public const string H265Format = "hevc";
    public const string AV1Format = "av1";

    internal partial class Tool : MediaTool
    {
        public override ToolFamily GetToolFamily() => ToolFamily.MediaInfo;

        public override ToolType GetToolType() => ToolType.MediaInfo;

        protected override string GetToolNameWindows() => "mediainfo.exe";

        protected override string GetToolNameLinux() => "mediainfo";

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

            // "MediaInfoLib - v20.09"

            // Parse version
            string[] lines = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Match match = InstalledVersionRegex().Match(lines[1]);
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
                // https://github.com/MediaArea/MediaInfo
                const string repo = "MediaArea/MediaInfo";
                string? version = await GetLatestGitHubReleaseAsync(repo, stopToken);
                if (version == null)
                {
                    return null;
                }
                mediaToolInfo.Version = version;

                // Strip the "v", v23.09 -> 23.09
                Debug.Assert(mediaToolInfo.Version.StartsWith('v', StringComparison.Ordinal));
                mediaToolInfo.Version = mediaToolInfo.Version[1..];

                // Create the filename using the version number
                // MediaInfo_CLI_17.10_Windows_x64.zip
                mediaToolInfo.FileName = $"MediaInfo_CLI_{mediaToolInfo.Version}_Windows_x64.zip";

                // Create the download Uri, binaries are not published on GitHub
                // https://mediaarea.net/download/binary/mediainfo/17.10/MediaInfo_CLI_17.10_Windows_x64.zip
                mediaToolInfo.Url =
                    $"https://mediaarea.net/download/binary/mediainfo/{mediaToolInfo.Version}/{mediaToolInfo.FileName}";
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
                .GlobalOptions(options => options.Default())
                .MediaInfoOptions(options => options.OutputFormatJson().InputFile(fileName))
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
            string json = result.StandardOutput;

            // TODO: No error is returned when the file does not exist
            // https://sourceforge.net/p/mediainfo/bugs/1052/
            // Empty files are around 86 bytes
            // Match size check with ProcessSidecarFile()
            return json.Length >= 100 ? json : null;
        }

        public static MediaProps? GetMediaPropsFromJson(string json, string fileName)
        {
            // Populate the MediaInfo object from the JSON string
            MediaProps mediaProps = new(ToolType.MediaInfo, fileName);
            try
            {
                // Deserialize
                MediaInfoToolJsonSchema.MediaInfo jsonInfo =
                    MediaInfoToolJsonSchema.MediaInfo.FromJson(json);
                if (jsonInfo.Media.Tracks.Count == 0)
                {
                    Log.Error(
                        "{ToolType} : Container not supported : Tracks: {Tracks} : {FileName}",
                        mediaProps.Parser,
                        jsonInfo.Media.Tracks.Count,
                        fileName
                    );
                    return null;
                }

                // Tracks
                foreach (MediaInfoToolJsonSchema.Track track in jsonInfo.Media.Tracks)
                {
                    // Process by track type
                    switch (track.Type.ToUpperInvariant())
                    {
                        case "GENERAL":
                            if (!string.IsNullOrEmpty(track.Duration))
                            {
                                mediaProps.Duration = TimeSpan.FromMicroseconds(
                                    double.Parse(track.Duration, CultureInfo.InvariantCulture)
                                        * 1000000.0
                                );
                            }
                            mediaProps.Container = track.Format;
                            break;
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
                        case "TEXT":
                            SubtitleProps subtitleProps = new(mediaProps);
                            if (subtitleProps.Create(track))
                            {
                                mediaProps.Subtitle.Add(subtitleProps);
                            }
                            break;
                        case "MENU":
                            // TODO: Verify chapters get removed
                            break;
                        case "IMAGE":
                            break;
                        default:
                            Log.Warning(
                                "{Parser} : Unknown track type : {TrackType} : {FileName}",
                                mediaProps.Parser,
                                track.Type,
                                fileName
                            );
                            break;
                    }
                }

                // Errors, any unsupported tracks
                mediaProps.HasErrors = mediaProps.Unsupported;

                // TODO: Tags, look in the Extra field, but not reliable
                // TODO: Chapters
                // TODO: Attachments
            }
            catch (Exception e) when (Log.Logger.LogAndHandle(e))
            {
                return null;
            }
            return mediaProps;
        }

        public static long? ParseSubTrack(string text)
        {
            // Parse the track number
            Match match = TrackRegex().Match(text);
            return match.Success && long.TryParse(match.Groups["id"].Value, out long number)
                ? number
                : null;
        }

        [GeneratedRegex(
            @"MediaInfoLib\ -\ v(?<version>.*)",
            RegexOptions.IgnoreCase | RegexOptions.Multiline
        )]
        public static partial Regex InstalledVersionRegex();

        [GeneratedRegex(@"(?<id>\d+)")]
        public static partial Regex TrackRegex();
    }
}
