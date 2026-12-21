using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using CliWrap;
using CliWrap.Buffered;

// 7za <command> [<switches>...] <archive_name> [<file_names>...] [<@listfiles...>]

namespace PlexCleaner;

public partial class SevenZip
{
    public partial class Tool : MediaTool
    {
        public override ToolFamily GetToolFamily() => ToolFamily.SevenZip;

        public override ToolType GetToolType() => ToolType.SevenZip;

        protected override string GetToolNameWindows() => "7za.exe";

        protected override string GetToolNameLinux() => "7z";

        protected override string GetSubFolder() =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "x64" : string.Empty;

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

            // "7-Zip (a) 24.09 (x86) : Copyright (c) 1999-2024 Igor Pavlov : 2024-11-29"
            // "7-Zip 24.08 (x64) : Copyright (c) 1999-2024 Igor Pavlov : 2024-08-11"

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
            // Initialize
            MediaToolInfo mediaToolInfo = new(this);

            try
            {
                // Get the latest release version number from github releases
                // https://github.com/ip7z/7zip
                const string repo = "ip7z/7zip";
                string? version = await GetLatestGitHubReleaseAsync(repo, stopToken);
                if (version == null)
                {
                    return null;
                }
                mediaToolInfo.Version = version;

                // Create the filename using the version number
                // remove the . from the version, 23.01 -> 2301
                // 7z2301-extra.7z
                mediaToolInfo.FileName = $"7z{mediaToolInfo.Version.Replace(".", null)}-extra.7z";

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
            // Keep the previous copy of 7zip so we can extract the new copy
            // Extract to a temp location in the root tools folder, then rename to the destination folder
            // Build the versioned folder from the downloaded filename
            // E.g. 7z1805-extra.7z to .\Tools\7z1805-extra
            string extractPath = Tools.CombineToolPath(
                Path.GetFileNameWithoutExtension(updateFile)
            );

            // Extract the update file
            Log.Information("Extracting {UpdateFile} ...", updateFile);
            if (!await UnZipAsync(updateFile, extractPath, killToken, stopToken))
            {
                if (stopToken.IsCancellationRequested)
                {
                    return false;
                }
                Log.Error("Failed to extract archive");
                return false;
            }

            // Delete the tool destination directory
            string toolPath = GetToolFolder();
            if (Directory.Exists(toolPath))
            {
                Directory.Delete(toolPath, true);
            }

            // Rename the folder
            // E.g. 7z1805-extra to .\Tools\7Zip
            Directory.Move(extractPath, toolPath);

            return true;
        }

        public Task<bool> UnZipAsync(
            string inputFile,
            string outputFolder,
            CancellationToken killToken,
            CancellationToken stopToken
        ) => UnZipAsync(GetBuilder(), inputFile, outputFolder, killToken, stopToken);

        public async Task<bool> UnZipAsync(
            IGlobalOptions options,
            string inputFile,
            string outputFolder,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Build commandline
            Command command = options
                .GlobalOptions(options => options.Add("x").Add("-aoa").Add("-spe").Add("-y"))
                .InputOptions(options => options.InputFile(inputFile))
                .OutputOptions(options => options.OutputFolder(outputFolder))
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(command, killToken, stopToken);
            return result != null
                && (result.ExitCode == 0 || LogFailedResult(result, inputFile, stopToken));
        }

        public async Task<bool> BootstrapDownloadAsync(
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Make sure that the Tools folder exists
            Debug.Assert(RuntimeInformation.IsOSPlatform(OSPlatform.Windows));
            if (!Directory.Exists(Tools.GetToolsRoot()))
            {
                Log.Warning("Creating missing Tools folder : {ToolsRoot}", Tools.GetToolsRoot());
                _ = Directory.CreateDirectory(Tools.GetToolsRoot());
            }

            // Download 7zr.exe in the tools root folder
            // https://www.7-zip.org/a/7zr.exe
            Log.Information("Downloading \"7zr.exe\" ...");
            string sevenZr = Tools.CombineToolPath("7zr.exe");
            if (
                !await Tools.DownloadFileAsync(
                    new Uri("https://www.7-zip.org/a/7zr.exe"),
                    sevenZr,
                    stopToken
                )
            )
            {
                return false;
            }

            // Get the latest version of 7z
            MediaToolInfo? mediaToolInfo = await GetLatestVersionWindowsAsync(stopToken);
            if (mediaToolInfo == null)
            {
                return false;
            }

            // Download the latest version in the tools root folder
            Log.Information("Downloading {FileName} ...", mediaToolInfo.FileName);
            string updateFile = Tools.CombineToolPath(mediaToolInfo.FileName);
            if (!await Tools.DownloadFileAsync(new Uri(mediaToolInfo.Url), updateFile, stopToken))
            {
                return false;
            }

            // Follow the pattern from UpdateAsync()

            // Use 7zr.exe to extract the archive to the tools folder
            Log.Information("Extracting {UpdateFile} ...", updateFile);
            string extractPath = Tools.CombineToolPath(
                Path.GetFileNameWithoutExtension(updateFile)
            );
            if (
                !await UnZipAsync(
                    Builder.Create(sevenZr),
                    updateFile,
                    extractPath,
                    killToken,
                    stopToken
                )
            )
            {
                if (stopToken.IsCancellationRequested)
                {
                    return false;
                }
                Log.Error("Failed to extract archive");
                return false;
            }

            // Delete the tool destination directory
            string toolPath = GetToolFolder();
            if (Directory.Exists(toolPath))
            {
                Directory.Delete(toolPath, true);
            }

            // Rename the folder
            // E.g. 7z1805-extra to .\Tools\7Zip
            Directory.Move(extractPath, toolPath);

            return true;
        }

        [GeneratedRegex(
            @"7-Zip(?:\s+\(.*?\))?(?:\s+\[\d+\])?\s+(?<version>\d+\.\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Multiline
        )]
        public static partial Regex InstalledVersionRegex();
    }
}
