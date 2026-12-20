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
        bool modified = false;
        return processFile.RemuxByExtension(false, ref modified, killToken, stopToken);
    }

    public static bool ReEncode(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        if (!processFile.GetMediaProps(killToken, stopToken))
        {
            return false;
        }
        bool modified = false;
        return processFile.ReEncode(false, ref modified, killToken, stopToken);
    }

    public static bool Verify(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        return processFile.GetMediaProps(killToken, stopToken)
            && processFile.Verify(false, out _, killToken, stopToken);
    }

    public static bool DeInterlace(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        if (!processFile.GetMediaProps(killToken, stopToken))
        {
            return false;
        }
        bool modified = false;
        return processFile.DeInterlace(false, ref modified, killToken, stopToken);
    }

    public static bool RemoveSubtitles(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        if (!processFile.GetMediaProps(killToken, stopToken))
        {
            return false;
        }
        bool modified = false;
        return processFile.RemoveSubtitles(ref modified, killToken, stopToken);
    }

    public static bool RemoveClosedCaptions(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        ProcessFile processFile = new(fileName);
        if (!processFile.GetMediaProps(killToken, stopToken))
        {
            return false;
        }
        bool modified = false;
        return processFile.RemoveClosedCaptions(false, ref modified, killToken, stopToken);
    }
}
