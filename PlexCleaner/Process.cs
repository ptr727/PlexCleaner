using System.Diagnostics;
using Serilog.Events;

namespace PlexCleaner;

// TODO: Cleanup chapters
// Emby.Server.Implementations.Chapters.ChapterManager: Stopping chapter extraction for foo because a chapter was found with a position greater than the runtime.
// Emby.Server.Implementations.Chapters.ChapterManager: Skipping chapter image extraction for foo as the average chapter duration 0 was lower than the minimum threshold 10000000

// TODO: Change encoding on external subtitle files to UTF8
// 'ISO-8859-10' is not a supported encoding name. For information on defining a custom encoding, see the documentation for the Encoding.RegisterProvider method.

internal static class Process
{
    internal static async Task<ProcessFileResult> ProcessFileAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Init
        bool ignored = false;
        SidecarFile.StatesType state = SidecarFile.StatesType.None;
        string processName = fileName;
        string? failedOperation = null;
        string? invalidReason = null;
        ProcessFile? processFile = null;
        bool result;
        bool skipped = false;

        // Current step, reported as the failure reason on error
        string? operation = null;

        // Scoped logging session to continue logging after any error or warning; only has an effect
        // when --logelevate installed the PerFileLogLevel filter, otherwise the session is inert. Use
        // the same effective level as the filter so the deprecated --logwarning floor stays consistent
        using IDisposable logScope = PerFileLogLevel.BeginScope(
            LoggerFactory.EffectiveLevel(Program.Options)
        );

