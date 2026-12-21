using System.Diagnostics;
using System.Runtime.InteropServices;
using ptr727.Utilities;

namespace PlexCleaner;

public static class Tools
{
    // Tool details are populated during VerifyTools() call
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

    public static bool VerifyTools(CancellationToken killToken, CancellationToken stopToken)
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
                ? VerifySystemTools(killToken, stopToken)
                : VerifyFolderTools(killToken, stopToken)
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

    private static bool VerifySystemTools(CancellationToken killToken, CancellationToken stopToken)
    {
        // Verify each tool
        foreach (MediaTool mediaTool in GetToolList())
        {
            // Query the installed version information
            MediaToolInfo? mediaToolInfo = mediaTool
                .GetInstalledVersionAsync(killToken, stopToken)
                .GetAwaiter()
                .GetResult();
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

    private static bool VerifyFolderTools(CancellationToken killToken, CancellationToken stopToken)
    {
        // Keep in sync with CheckforNewTools()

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
                    ? mediaTool
                        .GetInstalledVersionAsync(killToken, stopToken)
                        .GetAwaiter()
                        .GetResult()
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
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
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

    public static bool CheckForNewTools(CancellationToken killToken, CancellationToken stopToken)
    {
        // Keep in sync with VerifyFolderTools()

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
            if (!SevenZip.BootstrapDownloadAsync(killToken, stopToken).GetAwaiter().GetResult())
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
                MediaToolInfo? latestToolInfo = mediaTool.GetLatestVersion();
                if (latestToolInfo == null)
                {
                    Log.Error("{Tool} : Failed to get latest version", mediaTool.GetToolFamily());
                    return false;
                }

                // Get the URL details
                Log.Debug(
                    "{Tool} : Getting download URI details : {Uri}",
                    mediaTool.GetToolFamily(),
                    latestToolInfo.Url
                );
                if (!GetUrlInfo(latestToolInfo))
                {
                    Log.Error(
                        "{Tool} : Failed to get download URI details : {Uri}",
                        mediaTool.GetToolFamily(),
                        latestToolInfo.Url
                    );
                    return false;
                }

                // Lookup in JSON file using the tool family
                MediaToolInfo? jsonToolInfo = toolInfoJson.GetToolInfo(mediaTool);
                bool updateRequired;
                if (jsonToolInfo == null)
                {
                    // Add to list if not already registered
                    jsonToolInfo = latestToolInfo;
                    toolInfoJson.Tools.Add(jsonToolInfo);

                    // No current version
                    latestToolInfo.WriteLine("Latest Version");
                    updateRequired = true;
                }
                else
                {
                    // Print tool details
                    jsonToolInfo.WriteLine("Current Version");
                    latestToolInfo.WriteLine("Latest Version");

                    // Compare the latest version with the current version
                    updateRequired = jsonToolInfo.CompareTo(latestToolInfo) != 0;
                }

                // If no update is required continue
                if (!updateRequired)
                {
                    continue;
                }

                // Download the update file in the tools folder
                Log.Information("Downloading {FileName} ...", latestToolInfo.FileName);
                string downloadFile = CombineToolPath(latestToolInfo.FileName);
                if (!DownloadFile(new Uri(latestToolInfo.Url), downloadFile))
                {
                    return false;
                }

                // Update the tool using the downloaded file
                if (
                    !mediaTool
                        .UpdateAsync(downloadFile, killToken, stopToken)
                        .GetAwaiter()
                        .GetResult()
                )
                {
                    File.Delete(downloadFile);
                    return false;
                }

                // Update the tool info, do a deep copy to update the object in the list
                jsonToolInfo.Copy(latestToolInfo);

                // Delete the downloaded update file
                File.Delete(downloadFile);

                // Next tool
            }

            // Write updated JSON to file
            ToolInfoJsonSchema.ToFile(toolsFile, toolInfoJson);
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            return false;
        }
        return true;
    }

    public static bool GetUrlInfo(MediaToolInfo mediaToolInfo)
    {
        if (
            !Download.GetContentInfo(
                new Uri(mediaToolInfo.Url),
                out long size,
                out DateTime modifiedTime
            )
        )
        {
            return false;
        }
        mediaToolInfo.Size = size;
        mediaToolInfo.ModifiedTime = modifiedTime;
        return true;
    }

    public static bool DownloadFile(Uri uri, string fileName) =>
        Download.DownloadFile(uri, fileName);
}
