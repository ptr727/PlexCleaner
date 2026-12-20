using System.Text;

namespace PlexCleaner;

internal static class PersistentFile
{
    private static readonly UTF8Encoding s_encoding = new(false);

    public static void WriteAllText(string path, string contents)
    {
        string fullPath = Path.GetFullPath(path);
        FileInfo info = new(fullPath);
        if (info.LinkTarget is not null && info.ResolveLinkTarget(true) is { } target)
        {
            fullPath = target.FullName;
        }
        string tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (
                FileStream stream = new(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                stream.Write(s_encoding.GetBytes(contents));
                stream.Flush(true);
            }
            if (!OperatingSystem.IsWindows() && File.Exists(fullPath))
            {
                File.SetUnixFileMode(tempPath, File.GetUnixFileMode(fullPath));
            }
            File.Move(tempPath, fullPath, true);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException && File.Exists(fullPath))
        {
            File.Delete(tempPath);
            using FileStream stream = new(
                fullPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.Read
            );
            stream.Write(s_encoding.GetBytes(contents));
            stream.Flush(true);
        }
        catch
        {
            File.Delete(tempPath);
            throw;
        }
    }
}
