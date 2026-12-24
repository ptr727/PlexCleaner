using System.Diagnostics;
using System.Runtime.InteropServices;
using ptr727.Utilities;

namespace PlexCleaner;

internal static class Tools
{
    // Tool details are populated during VerifyToolsAsync() call
    public static readonly FfMpeg.Tool FfMpeg = new();
    public static readonly FfProbe.Tool FfProbe = new();
    public static readonly MkvMerge.Tool MkvMerge = new();
    public static readonly MkvPropEdit.Tool MkvPropEdit = new();
    public static readonly MediaInfo.Tool MediaInfo = new();
    public static readonly HandBrake.Tool HandBrake = new();
    public static readonly SevenZip.Tool SevenZip = new();

    public static List<MediaTool> GetToolList() =>
        [FfMpeg, FfProbe, MkvMerge, MkvPropEdit, MediaInfo, HandBrake, SevenZip];

    public static List<MediaTool> GetToolFamilyList() =>
        [FfMpeg, MkvMerge, MediaInfo, HandBrake, SevenZip];

    public static async Task<bool> VerifyToolsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Folder tools are not supported on Linux
        if (
            RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            && !Program.Config.ToolsOptions.UseSystem
        )
        {
            Log.Warning(
                "Folder tools are not supported on Linux, forcing 'ToolsOptions:UseSystem' to 'true'"
            );
            Program.Config.ToolsOptions.UseSystem = true;
        }

