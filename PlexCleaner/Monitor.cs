namespace PlexCleaner;

public class Monitor
{
    private readonly List<FileSystemWatcher> _watcher = [];
    private readonly List<string> _rootFolders = [];

    private readonly Dictionary<string, DateTime> _watchFolders =
    [
        with(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
        ),
    ];

    private readonly Lock _watchLock = new();

    internal TimeSpan SettleTime { get; init; } = TimeSpan.FromSeconds(60);

    private static void LogMonitorMessage() => Log.Information("Monitoring folders ...");

    internal Action<FileSystemWatcher>? WatcherCreated { get; init; }

    // Reports a failure from a callback off the main flow, so the run stops with the error status
    internal Action<Exception> Fault { get; init; } = exception => Log.Error(exception, "Fault");

    public async Task<bool> MonitorFoldersAsync(
        List<string> folders,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        try
        {
            return await WatchFoldersAsync(folders, killToken, stopToken);
        }
        finally
        {
            _watcher.ForEach(item =>
            {
                item.EnableRaisingEvents = false;
                item.Dispose();
            });
            _watcher.Clear();
            _rootFolders.Clear();
        }
    }

    private async Task<bool> WatchFoldersAsync(
        List<string> folders,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        LogMonitorMessage();

        // Trim quotes around input paths
        folders = [.. folders.Select(file => file.Trim('"'))];

        // Create file system watcher for each folder
        foreach (string folder in folders)
        {
            // Must be a directory
            if (!Directory.Exists(folder))
            {
                Log.Error("Media path is not a valid directory : {Folder}", folder);
                return false;
            }

            // Create a file system watcher for the folder
            _rootFolders.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
            Log.Information("Monitoring : {Folder}", folder);
            FileSystemWatcher watch = new();
            _watcher.Add(watch);
            WatcherCreated?.Invoke(watch);
            watch.Path = folder;
            watch.NotifyFilter =
                NotifyFilters.Size
                | NotifyFilters.CreationTime
                | NotifyFilters.LastWrite
                | NotifyFilters.FileName
                | NotifyFilters.DirectoryName
                | NotifyFilters.Size;
            watch.Filter = "*.*";
            watch.IncludeSubdirectories = true;
            watch.Changed += (_, e) => RunCallback(() => OnChanged(e), stopToken);
            watch.Created += (_, e) => RunCallback(() => OnChanged(e), stopToken);
            watch.Deleted += (_, e) => RunCallback(() => OnChanged(e), stopToken);
            watch.Renamed += (_, e) => RunCallback(() => OnRenamed(e), stopToken);
            watch.Error += (_, e) => RunCallback(() => OnError(e), stopToken);
        }

        // Enable event watching
        _watcher.ForEach(item => item.EnableRaisingEvents = true);

        // Add monitor folders to the processing list
        if (Program.Options.PreProcess)
        {
            // Lock
            lock (_watchLock)
            {
                Log.Information("Pre-processing all monitored folders");
                foreach (string folder in folders)
                {
                    Log.Information("Adding folder to processing queue : {Folder}", folder);
                    _watchFolders.Add(folder, DateTime.UtcNow - SettleTime);
                }
            }
        }

        // Wait for exit to be signaled
        while (await WaitOneSecondAsync(stopToken))
        {
            // Lock and process the list of folders
            List<string> watchList = [];
            List<string> removeList = [];
            lock (_watchLock)
            {
                // Anything to process
                if (_watchFolders.Count != 0)
                {
                    // Evaluate all folders in the watch list
                    DateTime settleTime = DateTime.UtcNow - SettleTime;
                    foreach ((string folder, DateTime timeStamp) in _watchFolders)
                    {
                        // Settled down, i.e. not modified in last wait time
                        if (timeStamp >= settleTime)
                        {
                            // Not yet
                            continue;
                        }

                        // Directory must still exist, e.g. not deleted
                        if (!Directory.Exists(folder))
                        {
                            Log.Information(
                                "Folder deleted, removing from processing queue : {Folder}",
                                folder
                            );
                            removeList.Add(folder);
                            continue;
                        }

                        if (HasBusyFile(folder))
                        {
                            Log.Information(
                                "Files in folder are in use, delaying processing : {Folder}",
                                folder
                            );
                            _watchFolders[folder] = DateTime.UtcNow;
                            continue;
                        }

                        // Add to processing list
                        watchList.Add(folder);
                    }

                    // Remove deleted folders from watchlist
                    removeList.ForEach(item => _watchFolders.Remove(item));

                    // Remove watched folders from the watchlist
                    watchList.ForEach(item => _watchFolders.Remove(item));
                }
            }

            // Any work to do
            if (watchList.Count == 0)
            {
                continue;
            }

            // Process changes in the watched folders
            if (!await ProcessChangesAsync(watchList, killToken, stopToken))
            {
                // A stop that ends a pass is the end of monitoring, any other failure is fatal
                return stopToken.IsCancellationRequested;
            }

            LogMonitorMessage();
        }

        // Done
        return true;
    }

