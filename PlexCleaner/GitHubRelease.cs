using System.Text.Json.Nodes;
using ptr727.Utilities;

namespace PlexCleaner;

// TODO: Convert to JSON Schema class
internal class GitHubRelease
{
    public static async Task<string?> GetLatestReleaseAsync(
        string repo,
        CancellationToken stopToken
    )
    {
        // Get the latest release version number from github releases
        // https://api.github.com/repos/ptr727/PlexCleaner/releases/latest
        string uri = $"https://api.github.com/repos/{repo}/releases/latest";
        Log.Debug("Getting latest GitHub Release version from : {Uri}", uri);
        bool success;
        string json;
        try
        {
            (success, json) = await Download.DownloadStringAsync(new Uri(uri), stopToken);
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            Log.Warning("Cancelled getting latest GitHub Release version : {Uri}", uri);
            return null;
        }
        if (!success)
        {
            return null;
        }

        try
        {
            string? versionTag = JsonNode.Parse(json)?["tag_name"]?.ToString();
            if (string.IsNullOrEmpty(versionTag))
            {
                Log.Error("Failed to read tag_name from GitHub release : {Uri}", uri);
                return null;
            }
            return versionTag;
        }
        catch (Exception e)
            when (Log.Logger.LogAndHandle(e, MediaTool.OperationName(nameof(GetLatestReleaseAsync)))
            )
        {
            return null;
        }
    }

    public static string GetDownloadUri(string repo, string tag, string file) =>
        // Create download URL from the repo, tag, and filename
        // https://github.com/ptr727/PlexCleaner/releases/download/3.3.2/PlexCleaner.7z
        $"https://github.com/{repo}/releases/download/{tag}/{file}";
}
