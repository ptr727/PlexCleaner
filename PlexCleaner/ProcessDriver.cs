using System.Diagnostics;

namespace PlexCleaner;

internal static class ProcessDriver
{
    public static (bool Success, List<string> DirectoryList, List<string> FileList) GetFiles(
        List<string> mediaFiles,
        CancellationToken stopToken
    )
    {
        Log.Debug("Creating file and folder list ...");

        bool error = false;
        List<string> localDirectoryList = [];
        List<string> localFileList = [];
        try
        {
            // Lock when adding results
            Lock listLock = new();

            // Process each input in parallel
            mediaFiles
                .AsParallel()
                .WithDegreeOfParallelism(Program.Options.ThreadCount)
                .WithCancellation(stopToken)
                .ForAll(fileOrFolder =>
                {
                    // Handle cancel request
                    stopToken.ThrowIfCancellationRequested();

                    // Test if input is a file or a directory
                    FileAttributes fileAttributes = File.GetAttributes(fileOrFolder);
                    if (fileAttributes.HasFlag(FileAttributes.Directory))
                    {
                        // Add this item as directory
                        lock (listLock)
                        {
                            localDirectoryList.Add(fileOrFolder);
                        }

                        // Enumerate all files in the directory and its subdirectories
                        Log.Debug("Enumerating files in {Directory} ...", fileOrFolder);
                        List<FileInfo> fileInfoList =
                        [
                            .. new DirectoryInfo(fileOrFolder).EnumerateFiles(
                                "*.*",
                                SearchOption.AllDirectories
                            ),
                        ];

                        // Add files to file list
                        lock (listLock)
                        {
                            fileInfoList.ForEach(item => localFileList.Add(item.FullName));
                        }
                    }
                    else
                    {
                        // Add this as a file
                        lock (listLock)
                        {
                            localFileList.Add(fileOrFolder);
                        }
                    }
                });
        }
        catch (OperationCanceledException)
        {
            // Cancelled
            error = true;
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            // Error
            error = true;
        }

        // Report
        Log.Information(
            "Discovered {FileCount} files from {DirectoryCount} directories",
            localFileList.Count,
            localDirectoryList.Count
        );

        return (!error, localDirectoryList, localFileList);
    }