    private static async Task<bool> WaitOneSecondAsync(CancellationToken stopToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), stopToken);
            return true;
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private static bool HasBusyFile(string folder)
    {
        try
        {
            return new DirectoryInfo(folder)
                .EnumerateFiles("*.*", SearchOption.TopDirectoryOnly)
                .Any(IsFileBusy);
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsFileBusy(FileInfo fileInfo)
    {
        try
        {
            // Try to open the file for read access with read/write sharing
            using FileStream stream = fileInfo.Open(
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite
            );
            stream.Close();
        }
        // Only handle expected IO exceptions
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        return false;
    }

    internal async Task<bool> ProcessChangesAsync(
        List<string> folderList,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Get file and directory list
        List<string> directoryList = [];
        List<string> fileList = [];
        foreach (string folder in folderList)
        {
            (bool success, List<string> directories, List<string> files) = ProcessDriver.GetFiles(
                [folder],
                stopToken
            );
            if (stopToken.IsCancellationRequested)
            {
                return false;
            }
            if (!success)
            {
                Log.Warning("Folder cannot be listed, delaying processing : {Folder}", folder);
                lock (_watchLock)
                {
                    _watchFolders[folder] = DateTime.UtcNow;
                }
                continue;
            }
            directoryList.AddRange(directories);
            fileList.AddRange(files.Where(file => !IsInQueuedSubfolder(file, folder)));
        }

        // Settled folders can nest, so a file or a folder can be listed twice
        directoryList =
        [
            .. directoryList.Where(folder => !HasParentFolder(folder, directoryList.Contains)),
        ];
        fileList = [.. fileList.Distinct()];
        if (directoryList.Count == 0)
        {
            return true;
        }
        directoryList.ForEach(item => Log.Information("Processing changes in : {Folder}", item));

        // Process files, a logged write failure does not end monitoring
        if (!(await Process.ProcessFilesAsync(fileList, killToken, stopToken)).Result)
        {
            return false;
        }

        // Delete empty folders
        _ = Process.DeleteEmptyFolders(
            directoryList,
            stopToken,
            folder => IsQueued(folder) || _rootFolders.Contains(folder),
            GetEmptiedFolders(directoryList, fileList)
        );

        // Done
        return !stopToken.IsCancellationRequested;
    }

    // The folder delete skips a settled folder itself, and one its own file deletes queued again on Windows
    // Only a folder that held a file is listed, since a new empty folder can be waiting for a copy
    private IEnumerable<(string Folder, string RootFolder)> GetEmptiedFolders(
        List<string> directoryList,
        List<string> fileList
    ) =>
        directoryList
            .Select(Path.TrimEndingDirectorySeparator)
            .Where(folder => fileList.Exists(file => IsBelow(file, folder)))
            .Concat(
                fileList.Select(file => Path.GetDirectoryName(file) ?? string.Empty).Where(IsQueued)
            )
            .Distinct()
            .Where(folder => !_rootFolders.Contains(folder))
            // Monitored folders can nest, so the nearest one bounds the delete
            .Select(folder =>
                (
                    folder,
                    _rootFolders.Where(root => IsBelow(folder, root)).MaxBy(root => root.Length)
                )
            )
            .Where(item => item.Item2 != null)
            .Select(item => (item.folder, item.Item2!));

    private static bool IsBelow(string path, string folder) =>
        path.StartsWith(
            Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar,
            StringComparison.Ordinal
        );

    private bool IsQueued(string folder)
    {
        lock (_watchLock)
        {
            return _watchFolders.ContainsKey(folder);
        }
    }

    // A subfolder still in the queue has not settled, and processes its own files once it has
    private bool IsInQueuedSubfolder(string fileName, string settledFolder)
    {
        string topFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settledFolder));
        string? folder = Path.GetDirectoryName(fileName);
        while (!string.IsNullOrEmpty(folder) && folder != topFolder)
        {
            if (IsQueued(folder))
            {
                return true;
            }
            folder = Path.GetDirectoryName(folder);
        }
        return false;
    }

    private static bool HasParentFolder(string path, Func<string, bool> isMatch)
    {
        string? folder = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(folder) && !isMatch(folder))
        {
            folder = Path.GetDirectoryName(folder);
        }
        return !string.IsNullOrEmpty(folder);
    }

    internal void OnChanged(FileSystemEventArgs e)
    {
        // Registered for Changed, Created, Deleted
        Log.Verbose("OnChanged : {ChangeType} : {FullPath}", e.ChangeType, e.FullPath);
        switch (e.ChangeType)
        {
            case WatcherChangeTypes.Changed:
            case WatcherChangeTypes.Created:
                // Process new or modified content
                OnChanged(e.FullPath);
                break;
            case WatcherChangeTypes.Deleted:
                // Cleanup when a file or directory gets deleted
                OnDeleted(e.FullPath);
                break;
            case WatcherChangeTypes.Renamed:
            case WatcherChangeTypes.All:
            default:
                // Ignore
                break;
        }
    }

    internal void OnRenamed(RenamedEventArgs e)
    {
        // Registered for Renamed
        Log.Verbose(
            "OnRenamed : {ChangeType} : {OldFullPath} to {FullPath}",
            e.ChangeType,
            e.OldFullPath,
            e.FullPath
        );
        switch (e.ChangeType)
        {
            case WatcherChangeTypes.Renamed:
                // Treat the old file as a deleted file
                OnDeleted(e.OldFullPath);
                // Treat the renamed file as a changed file
                OnChanged(e.FullPath);
                break;
            case WatcherChangeTypes.Created:
            case WatcherChangeTypes.Deleted:
            case WatcherChangeTypes.Changed:
            case WatcherChangeTypes.All:
            default:
                // Ignore
                break;
        }
    }

    // An exception escaping a watcher callback aborts the process before cleanup, so report it as a fault
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "An exception escaping a watcher callback aborts the process before cleanup."
    )]
    private void RunCallback(Action callback, CancellationToken stopToken)
    {
        try
        {
            callback();
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            // A stop ends the callback quietly
        }
        catch (Exception exception)
        {
            Fault(exception);
        }
    }

    private void OnError(ErrorEventArgs e) =>
        // A watcher error is a fault, not a signal
        Fault(e.GetException());

    private void OnChanged(string pathname)
    {
        // File
        string folderName = string.Empty;
        if (File.Exists(pathname))
        {
            // Get the file details
            FileInfo fileInfo = new(pathname);

            // Ignore sidecar and temp files
            if (!ProcessFile.IsTempFile(fileInfo) && !SidecarFile.IsSidecarFile(fileInfo))
            {
                folderName = fileInfo.DirectoryName ?? string.Empty;
            }
        }
        // Or directory
        else if (Directory.Exists(pathname))
        {
            folderName = pathname;
        }

        // Did we get a folder
        if (string.IsNullOrEmpty(folderName))
        {
            return;
        }

        // Lock
        lock (_watchLock)
        {
            // Add new folder or update existing timestamp
            if (_watchFolders.ContainsKey(folderName))
            {
                // Update the modified time
                Log.Verbose(
                    "Updating timestamp for folder in processing queue : {Folder}",
                    folderName
                );
                _watchFolders[folderName] = DateTime.UtcNow;
            }
            else
            {
                // Add the folder
                Log.Information("Adding folder to processing queue : {Folder}", folderName);
                _watchFolders.Add(folderName, DateTime.UtcNow);
            }
        }
    }

    private static void OnDeleted(string pathname) =>
        // The path we get no longer exists, it may be a file, or it may be a folder
        // TODO: How to determine if the deleted path was a file or folder?
        Log.Verbose("OnDeleted : {PathName}", pathname);
}
