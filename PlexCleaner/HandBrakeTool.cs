using System.Diagnostics;
using System.Text.RegularExpressions;
using CliWrap;
using CliWrap.Buffered;

// https://handbrake.fr/docs/en/latest/cli/command-line-reference.html

// HandBrakeCLI [options] -i <source> -o <destination>

// TODO: What is an equivalent to ffmpeg -nostats to suppress progress output?
// https://github.com/HandBrake/HandBrake/issues/2000

namespace PlexCleaner;

internal partial class HandBrake
{
    public const string DefaultVideoOptions = "x264 --quality 22 --encoder-preset medium";
    public const string DefaultAudioOptions = "copy --audio-fallback ac3";

    internal partial class Tool : MediaTool
    {
        public override ToolFamily GetToolFamily() => ToolFamily.HandBrake;

        public override ToolType GetToolType() => ToolType.HandBrake;

        protected override string GetToolNameWindows() => "HandBrakeCLI.exe";

        protected override string GetToolNameLinux() => "HandBrakeCLI";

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

            // "HandBrake 1.3.3"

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
                // Get the latest release version number from github releases
                // https://github.com/HandBrake/HandBrake
                const string repo = "HandBrake/HandBrake";
                string? version = await GetLatestGitHubReleaseAsync(repo, stopToken);
                if (version == null)
                {
                    return null;
                }
                mediaToolInfo.Version = version;

                // Create the filename using the version number
                // HandBrakeCLI-1.3.2-win-x86_64.zip
                mediaToolInfo.FileName = $"HandBrakeCLI-{mediaToolInfo.Version}-win-x86_64.zip";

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

        // Parse a HandBrake --json line to a fraction, or null. Progress is 0..1 across scan, work, and mux.
        internal static double? ParseProgressFraction(string line)
        {
            Match match = ProgressRegex().Match(line);
            return
                match.Success
                && double.TryParse(
                    match.Groups[1].Value,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double progress
                )
                ? progress
                : null;
        }

        [GeneratedRegex("\"Progress\":\\s*([0-9.]+)")]
        private static partial Regex ProgressRegex();

        public async Task<bool> ConvertToMkvAsync(
            string inputName,
            string outputName,
            bool deInterlace,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Delete output file
            File.Delete(outputName);

            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options => options.InputFile(inputName).TestSnippets())
                .OutputOptions(options =>
                    options
                        .OutputFile(outputName)
                        .FormatMatroska()
                        .VideoEncoder(Program.Config.ConvertOptions.HandBrakeOptions.Video)
                        .Add(deInterlace, options => options.CombDetect().Decomb())
                        .AllAudio()
                        .AudioEncoder(Program.Config.ConvertOptions.HandBrakeOptions.Audio)
                        .NoSubtitles()
                )
                .Build();

            // Execute command
            Metrics.Operation operation = deInterlace
                ? Metrics.Operation.DeInterlace
                : Metrics.Operation.ReEncode;
            using Metrics.RunningOperation running = Metrics.StartOperation(operation);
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
            running.Complete(result.ExitCode == 0);
            return result.ExitCode == 0 || LogFailedResult(result, inputName, stopToken);
        }

        [GeneratedRegex(
            @"HandBrake\ (?<version>.*)",
            RegexOptions.IgnoreCase | RegexOptions.Multiline
        )]
        public static partial Regex InstalledVersionRegex();
    }
}