    public static async Task<(bool Success, int ErrorCount)> ProcessFilesAsync(
        List<string> fileList,
        string taskName,
        bool mkvFilesOnly,
        Func<string, Task<bool>> taskFunc,
        CancellationToken stopToken
    )
    {
        // Start
        Log.Information(
            "Starting {TaskName}, processing {Count} files ...",
            taskName,
            fileList.Count
        );
        Stopwatch timer = new();
        timer.Start();

        // Process all files in parallel
        int totalCount = fileList.Count;

        // Sum input sizes up front for bytes.total and to weight each file's operations, a missing file counts as zero.
        Dictionary<string, long> fileSizes = new(totalCount, StringComparer.Ordinal);
        long totalBytes = 0;
        foreach (string file in fileList)
        {
            // Exclude non-MKV files from the totals when mkvFilesOnly, since they are skipped not processed.
            if (mkvFilesOnly && !SidecarFile.IsMkvFile(file))
            {
                continue;
            }
            long length = 0;
            try
            {
                length = new FileInfo(file).Length;
            }
            catch (Exception e)
                when (Log.Logger.LogAndHandle(e, MediaTool.OperationName(nameof(ProcessFilesAsync)))
                )
            {
                // Length unavailable: weight this file as zero
            }
            fileSizes[file] = length;
            totalBytes += length;
        }
        Metrics.BeginRun(fileSizes.Count, totalBytes);

        int processedCount = 0;
        int errorCount = 0;
        bool error = false;
        Exception? stopException = null;
        try
        {
            // Group files by path ignoring extensions
            // This prevents files with the same name being modified by different threads
            // E.g. when remuxing from AVI to MKV, or when testing for existence of MKV for Sidecar files
            IEnumerable<IGrouping<string, string>> groupedFiles = fileList.GroupBy(
                path => Path.ChangeExtension(path, null),
                StringComparer.OrdinalIgnoreCase
            );

            // Parallel.ForEachAsync pulls one group at a time, so a long running task never holds queued groups
            // Process groups in parallel
            await Parallel.ForEachAsync(
                groupedFiles,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = Program.Options.ThreadCount,
                    CancellationToken = stopToken,
                },
                async (group, token) =>
                {
                    // Process all files in the group in sequence, in sorted order
                    foreach (string fileName in group.Order(StringComparer.OrdinalIgnoreCase))
                    {
                        // Log completion % before task starts
                        double processedPercentage = GetPercentage(
                            Interlocked.CompareExchange(ref processedCount, 0, 0),
                            totalCount
                        );

                        // Skip non-MKV files
                        if (mkvFilesOnly && !SidecarFile.IsMkvFile(fileName))
                        {
                            processedPercentage = GetPercentage(
                                Interlocked.Increment(ref processedCount),
                                totalCount
                            );
                            Log.Information(
                                "{TaskName} ({Processed:F2}%) Skipping non-MKV file : {FileName}",
                                taskName,
                                processedPercentage,
                                fileName
                            );
                            continue;
                        }

                        Log.Information(
                            "{TaskName} ({Processed:F2}%) Before : {FileName}",
                            taskName,
                            processedPercentage,
                            fileName
                        );

                        // Perform the task, timing this file's work.
                        // Decrement the in-flight count in a finally so a cancellation cannot leak it.
                        long fileSize = fileSizes.GetValueOrDefault(fileName);
                        Metrics.FileStarted(fileSize);
                        long startTimestamp = Stopwatch.GetTimestamp();
                        bool taskResult;
                        try
                        {
                            using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
                            taskResult = await taskFunc(fileName);
                        }
                        catch (Exception e)
                            when (!stopToken.IsCancellationRequested
                                && Log.Logger.LogAndHandle(
                                    e,
                                    MediaTool.OperationName(nameof(ProcessFilesAsync))
                                )
                            )
                        {
                            taskResult = false;
                        }
                        catch (Exception e) when (e is not OperationCanceledException)
                        {
                            // Keep the first error that a stop would otherwise hide
                            _ = Interlocked.CompareExchange(ref stopException, e, null);
                            throw;
                        }
                        finally
                        {
                            Metrics.FileInflightDone();
                        }
                        TimeSpan taskElapsed = Stopwatch.GetElapsedTime(startTimestamp);

                        // Handle cancel request
                        stopToken.ThrowIfCancellationRequested();
                        token.ThrowIfCancellationRequested();

                        // Handle result
                        if (!taskResult)
                        {
                            // Error
                            Log.Error("{TaskName} Error : {FileName}", taskName, fileName);
                            _ = Interlocked.Increment(ref errorCount);
                            Metrics.FileErrored();
                        }

                        // Log completion % after task completes
                        processedPercentage = GetPercentage(
                            Interlocked.Increment(ref processedCount),
                            totalCount
                        );
                        Metrics.FileCompleted(taskElapsed);
                        Log.Information(
                            "{TaskName} ({Processed:F2}%) Elapsed : {Elapsed:l} : After : {FileName}",
                            taskName,
                            processedPercentage,
                            FormatDuration(taskElapsed),
                            fileName
                        );
                    }
                }
            );
        }
        catch (OperationCanceledException)
        {
            // Cancelled
            error = true;
            if (stopException is not null)
            {
                _ = Log.Logger.LogAndHandle(
                    stopException,
                    MediaTool.OperationName(nameof(ProcessFilesAsync))
                );
            }
        }
        catch (Exception e)
            when (Log.Logger.LogAndHandle(e, MediaTool.OperationName(nameof(ProcessFilesAsync))))
        {
            // Error
            error = true;
        }

        // Stop the timer
        timer.Stop();

        // Done, force logging so the summary survives the warning floor and an interrupted run
        Log.Logger.LogOverrideContext().Information("Completed {TaskName}", taskName);
        Log.Logger.LogOverrideContext()
            .Information("Processing time : {Elapsed:l}", FormatDuration(timer.Elapsed));
        Log.Logger.LogOverrideContext().Information("Total files : {Count}", totalCount);
        Log.Logger.LogOverrideContext().Information("Error files : {Count}", errorCount);

