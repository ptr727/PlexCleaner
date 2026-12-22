using System.Diagnostics;
using System.Text;

namespace PlexCleaner;

internal static class PersistentFile
{
    private static readonly UTF8Encoding s_encoding = new(false);
    private static readonly TimeSpan s_lockTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan s_lockPoll = TimeSpan.FromMilliseconds(50);

    // Hold the lock over a read and a write, so another process cannot write between them
    // The lock file stays, since a waiter could lock a deleted one while a third process locks a new one
    // Returns null where the lock file cannot be created or read, and the write is then not guarded
    public static FileStream? Lock(string path)
    {
        string lockPath = ResolvePath(path) + ".lock";
        FileAccess access = FileAccess.ReadWrite;
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, access, FileShare.None);
            }
            catch (UnauthorizedAccessException)
                when (access == FileAccess.ReadWrite && File.Exists(lockPath))
            {
                // Another user created the lock file, and a read-only open locks it too
                access = FileAccess.Read;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            catch (IOException) when (Stopwatch.GetElapsedTime(started) < s_lockTimeout)
            {
                Thread.Sleep(s_lockPoll);
            }
        }
    }

    private static string ResolvePath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        FileInfo info = new(fullPath);
        return info.LinkTarget is not null && info.ResolveLinkTarget(true) is { } target
            ? target.FullName
            : fullPath;
    }

    public static void WriteAllText(string path, string contents) =>
        WriteAllText(path, contents, File.Move);

    internal static void WriteAllText(
        string path,
        string contents,
        Action<string, string, bool> move
    )
    {
        string fullPath = ResolvePath(path);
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
