namespace PlexCleaner;

internal static class MkvProcess
{
    public static async Task<bool> ReMuxAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return await processFile.RemuxByExtensionAsync(false, killToken, stopToken);
    }

    public static async Task<bool> ReEncodeAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return await processFile.GetMediaPropsAsync(killToken, stopToken)
            && await processFile.ReEncodeAsync(false, killToken, stopToken);
    }

    public static async Task<bool> VerifyAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return await processFile.GetMediaPropsAsync(killToken, stopToken)
            && (await processFile.VerifyAsync(false, killToken, stopToken)).Verified;
    }

    public static async Task<bool> DeInterlaceAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return await processFile.GetMediaPropsAsync(killToken, stopToken)
            && await processFile.DeInterlaceAsync(false, killToken, stopToken);
    }

    public static async Task<bool> RemoveSubtitlesAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return await processFile.GetMediaPropsAsync(killToken, stopToken)
            && await processFile.RemoveSubtitlesAsync(killToken, stopToken);
    }

    public static async Task<bool> RemoveClosedCaptionsAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return await processFile.GetMediaPropsAsync(killToken, stopToken)
            && await processFile.RemoveClosedCaptionsAsync(false, killToken, stopToken);
    }
}