        return (!error, errorCount);
    }

    public static async Task<bool> GetTagMapAsync(
        List<string> fileList,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Create a dictionary of ffprobe to mkvmerge and mediainfo tag strings
        TagMapSet ffTags = new();
        TagMapSet mkTags = new();
        TagMapSet miTags = new();
        Lock tagLock = new();
        (bool ret, _) = await ProcessFilesAsync(
            fileList,
            MediaTool.OperationName(nameof(GetTagMapAsync)),
            true,
            async fileName =>
            {
                // Get media information
                ProcessFile processFile = new(fileName);
                if (!await processFile.GetMediaPropsAsync(killToken, stopToken))
                {
                    return false;
                }

                // Remove cover art in video tracks
                _ = processFile.MediaInfoProps.Video.RemoveAll(track => track.CoverArt);
                _ = processFile.FfProbeProps.Video.RemoveAll(track => track.CoverArt);
                _ = processFile.MkvMergeProps.Video.RemoveAll(track => track.CoverArt);

                // Skip media with errors
                if (
                    processFile.MediaInfoProps.HasErrors
                    || processFile.FfProbeProps.HasErrors
                    || processFile.MkvMergeProps.HasErrors
                )
                {
                    Log.Warning(
                        "Skipping media with errors : {FileName}",
                        processFile.FileInfo.FullName
                    );
                    return false;
                }

                // Add all the tags
                lock (tagLock)
                {
                    ffTags.Add(
                        processFile.FfProbeProps,
                        processFile.MkvMergeProps,
                        processFile.MediaInfoProps
                    );
                    mkTags.Add(
                        processFile.MkvMergeProps,
                        processFile.FfProbeProps,
                        processFile.MediaInfoProps
                    );
                    miTags.Add(
                        processFile.MediaInfoProps,
                        processFile.FfProbeProps,
                        processFile.MkvMergeProps
                    );
                }

                return true;
            },
            stopToken
        );
        if (!ret)
        {
            return false;
        }

        // Print the tags
        Log.Information("FfProbe:");
        ffTags.WriteLine();
        Log.Information("MkvMerge:");
        mkTags.WriteLine();
        Log.Information("MediaInfo:");
        miTags.WriteLine();

        return true;
    }

    public static async Task<bool> GetMediaInfoAsync(
        List<string> fileList,
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        (
            await ProcessFilesAsync(
                fileList,
                MediaTool.OperationName(nameof(GetMediaInfoAsync)),
                true,
                async fileName =>
                {
                    // Get media information
                    ProcessFile processFile = new(fileName);
                    if (!await processFile.GetMediaPropsAsync(killToken, stopToken))
                    {
                        return false;
                    }

                    // Print info
                    Log.Information("{FileName}", fileName);
                    processFile.MediaInfoProps.WriteLine();
                    processFile.MkvMergeProps.WriteLine();
                    processFile.FfProbeProps.WriteLine();

                    return true;
                },
                stopToken
            )
        ).Success;

    public static async Task<bool> TestMediaInfoAsync(
        List<string> fileList,
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        (
            await ProcessFilesAsync(
                fileList,
                MediaTool.OperationName(nameof(TestMediaInfoAsync)),
                false,
                async fileName =>
                {
                    // Process MKV files or files in the Remux list
                    FileInfo fileInfo = new(fileName);
                    if (
                        !SidecarFile.IsMkvFile(fileName)
                        && !Program.Config.ProcessOptions.ReMuxExtensions.Contains(
                            Path.GetExtension(fileName)
                        )
                    )
                    {
                        return true;
                    }

                    // Get media information
                    Log.Debug("Reading media information : {FileName}", fileName);
                    MediaProps? mediaInfoProps = await Tools.MediaInfo.GetMediaPropsAsync(
                        fileInfo.FullName,
                        killToken,
                        stopToken
                    );
                    mediaInfoProps?.WriteLine();
                    MediaProps? mkvMergeProps = await Tools.MkvMerge.GetMediaPropsAsync(
                        fileInfo.FullName,
                        killToken,
                        stopToken
                    );
                    mkvMergeProps?.WriteLine();
                    MediaProps? ffProbeProps = await Tools.FfProbe.GetMediaPropsAsync(
                        fileInfo.FullName,
                        killToken,
                        stopToken
                    );
                    ffProbeProps?.WriteLine();
                    if (mediaInfoProps == null || mkvMergeProps == null || ffProbeProps == null)
                    {
                        return false;
                    }

                    // Skip further validation if any errors
                    if (
                        mediaInfoProps.HasErrors
                        || ffProbeProps.HasErrors
                        || mkvMergeProps.HasErrors
                    )
                    {
                        Log.Warning("Media metadata has errors : {FileName}", fileInfo.FullName);
                        return true;
                    }

                    // Remove cover art in video tracks
                    _ = mediaInfoProps.Video.RemoveAll(track => track.CoverArt);
                    _ = ffProbeProps.Video.RemoveAll(track => track.CoverArt);
                    _ = mkvMergeProps.Video.RemoveAll(track => track.CoverArt);

                    // Do the track counts match
                    if (
                        ffProbeProps.Audio.Count != mkvMergeProps.Audio.Count
                        || mkvMergeProps.Audio.Count != mediaInfoProps.Audio.Count
                        || ffProbeProps.Video.Count != mkvMergeProps.Video.Count
                        || mkvMergeProps.Video.Count != mediaInfoProps.Video.Count
                        || ffProbeProps.Subtitle.Count != mkvMergeProps.Subtitle.Count
                        || mkvMergeProps.Subtitle.Count != mediaInfoProps.Subtitle.Count
                    )
                    {
                        Log.Warning("Tool track count discrepancy : {FileName}", fileInfo.FullName);
                    }

                    // If Matroska container then MkvMerge and MediaInfo track Uid's should match
                    if (mkvMergeProps.IsContainerMkv())
                    {
                        if (
                            mkvMergeProps.Video.Any(mkvItem =>
                                mediaInfoProps.Video.Find(mediaInfoItem =>
                                    mediaInfoItem.Uid == mkvItem.Uid
                                ) == null
                            )
                        )
                        {
                            Log.Warning(
                                "MkvMerge video track Uid mismatch : {FileName}",
                                fileInfo.FullName
                            );
                        }
                        if (
                            mkvMergeProps.Audio.Any(mkvItem =>
                                mediaInfoProps.Audio.Find(mediaInfoItem =>
                                    mediaInfoItem.Uid == mkvItem.Uid
                                ) == null
                            )
                        )
                        {
                            Log.Warning(
                                "MkvMerge audio track Uid mismatch : {FileName}",
                                fileInfo.FullName
                            );
                        }
                        if (
                            mkvMergeProps.Subtitle.Any(mkvItem =>
                                mediaInfoProps.Subtitle.Find(mediaInfoItem =>
                                    mediaInfoItem.Uid == mkvItem.Uid
                                ) == null
                            )
                        )
                        {
                            Log.Warning(
                                "MkvMerge subtitle track Uid mismatch : {FileName}",
                                fileInfo.FullName
                            );
                        }
                    }

                    return true;
                },
                stopToken
            )
        ).Success;

    public static async Task<bool> GetToolInfoAsync(
        List<string> fileList,
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        (
            await ProcessFilesAsync(
                fileList,
                MediaTool.OperationName(nameof(GetToolInfoAsync)),
                true,
                async fileName =>
                {
                    // Get media tool information
                    if (
                        await Tools.MediaInfo.GetMediaPropsJsonAsync(fileName, killToken, stopToken)
                            is not { } mediaInfoXml
                        || await Tools.MkvMerge.GetMediaPropsJsonAsync(
                            fileName,
                            killToken,
                            stopToken
                        )
                            is not { } mkvMergeJson
                        || await Tools.FfProbe.GetMediaPropsJsonAsync(
                            fileName,
                            killToken,
                            stopToken
                        )
                            is not { } ffProbeJson
                    )
                    {
                        Log.Logger.LogErrorUnlessStopped(
                            "Failed to read media tool info : {FileName}",
                            fileName,
                            stopToken
                        );
                        return false;
                    }

                    // Print and log info
                    Log.Information("{FileName}", fileName);
                    Log.Information("FfProbe: {FfProbeJson}", ffProbeJson);
                    Console.Write(ffProbeJson);
                    Log.Information("MkvMerge: {MkvMergeJson}", mkvMergeJson);
                    Console.Write(mkvMergeJson);
                    Log.Information("MediaInfo: {MediaInfoXml}", mediaInfoXml);
                    Console.Write(mediaInfoXml);

                    return true;
                },
                stopToken
            )
        ).Success;

    internal static string FormatDuration(TimeSpan value) =>
        // Consistent HH:mm:ss.fff across log entries; hours from TotalHours so a multi-day run never wraps
        $"{(int)value.TotalHours:D2}:{value.Minutes:D2}:{value.Seconds:D2}.{value.Milliseconds:D3}";

    private static double GetPercentage(int dividend, int divisor)
    {
        // Calculate double digit precision avoiding 100% until really complete
        if (dividend == 0)
        {
            return 0.0;
        }
        if (dividend == divisor)
        {
            return 100.0;
        }
        double percentage =
            System.Convert.ToDouble(dividend) / System.Convert.ToDouble(divisor) * 100.0;
        percentage = Math.Round(percentage, 2);
        if (percentage.Equals(100.0))
        {
            percentage = 99.99;
        }
        return percentage;
    }
}
