namespace PlexCleaner;

public static class MkvProcess
{
    public static bool ReMux(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return processFile.RemuxByExtension(false, killToken, stopToken);
    }

    public static bool ReEncode(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return processFile.GetMediaProps(killToken, stopToken)
            && processFile.ReEncode(false, killToken, stopToken);
    }

    public static bool Verify(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return processFile.GetMediaProps(killToken, stopToken)
            && processFile.Verify(false, killToken, stopToken).Verified;
    }

    public static bool DeInterlace(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return processFile.GetMediaProps(killToken, stopToken)
            && processFile.DeInterlace(false, killToken, stopToken);
    }

    public static bool RemoveSubtitles(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return processFile.GetMediaProps(killToken, stopToken)
            && processFile.RemoveSubtitles(killToken, stopToken);
    }

    public static bool RemoveClosedCaptions(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return processFile.GetMediaProps(killToken, stopToken)
            && processFile.RemoveClosedCaptions(false, killToken, stopToken);
    }
}