        // Verify tools populates the tool information
        if (
            Program.Config.ToolsOptions.UseSystem
                ? await VerifySystemToolsAsync(killToken, stopToken)
                : await VerifyFolderToolsAsync(killToken, stopToken)
        )
        {
            GetToolList()
                .ForEach(tool =>
                    Log.Information(
                        "{Tool} : Version: {Version}, Path: {FileName}",
                        tool.GetToolType(),
                        tool.Info.Version,
                        tool.Info.FileName
                    )
                );
            return VerifyToolVersions();
        }
        return false;
    }

    internal static bool VerifyToolVersions()
    {
        List<MediaTool> unsupportedTools = GetToolList()
            .FindAll(tool =>
                MediaTool.CheckVersion(tool.Info.Version, tool.MinimumVersion, tool.MinimumDate)
                == MediaTool.VersionGate.Unsupported
            );
        GetToolList()
            .FindAll(tool =>
                MediaTool.CheckVersion(tool.Info.Version, tool.MinimumVersion, tool.MinimumDate)
                == MediaTool.VersionGate.Unknown
            )
            .ForEach(tool =>
                Log.Warning(
                    "{Tool} version {Version} is not comparable, assuming it meets the minimum supported version {MinimumVersion} released {MinimumDate} : {FileName}",
                    tool.GetToolType(),
                    tool.Info.Version,
                    tool.MinimumVersion,
                    tool.MinimumDate,
                    tool.Info.FileName
                )
            );
        unsupportedTools.ForEach(tool =>
            Log.Error(
                "{Tool} version {Version} is older than the minimum supported version {MinimumVersion} released {MinimumDate} : {FileName}",
                tool.GetToolType(),
                tool.Info.Version,
                tool.MinimumVersion,
                tool.MinimumDate,
                tool.Info.FileName
            )
        );
        return unsupportedTools.Count == 0;
    }

    private static async Task<bool> VerifySystemToolsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Verify each tool
        foreach (MediaTool mediaTool in GetToolList())
        {
            // Query the installed version information
            MediaToolInfo? mediaToolInfo = await mediaTool.GetInstalledVersionAsync(
                killToken,
                stopToken
            );
            if (mediaToolInfo == null)
            {
                if (stopToken.IsCancellationRequested)
                {
                    return false;
                }
                Log.Error(
                    "{Tool} not found : {FileName}",
                    mediaTool.GetToolType(),
                    mediaTool.GetToolPath()
                );
                return false;
            }
            mediaTool.Info = mediaToolInfo;
        }

        return true;
    }

    private static async Task<bool> VerifyFolderToolsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Keep in sync with CheckForNewToolsAsync()

        // Make sure the tools root folder exists
        if (!Directory.Exists(GetToolsRoot()))
        {
            Log.Error("Tools directory not found : {Directory}", GetToolsRoot());
            return false;
        }

        // Look for Tools.json
        string toolsFile = GetToolsJsonPath();
        if (!File.Exists(toolsFile))
        {
            Log.Error("{FileName} not found, run the 'checkfornewtools' command", toolsFile);
            return false;
        }

        try
        {
            // Deserialize and compare the schema version
            ToolInfoJsonSchema toolInfoJson = ToolInfoJsonSchema.FromFile(toolsFile);
            if (toolInfoJson.SchemaVersion != ToolInfoJsonSchema.CurrentSchemaVersion)
            {
                // Upgrade schema
                Log.Error(
                    "Tool JSON schema mismatch : {JsonSchemaVersion} != {CurrentSchemaVersion}, {FileName}",
                    toolInfoJson.SchemaVersion,
                    ToolInfoJsonSchema.CurrentSchemaVersion,
                    toolsFile
                );
                if (!ToolInfoJsonSchema.Upgrade(toolInfoJson))
                {
                    return false;
                }
            }

            // Verify each tool
            foreach (MediaTool mediaTool in GetToolList())
            {
                // Lookup using the tool family
                if (toolInfoJson.GetToolInfo(mediaTool) == null)
                {
                    Log.Error("{Tool} not registered", mediaTool.GetToolType());
                    return false;
                }

                // Make sure the tool exists
                // Query the installed version information
                MediaToolInfo? mediaToolInfo = File.Exists(mediaTool.GetToolPath())
                    ? await mediaTool.GetInstalledVersionAsync(killToken, stopToken)
                    : null;
                if (mediaToolInfo == null)
                {
                    if (stopToken.IsCancellationRequested)
                    {
                        return false;
                    }
                    Log.Error(
                        "{Tool} not found in path {Directory}",
                        mediaTool.GetToolType(),
                        mediaTool.GetToolPath()
                    );
                    return false;
                }
                mediaTool.Info = mediaToolInfo;
            }
        }
        catch (Exception e)
            when (Log.Logger.LogAndHandle(
                    e,
                    MediaTool.OperationName(nameof(VerifyFolderToolsAsync))
                )
            )
        {
            return false;
        }
        return true;
    }

    public static string GetToolsRoot()
    {
        // System tools
        if (Program.Config.ToolsOptions.UseSystem)
        {
            return string.Empty;
        }

        // Process relative or absolute tools path
        if (!Program.Config.ToolsOptions.RootRelative)
        {
            // Return the absolute path
            return Program.Config.ToolsOptions.RootPath;
        }

        // Create the root from the relative directory
        return Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, Program.Config.ToolsOptions.RootPath)
        );
    }

    public static string CombineToolPath(string fileName) =>
        Path.GetFullPath(Path.Combine(GetToolsRoot(), fileName));

    public static string CombineToolPath(string path, string subPath, string fileName) =>
        Path.GetFullPath(Path.Combine(GetToolsRoot(), path, subPath, fileName));

    private static string GetToolsJsonPath() => CombineToolPath("Tools.json");

    public static async Task<bool> CheckForNewToolsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Keep in sync with VerifyFolderToolsAsync()

        // Checking for new tools is only supported on Windows
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Log.Warning("Checking for new tools is only supported on Windows");
            if (Program.Config.ToolsOptions.AutoUpdate)
            {
                Log.Warning("Set 'ToolsOptions:AutoUpdate' to 'false' on non-Windows platforms");
                Program.Config.ToolsOptions.AutoUpdate = false;
            }

            // Nothing to do
            return true;
        }

        // 7-Zip must be installed
        if (!File.Exists(SevenZip.GetToolPath()))
        {
            // Bootstrap the 7-Zip download, only supported on Windows
            Log.Warning(
                "Downloading missing {Tool} ... : {ToolPath}",
                SevenZip.GetToolType(),
                SevenZip.GetToolPath()
            );
            if (!await SevenZip.BootstrapDownloadAsync(killToken, stopToken))
            {
                return false;
            }
            Debug.Assert(File.Exists(SevenZip.GetToolPath()));
        }

        Log.Information("Checking for new tools ...");

        try
        {
            // Read the current tool versions from the JSON file
            string toolsFile = GetToolsJsonPath();
            ToolInfoJsonSchema? toolInfoJson = null;
            if (File.Exists(toolsFile))
            {
                // Deserialize and compare the schema version
                toolInfoJson = ToolInfoJsonSchema.FromFile(toolsFile);
                if (toolInfoJson.SchemaVersion != ToolInfoJsonSchema.CurrentSchemaVersion)
                {
                    // Upgrade Schema
                    Log.Error(
                        "Tool JSON schema mismatch : {JsonSchemaVersion} != {CurrentSchemaVersion}, {FileName}",
                        toolInfoJson.SchemaVersion,
                        ToolInfoJsonSchema.CurrentSchemaVersion,
                        toolsFile
                    );
                    if (!ToolInfoJsonSchema.Upgrade(toolInfoJson))
                    {
                        // Failed to upgrade schema
                        toolInfoJson = null;
                    }
                }
            }

            // Create new schema if not deserialized or upgraded
            toolInfoJson ??= new ToolInfoJsonSchema();

            // Set the last check time
            toolInfoJson.LastCheck = DateTime.UtcNow;

            // Get a list of all tool family types
            List<MediaTool> toolList = GetToolFamilyList();
            foreach (MediaTool mediaTool in toolList)
            {
                // Get the latest version of the tool
                Log.Information("{Tool} : Getting latest version ...", mediaTool.GetToolFamily());
                MediaToolInfo? latestToolInfo = await mediaTool.GetLatestVersionAsync(stopToken);
                if (latestToolInfo == null)
                {
                    if (stopToken.IsCancellationRequested)
                    {
                        return false;
                    }
                    Log.Error("{Tool} : Failed to get latest version", mediaTool.GetToolFamily());
                    return false;
                }

                // Get the URL details
                Log.Debug(
                    "{Tool} : Getting download URI details : {Uri}",
                    mediaTool.GetToolFamily(),
                    latestToolInfo.Url
                );
                if (!await GetUrlInfoAsync(latestToolInfo, stopToken))
                {
                    if (stopToken.IsCancellationRequested)
                    {
                        return false;
                    }
                    Log.Error(
                        "{Tool} : Failed to get download URI details : {Uri}",
                        mediaTool.GetToolFamily(),
                        latestToolInfo.Url
                    );
                    return false;
                }

                // Download and replace the tool if the latest version differs
                if (
                    !await UpdateToolAsync(
                        mediaTool,
                        latestToolInfo,
                        toolInfoJson,
                        toolsFile,
                        killToken,
                        stopToken
                    )
                )
                {
                    return false;
                }

                // Next tool
            }

            // Write updated JSON to file
            ToolInfoJsonSchema.ToFile(toolsFile, toolInfoJson);
        }
        catch (Exception e)
            when (Log.Logger.LogAndHandle(e, MediaTool.OperationName(nameof(CheckForNewToolsAsync)))
            )
        {
            return false;
        }
        return true;
    }

    internal static async Task<bool> UpdateToolAsync(
        MediaTool mediaTool,
        MediaToolInfo latestToolInfo,
        ToolInfoJsonSchema toolInfoJson,
        string toolsFile,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Compare the latest version with the current version, registered by tool family
        MediaToolInfo? jsonToolInfo = toolInfoJson.GetToolInfo(mediaTool);
        jsonToolInfo?.WriteLine("Current Version");
        latestToolInfo.WriteLine("Latest Version");
        if (jsonToolInfo != null && jsonToolInfo.CompareTo(latestToolInfo) == 0)
        {
            return true;
        }

        // Download the update file in the tools folder
        Log.Information("Downloading {FileName} ...", latestToolInfo.FileName);
        string downloadFile = CombineToolPath(latestToolInfo.FileName);
        try
        {
            if (
                !await DownloadFileAsync(new Uri(latestToolInfo.Url), downloadFile, stopToken)
                || !await mediaTool.UpdateAsync(downloadFile, killToken, stopToken)
            )
            {
                return false;
            }
        }
        finally
        {
            File.Delete(downloadFile);
        }

        // Record the tool now, so a later failure does not download it again
        if (jsonToolInfo == null)
        {
            toolInfoJson.Tools.Add(latestToolInfo);
        }
        else
        {
            jsonToolInfo.Copy(latestToolInfo);
        }
        ToolInfoJsonSchema.ToFile(toolsFile, toolInfoJson);
        return true;
    }

    public static async Task<bool> GetUrlInfoAsync(
        MediaToolInfo mediaToolInfo,
        CancellationToken stopToken
    )
    {
        bool success;
        long size;
        DateTime modifiedTime;
        try
        {
            (success, size, modifiedTime) = await Download.GetContentInfoAsync(
                new Uri(mediaToolInfo.Url),
                stopToken
            );
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            Log.Warning("Cancelled getting content info : {Uri}", mediaToolInfo.Url);
            return false;
        }
        if (!success)
        {
            return false;
        }
        mediaToolInfo.Size = size;
        mediaToolInfo.ModifiedTime = modifiedTime;
        return true;
    }

    public static async Task<bool> DownloadFileAsync(
        Uri uri,
        string fileName,
        CancellationToken stopToken
    )
    {
        try
        {
            return await Download.DownloadFileAsync(uri, fileName, stopToken);
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            Log.Warning("Cancelled downloading file : {Uri}", uri);
            return false;
        }
    }
}