        // Process in jump loop
        try
        {
            for (; ; )
            {
                // Skip the file if it is in the ignore lists
                if (
                    Program.Config.ProcessOptions.FileIgnoreList.Contains(fileName)
                    || Program.Config.ProcessOptions.IsFileIgnoreMatch(fileName)
                )
                {
                    Log.Information("Skipping ignored file : {FileName}", fileName);
                    // Ok
                    ignored = true;
                    result = true;
                    break;
                }

                // Does the file exist and have access permissions
                operation = $"{nameof(File)}.{nameof(File.Exists)}";
                if (!File.Exists(fileName))
                {
                    Log.Error("Skipping inaccessible file : {FileName}", fileName);
                    // Error
                    result = false;
                    break;
                }

                // Create file processor to hold state
                operation = nameof(ProcessFile);
                processFile = new ProcessFile(fileName);
                DateTime lastWriteTime = processFile.FileInfo.LastWriteTimeUtc;

                // Is the file writeable
                operation = nameof(processFile.IsWriteable);
                if (!processFile.IsWriteable())
                {
                    Log.Error("Skipping read-only file : {FileName}", fileName);
                    // Error
                    skipped = true;
                    result = false;
                    break;
                }

                // Delete the sidecar file if matching MKV file not found
                operation = nameof(processFile.DeleteMismatchedSidecarFile);
                if (!processFile.DeleteMismatchedSidecarFile())
                {
                    result = true;
                    break;
                }

                // Skip if this is a sidecar file
                if (SidecarFile.IsSidecarFile(processFile.FileInfo))
                {
                    // Ok
                    ignored = true;
                    result = true;
                    break;
                }

                // ReMux non-MKV containers matched by extension
                // Conditional on ReMux option
                operation = MediaTool.OperationName(nameof(processFile.RemuxByExtensionAsync));
                if (
                    !await processFile.RemuxByExtensionAsync(true, killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Delete or skip non-MKV files
                // Conditional on DeleteUnwantedExtensions option
                operation = nameof(processFile.DeleteNonMkvFile);
                if (!processFile.DeleteNonMkvFile())
                {
                    // Ok
                    result = true;
                    break;
                }

                // All files past this point are MKV files
                Debug.Assert(SidecarFile.IsMkvFile(processFile.FileInfo));

                // If a sidecar file exists for this MKV file it must be writable
                operation = nameof(processFile.IsSidecarWriteable);
                if (processFile.IsSidecarAvailable() && !processFile.IsSidecarWriteable())
                {
                    Log.Error(
                        "Skipping media file due to read-only sidecar file : {FileName}",
                        fileName
                    );
                    // Error
                    skipped = true;
                    result = false;
                    break;
                }

                // Make sure the file extension is lowercase for case sensitive filesystems
                // Always changes extension to lowercase
                operation = MediaTool.OperationName(
                    nameof(processFile.MakeExtensionLowercaseAsync)
                );
                if (!await processFile.MakeExtensionLowercaseAsync(killToken, stopToken))
                {
                    // Error
                    result = false;
                    break;
                }

                // Read the media info
                operation = MediaTool.OperationName(nameof(processFile.GetMediaPropsAsync));
                if (
                    !await processFile.GetMediaPropsAsync(true, killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Verify the container before a step rewrites the file
                // Conditional on Verify option
                operation = MediaTool.OperationName(nameof(processFile.VerifyContainerAsync));
                if (
                    !await processFile.VerifyContainerAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Conditional on Verify option
                operation = MediaTool.OperationName(
                    nameof(processFile.VerifySubtitleEncodingAsync)
                );
                if (
                    !await processFile.VerifySubtitleEncodingAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // ReMux non-MKV containers using MKV file extensions
                // Conditional on ReMux option, fails if not Matroska and ReMux is not enabled
                operation = MediaTool.OperationName(nameof(processFile.RemuxNonMkvContainerAsync));
                if (
                    !await processFile.RemuxNonMkvContainerAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // ReMux to remove extra video tracks
                // Conditional on ReMux option, fails if more than one video track and ReMux not enabled
                operation = MediaTool.OperationName(
                    nameof(processFile.RemuxRemoveExtraVideoTracksAsync)
                );
                if (
                    !await processFile.RemuxRemoveExtraVideoTracksAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Verify track counts are supported
                // No more than one video track, audio or video track
                operation = nameof(processFile.VerifyTrackCounts);
                if (!processFile.VerifyTrackCounts() || stopToken.IsCancellationRequested)
                {
                    // Error
                    result = false;
                    break;
                }

                // ReMux tracks that share a UID, before the first step that edits tracks in place
                // Conditional on ReMux option, fails if tracks share a UID and ReMux not enabled
                operation = MediaTool.OperationName(
                    nameof(processFile.RemuxDuplicateTrackUidsAsync)
                );
                if (
                    !await processFile.RemuxDuplicateTrackUidsAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                int changesBeforeCleanup = processFile.ChangeCount;

                // Remove all cover art attachments or video tracks that interfere with processing logic
                // Conditional on ReMux option, fails if cover art other than the only video is present and ReMux not enabled
                operation = MediaTool.OperationName(nameof(processFile.RemoveCoverArtAsync));
                if (
                    !await processFile.RemoveCoverArtAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Remove tags, titles, and attachments
                // Conditional on RemoveTags option
                operation = MediaTool.OperationName(nameof(processFile.RemoveTagsAsync));
                if (
                    !await processFile.RemoveTagsAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Test that the file extension and container type is MKV and all media info should be valid
                operation = nameof(processFile.VerifyMediaInfo);
                if (!processFile.VerifyMediaInfo())
                {
                    // Error
                    result = false;
                    break;
                }

                // Repair tracks with metadata errors
                // Conditional on AutoRepair option
                operation = MediaTool.OperationName(nameof(processFile.RepairMetadataErrorsAsync));
                if (
                    !await processFile.RepairMetadataErrorsAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Repair Matroska container structure that cannot be Direct Played
                // Conditional on Verify option
                operation = MediaTool.OperationName(
                    nameof(processFile.RepairMatroskaStructureAsync)
                );
                if (
                    !await processFile.RepairMatroskaStructureAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Remove EIA-EIA-608 and CTA-708 Closed Captions from the video stream
                // Conditional on RemoveClosedCaptions option
                operation = MediaTool.OperationName(nameof(processFile.RemoveClosedCaptionsAsync));
                if (
                    !await processFile.RemoveClosedCaptionsAsync(true, killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // DeInterlace interlaced content
                // Conditional on DeInterlace option
                operation = MediaTool.OperationName(nameof(processFile.DeInterlaceAsync));
                if (
                    !await processFile.DeInterlaceAsync(true, killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Change all tracks with an unknown language to the default language
                // Conditional on SetUnknownLanguage option
                operation = MediaTool.OperationName(
                    nameof(processFile.SetUnknownLanguageTracksAsync)
                );
                if (
                    !await processFile.SetUnknownLanguageTracksAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Remove all the unwanted language tracks
                // Conditional on RemoveUnwantedLanguageTracks option
                operation = MediaTool.OperationName(
                    nameof(processFile.RemoveUnwantedLanguageTracksAsync)
                );
                if (
                    !await processFile.RemoveUnwantedLanguageTracksAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // TODO: RemoveUnwantedLanguageTracksAsync() and RemoveDuplicateTracksAsync() both remux and are logically separate.
                // They could be combined to complete in one remux operation.

                // Remove all the duplicate tracks
                // Conditional on RemoveDuplicateTracks option
                operation = MediaTool.OperationName(nameof(processFile.RemoveDuplicateTracksAsync));
                if (
                    !await processFile.RemoveDuplicateTracksAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Clear redundant Default track flags
                // Conditional on SetTrackFlags option
                operation = MediaTool.OperationName(nameof(processFile.RepairDefaultFlagsAsync));
                if (
                    !await processFile.RepairDefaultFlagsAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Re-Encode formats that cannot be direct-played
                // Conditional on ReEncode option
                operation = MediaTool.OperationName(nameof(processFile.ReEncodeAsync));
                if (
                    !await processFile.ReEncodeAsync(true, killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Verify media streams, and repair if possible
                // Conditional on Verify and AutoRepair options
                operation = MediaTool.OperationName(nameof(processFile.VerifyAndRepairAsync));
                if (
                    !await processFile.VerifyAndRepairAsync(killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // FfMpeg or HandBrake could undo the previous cleanup, repeat cleanup
                // Split so the reported operation names the actual failing step
                if (processFile.ChangeCount > changesBeforeCleanup)
                {
                    operation = MediaTool.OperationName(
                        nameof(processFile.DeInterlaceAfterRepairAsync)
                    );
                    if (
                        !await processFile.DeInterlaceAfterRepairAsync(killToken, stopToken)
                        || stopToken.IsCancellationRequested
                    )
                    {
                        result = false;
                        break;
                    }
                    operation = MediaTool.OperationName(nameof(processFile.RemoveCoverArtAsync));
                    if (
                        !await processFile.RemoveCoverArtAsync(killToken, stopToken)
                        || stopToken.IsCancellationRequested
                    )
                    {
                        result = false;
                        break;
                    }
                    operation = MediaTool.OperationName(nameof(processFile.RemoveTagsAsync));
                    if (
                        !await processFile.RemoveTagsAsync(killToken, stopToken)
                        || stopToken.IsCancellationRequested
                    )
                    {
                        result = false;
                        break;
                    }
                    operation = MediaTool.OperationName(
                        nameof(processFile.RepairMetadataErrorsAsync)
                    );
                    if (
                        !await processFile.RepairMetadataErrorsAsync(killToken, stopToken)
                        || stopToken.IsCancellationRequested
                    )
                    {
                        result = false;
                        break;
                    }
                    operation = MediaTool.OperationName(
                        nameof(processFile.RepairMatroskaStructureAsync)
                    );
                    if (
                        !await processFile.RepairMatroskaStructureAsync(killToken, stopToken)
                        || stopToken.IsCancellationRequested
                    )
                    {
                        result = false;
                        break;
                    }
                    operation = MediaTool.OperationName(
                        nameof(processFile.RemoveClosedCaptionsAsync)
                    );
                    if (
                        !await processFile.RemoveClosedCaptionsAsync(true, killToken, stopToken)
                        || stopToken.IsCancellationRequested
                    )
                    {
                        result = false;
                        break;
                    }
                    operation = MediaTool.OperationName(
                        nameof(processFile.SetUnknownLanguageTracksAsync)
                    );
                    if (
                        !await processFile.SetUnknownLanguageTracksAsync(killToken, stopToken)
                        || stopToken.IsCancellationRequested
                    )
                    {
                        result = false;
                        break;
                    }
                    operation = MediaTool.OperationName(
                        nameof(processFile.RemoveUnwantedLanguageTracksAsync)
                    );
                    if (
                        !await processFile.RemoveUnwantedLanguageTracksAsync(killToken, stopToken)
                        || stopToken.IsCancellationRequested
                    )
                    {
                        result = false;
                        break;
                    }
                    operation = MediaTool.OperationName(
                        nameof(processFile.RemoveDuplicateTracksAsync)
                    );
                    if (
                        !await processFile.RemoveDuplicateTracksAsync(killToken, stopToken)
                        || stopToken.IsCancellationRequested
                    )
                    {
                        result = false;
                        break;
                    }
                    operation = MediaTool.OperationName(
                        nameof(processFile.RepairDefaultFlagsAsync)
                    );
                    if (
                        !await processFile.RepairDefaultFlagsAsync(killToken, stopToken)
                        || stopToken.IsCancellationRequested
                    )
                    {
                        result = false;
                        break;
                    }
                }

                // Restore the file timestamp
                operation = MediaTool.OperationName(nameof(processFile.SetLastWriteTimeUtcAsync));
                if (
                    !await processFile.SetLastWriteTimeUtcAsync(lastWriteTime, killToken, stopToken)
                    || stopToken.IsCancellationRequested
                )
                {
                    // Error
                    result = false;
                    break;
                }

                // Re-verify the tool info is correctly recorded
                operation = nameof(processFile.VerifyMediaInfo);
                if (!processFile.VerifyMediaInfo())
                {
                    // Error
                    result = false;
                    break;
                }

                // Success
                result = true;
                break;
            }
        }
        catch (Exception e)
            when (!stopToken.IsCancellationRequested
                && Log.Logger.LogAndHandle(e, MediaTool.OperationName(nameof(ProcessFileAsync)))
            )
        {
            // An exception says nothing about the media, so fail the file without deleting it
            result = false;
            skipped = true;
        }

        bool modified = processFile?.Modified ?? false;
        if (!result)
        {
            failedOperation = operation;
        }

        // Update state if we opened a file for processing
        if (processFile != null)
        {
            // Delete, register, or mark a failed file so it is not processed again
            if (!result && !skipped)
            {
                _ = await processFile.HandleFailedFileAsync(
                    operation ?? nameof(ProcessFile),
                    killToken,
                    stopToken
                );
                invalidReason = processFile.InvalidReason;
            }

            // Return current state and file info
            state = processFile.State;
            processName = processFile.FileInfo.FullName;
        }
        return new ProcessFileResult(
            result,
            ignored,
            modified,
            state,
            processName,
            failedOperation,
            invalidReason,
            processFile?.InvalidMedia ?? default
        );
    }

    public static bool DeleteEmptyFolders(
        IEnumerable<string> folderList,
        CancellationToken stopToken,
        Func<string, bool>? keepFolder = null,
        IReadOnlySet<string>? rootFolders = null,
        IEnumerable<string>? emptiedFolders = null
    )
    {
        // Conditional
        if (!Program.Config.ProcessOptions.DeleteEmptyFolders)
        {
            return true;
        }

        Log.Information("Deleting empty folders ...");

        // Delete all empty folders
        bool fatalError = false;
        int totalDeleted = 0;
        int totalFailed = 0;
        try
        {
            folderList
                .AsParallel()
                .WithDegreeOfParallelism(Program.Options.ThreadCount)
                .WithCancellation(stopToken)
                .ForAll(folder =>
                {
                    // Handle cancel request
                    stopToken.ThrowIfCancellationRequested();

                    // Delete empty folders
                    Log.Debug("Looking for empty folders in {Folder}", folder);
                    try
                    {
                        (int deleted, int failed) = DeleteEmptyDirectories(
                            folder,
                            keepFolder,
                            rootFolders
                        );
                        _ = Interlocked.Add(ref totalDeleted, deleted);
                        _ = Interlocked.Add(ref totalFailed, failed);
                    }
                    catch (Exception e) when (Log.Logger.LogAndHandle(e))
                    {
                        _ = Interlocked.Increment(ref totalFailed);
                    }
                });

            // One at a time, since folders can share a parent that empties with the last of them
            foreach (string folder in emptiedFolders ?? [])
            {
                stopToken.ThrowIfCancellationRequested();
                (int deleted, int failed) = DeleteEmptyParents(folder, rootFolders);
                totalDeleted += deleted;
                totalFailed += failed;
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled
            fatalError = true;
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            // Error
            fatalError = true;
        }

        Log.Logger.LogOverrideContext().Information("Deleted folders : {Deleted}", totalDeleted);

        return !fatalError && totalFailed == 0;
    }

    private static (int Deleted, int Failed) DeleteEmptyDirectories(
        string directory,
        Func<string, bool>? keepFolder,
        IReadOnlySet<string>? rootFolders
    )
    {
        int deleted = 0;
        int failed = 0;

        // Find all directories in this directory, not all subdirectories, we will call recursively
        foreach (DirectoryInfo dirInfo in GetSubfolders(directory))
        {
            if (keepFolder?.Invoke(dirInfo.FullName) == true)
            {
                continue;
            }

            // Call recursively for this directory
            (int subDeleted, int subFailed) = DeleteEmptyDirectories(
                dirInfo.FullName,
                keepFolder,
                rootFolders
            );
            deleted += subDeleted;
            failed += subFailed;

            // Test for files and directories, if none, delete this directory, but never a root folder
            if (rootFolders?.Contains(dirInfo.FullName) == true || !IsEmptyFolder(dirInfo))
            {
                continue;
            }
            (int emptyDeleted, int emptyFailed) = DeleteEmptyDirectory(dirInfo.FullName);
            deleted += emptyDeleted;
            failed += emptyFailed;
        }

        return (deleted, failed);
    }

    private static DirectoryInfo[] GetSubfolders(string directory)
    {
        try
        {
            return new DirectoryInfo(directory).GetDirectories("*", SearchOption.TopDirectoryOnly);
        }
        catch (DirectoryNotFoundException)
        {
            LogFolderGone(directory);
            return [];
        }
    }

    private static bool IsEmptyFolder(DirectoryInfo dirInfo)
    {
        try
        {
            return !dirInfo.EnumerateFileSystemInfos().Any();
        }
        catch (DirectoryNotFoundException)
        {
            LogFolderGone(dirInfo.FullName);
            return false;
        }
    }

    private static void LogFolderGone(string directory) =>
        Log.Debug("Folder no longer exists : {Folder}", directory);

    // Deletes the folder, then each parent it leaves empty, up to but not including a root folder
    private static (int Deleted, int Failed) DeleteEmptyParents(
        string directory,
        IReadOnlySet<string>? rootFolders
    )
    {
        int deleted = 0;
        try
        {
            while (
                rootFolders?.Contains(directory) != true
                && IsEmptyFolder(new DirectoryInfo(directory))
            )
            {
                (int emptyDeleted, int emptyFailed) = DeleteEmptyDirectory(directory);
                if (emptyDeleted == 0)
                {
                    return (deleted, emptyFailed);
                }
                deleted++;
                directory = Path.GetDirectoryName(directory)!;
            }
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            return (deleted, 1);
        }
        return (deleted, 0);
    }

    private static (int Deleted, int Failed) DeleteEmptyDirectory(string directory)
    {
        bool gone = false;
        bool result = FileDelete.TryDelete(
            LogEventLevel.Information,
            "folder",
            "Empty",
            directory,
            path =>
            {
                try
                {
                    Directory.Delete(path);
                }
                catch (DirectoryNotFoundException)
                {
                    gone = true;
                    LogFolderGone(path);
                }
            }
        );
        return !result ? (0, 1)
            : gone ? (0, 0)
            : (1, 0);
    }

    public static async Task<(bool Result, bool WriteFailed)> ProcessFilesAsync(
        List<string> fileList,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Log active options
        Log.Logger.LogOverrideContext()
            .Information(
                "Process Options: TestSnippets: {TestSnippets}, QuickScan: {QuickScan}, FileIgnoreList: {FileIgnoreList}, ThreadCount: {ThreadCount}, Process file count: {Count}",
                Program.Options.TestSnippets,
                Program.Options.QuickScan,
                Program.Config.ProcessOptions.FileIgnoreList.Count,
                Program.Options.ThreadCount,
                fileList.Count
            );

        // Process all the files
        ProcessResultJsonSchema resultsJson = new();
        Lock resultLock = new();
        (bool ret, _) = await ProcessDriver.ProcessFilesAsync(
            fileList,
            MediaTool.OperationName(nameof(ProcessFilesAsync)),
            false,
            async fileName =>
            {
                // Process the file
                ProcessFileResult fileResult = await ProcessFileAsync(
                    fileName,
                    killToken,
                    stopToken
                );

                // Cancelled
                if (stopToken.IsCancellationRequested)
                {
                    return false;
                }

                // Ignored do not add to results
                if (fileResult.Ignored)
                {
                    return fileResult.Result;
                }

                // Per-outcome metrics: this is the only place the State flags are known
                Metrics.RecordStates(fileResult.State);
                if (fileResult.Modified)
                {
                    Metrics.RecordModified();
                }
                if ((fileResult.State & SidecarFile.StatesType.VerifyFailed) != 0)
                {
                    Metrics.RecordVerifyFailed();
                }

                // Save result
                lock (resultLock)
                {
                    resultsJson.Results.Results.Add(
                        new()
                        {
                            Result = fileResult.Result,
                            OriginalFileName = fileName,
                            NewFileName = fileResult.ProcessName,
                            Modified = fileResult.Modified,
                            State = fileResult.State,
                            FailedOperation = fileResult.FailedOperation,
                            InvalidReason = fileResult.InvalidReason,
                            InvalidMedia = fileResult.InvalidMedia,
                        }
                    );
                }

                return fileResult.Result;
            },
            stopToken
        );

        return (ret, !FinishProcessing(resultsJson));
    }

    internal static bool FinishProcessing(ProcessResultJsonSchema resultsJson)
    {
        bool writesSucceeded = true;

        // Errors
        List<ProcessResultJsonSchema.ProcessResult> errorResults =
        [
            .. resultsJson.Results.Results.Where(item => !item.Result),
        ];
        errorResults.ForEach(item =>
            Log.Logger.LogOverrideContext()
                .Information(
                    "Error: {Reason} : {FileName}",
                    item.State == SidecarFile.StatesType.None ? item.FailedOperation ?? "Unknown"
                        : item.FailedOperation == null ? item.State.ToString()
                        : $"{item.State}, {item.FailedOperation}",
                    item.NewFileName
                )
        );

        // Modified
        List<ProcessResultJsonSchema.ProcessResult> modifiedResults =
        [
            .. resultsJson.Results.Results.Where(item => item.Modified),
        ];
        Log.Logger.LogOverrideContext()
            .Information("Modified files : {Count}", modifiedResults.Count);
        modifiedResults.ForEach(item =>
            Log.Logger.LogOverrideContext()
                .Information("Modified: {State} : {FileName}", item.State, item.NewFileName)
        );

        // Verify failed
        List<ProcessResultJsonSchema.ProcessResult> failedResults =
        [
            .. resultsJson.Results.Results.Where(item =>
                item.State.HasFlag(SidecarFile.StatesType.VerifyFailed)
            ),
        ];
        Log.Logger.LogOverrideContext()
            .Information("VerifyFailed files : {Count}", failedResults.Count);
        failedResults.ForEach(item =>
            Log.Logger.LogOverrideContext()
                .Information("VerifyFailed: {State} : {FileName}", item.State, item.NewFileName)
        );

        // Updated ignore file list
        if (
            Program.Config.VerifyOptions.RegisterInvalidFiles
            && !RegisterInvalidFiles(
                [.. resultsJson.Results.Results.Where(item => item.InvalidReason != null)],
                Program.Options.SettingsFile
            )
        )
        {
            writesSucceeded = false;
        }

        // Write the process results to file
        if (!string.IsNullOrEmpty(Program.Options.ResultsFile))
        {
            // Add result summaries
            errorResults.ForEach(item => resultsJson.Results.Errors.Files.Add(item.NewFileName));
            resultsJson.Results.Errors.Total = errorResults.Count;
            modifiedResults.ForEach(item =>
                resultsJson.Results.Modified.Files.Add(item.NewFileName)
            );
            resultsJson.Results.Modified.Total = modifiedResults.Count;
            failedResults.ForEach(item =>
                resultsJson.Results.VerifyFailed.Files.Add(item.NewFileName)
            );
            resultsJson.Results.VerifyFailed.Total = failedResults.Count;

            // Sort by file name to simplify comparison with previous results
            resultsJson.Results.Results.Sort(
                (x, y) =>
                    string.Compare(x.OriginalFileName, y.OriginalFileName, StringComparison.Ordinal)
            );
            resultsJson.Results.Errors.Files.Sort(StringComparer.Ordinal);
            resultsJson.Results.Modified.Files.Sort(StringComparer.Ordinal);
            resultsJson.Results.VerifyFailed.Files.Sort(StringComparer.Ordinal);

            // Set version info
            resultsJson.SetVersionInfo();

            // Write to results JSON file
            Log.Information("Writing results file : {ResultsFile}", Program.Options.ResultsFile);
            try
            {
                ProcessResultJsonSchema.ToFile(Program.Options.ResultsFile, resultsJson);
            }
            catch (Exception e) when (Log.Logger.LogAndHandle(e))
            {
                Log.Error(
                    "Failed to write results file : {ResultsFile}",
                    Program.Options.ResultsFile
                );
                writesSucceeded = false;
            }
        }

        return writesSucceeded;
    }

    // Set when a settings write fails, so the next call retries it
    internal static bool s_ignoreListWritePending;

    // Entries added by this run that the settings file does not hold yet
    internal static readonly HashSet<string> s_ignoreListAdded =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    internal static bool RegisterInvalidFiles(
        List<ProcessResultJsonSchema.ProcessResult> invalidResults,
        string settingsFile
    )
    {
        // Add invalid items to the ignore list
        HashSet<string> ignoreList = Program.Config.ProcessOptions.FileIgnoreList;
        bool modified = false;
        foreach (ProcessResultJsonSchema.ProcessResult item in invalidResults)
        {
            // The batch can run for hours after the verdict, so another program can replace the file
            if (new SidecarFile(item.NewFileName).GetMediaIdentity() != item.InvalidMedia)
            {
                Log.Warning(
                    "Media file changed after it was judged invalid, not registering it : {FileName}",
                    item.NewFileName
                );
                continue;
            }
            if (ignoreList.Add(item.NewFileName))
            {
                _ = s_ignoreListAdded.Add(item.NewFileName);
                modified = true;
            }
        }

        // Prune entries for missing files, but only where the parent folder exists, an unmounted share keeps its entries
        modified |= ignoreList.RemoveWhere(IsMissingFile) > 0;

        // Update JSON settings if modified, or if an earlier write failed
        if (!modified && !s_ignoreListWritePending)
        {
            return true;
        }
        try
        {
            // Another instance must not write between this read and write
            using FileStream? settingsLock = PersistentFile.Lock(settingsFile);

            // The file can hold edits made since startup, or entries from another instance
            ConfigFileJsonSchema config = Program.Config;
            if (File.Exists(settingsFile))
            {
                config = ConfigFileJsonSchema.FromFile(settingsFile);
                config.ProcessOptions.FileIgnoreList.UnionWith(s_ignoreListAdded);
                _ = config.ProcessOptions.FileIgnoreList.RemoveWhere(IsMissingFile);
            }
            Log.Information(
                "Updating FileIgnoreList entries ({Count}) in settings file : {SettingsFile}",
                config.ProcessOptions.FileIgnoreList.Count,
                settingsFile
            );
            ConfigFileJsonSchema.ToFile(settingsFile, config);
            s_ignoreListAdded.Clear();
            s_ignoreListWritePending = false;
            return true;
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            Log.Error("Failed to update settings file : {SettingsFile}", settingsFile);
            s_ignoreListWritePending = true;
            return false;
        }
    }

    private static bool IsMissingFile(string fileName)
    {
        string? folder = Path.GetDirectoryName(fileName);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder) || File.Exists(fileName))
        {
            return false;
        }

        // File.Exists hides access and IO errors, and is case sensitive on Linux, so list the folder
        // Names are compared directly because a pattern treats asterisk and question mark as wildcards
        try
        {
            string name = Path.GetFileName(fileName);
            EnumerationOptions options = new() { AttributesToSkip = 0, IgnoreInaccessible = false };
            return !Directory
                .EnumerateFiles(folder, "*", options)
                .Any(item =>
                    Path.GetFileName(item).Equals(name, StringComparison.OrdinalIgnoreCase)
                );
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            return false;
        }
    }
}
