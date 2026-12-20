using System.Text;

namespace PlexCleaner;

internal static class PersistentFile
{
    private static readonly UTF8Encoding s_encoding = new(false);

    public static void WriteAllText(string path, string contents)
    {
        string fullPath = Path.GetFullPath(path);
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
            try
            {
                File.Move(tempPath, fullPath, true);
            }
            catch (IOException) when (File.Exists(fullPath))
            {
                using FileStream stream = new(
                    fullPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None
                );
                stream.Write(s_encoding.GetBytes(contents));
                stream.Flush(true);
                File.Delete(tempPath);
            }
        }
        catch
        {
            File.Delete(tempPath);
            throw;
        }
    }
}
