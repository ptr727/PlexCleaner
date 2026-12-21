using System.Text;

namespace PlexCleaner;

internal static class PersistentFile
{
    private static readonly UTF8Encoding s_encoding = new(false);

    public static void WriteAllText(string path, string contents) =>
        WriteAllText(path, contents, File.Move);

    internal static void WriteAllText(
        string path,
        string contents,
        Action<string, string, bool> move
    )
    {
        string fullPath = Path.GetFullPath(path);
        FileInfo info = new(fullPath);
        if (info.LinkTarget is not null && info.ResolveLinkTarget(true) is { } target)
        {
            fullPath = target.FullName;
        }
        byte[] bytes = s_encoding.GetBytes(contents);
        string tempPath = Path.Combine(Path.GetDirectoryName(fullPath)!, $"{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            WriteTemp(tempPath, bytes, ref created);
            if (!OperatingSystem.IsWindows() && File.Exists(fullPath))
            {
                File.SetUnixFileMode(tempPath, File.GetUnixFileMode(fullPath));
            }
        }
        catch (UnauthorizedAccessException) when (File.Exists(fullPath))
        {
            try
            {
                WriteInPlace(fullPath, bytes);
            }
            finally
            {
                if (created)
                {
                    TryDelete(tempPath);
                }
            }
            return;
        }
        catch when (created)
        {
            File.Delete(tempPath);
            throw;
        }
        try
        {
            move(tempPath, fullPath, true);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException && File.Exists(fullPath))
        {
            try
            {
                WriteInPlace(fullPath, bytes);
            }
            finally
            {
                TryDelete(tempPath);
            }
        }
        catch
        {
            File.Delete(tempPath);
            throw;
        }
    }

    private static void WriteTemp(string path, byte[] bytes, ref bool created)
    {
        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        created = true;
        stream.Write(bytes);
        stream.Flush(true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { }
    }

    private static void WriteInPlace(string path, byte[] bytes)
    {
        using FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        stream.Write(bytes);
        stream.Flush(true);
    }
}
