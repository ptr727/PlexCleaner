using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Serilog.Events;

namespace PlexCleaner;

[SuppressMessage(
    "Maintainability",
    "CA1515:Consider making public types internal",
    Justification = "Plugin assemblies compile against this type"
)]
public class ProcessFile
{
    // HDR10 (SMPTE ST 2086) or HDR10+ (SMPTE ST 2094) (Using MediaInfo tags)
    private static readonly List<string> s_hdr10FormatList =
    [
        MediaInfo.HDR10Format,
        MediaInfo.HDR10PlusFormat,
    ];

    // ReEncode audio unless video is H264, H265 or AV1 (using MediaInfo tags)
    private static readonly List<string> s_reEncodeVideoOnAudioReEncodeList =
    [
        MediaInfo.H264Format,
        MediaInfo.H265Format,
        MediaInfo.AV1Format,
    ];

    private SidecarFile _sidecarFile;

    // Classification of the file's own stream verify, it chooses the repair
    private VerifyResult _lastVerifyResult;

    // What the last media verify of this file named, not that of a repair output
    private VerifyDamage _verifyDamage = VerifyDamage.None;

    // A bitrate analysis a tool error ended was not measured, so Verified stays unset for a retry
    private bool _bitrateToolError;

    // A rename blocked by an existing file says nothing about the media
    private bool _renameCollision;

    // An interlace scan skipped for undecodable video runs once more after a repair or re-encode rewrites it
    private bool _interlaceScanSkipped;
    private bool _interlaceRescan;
    private bool _verifyDeferred;

    // Null until a step's first call reads what an earlier run left, a later call follows this run
    private bool? _coverArtRemains;
    private bool _containerVerified;

    // An in place edit changes no subtitle, so only a rewrite makes a clean subtitle check stale
    private int _editCount;
    private int? _subtitlesVerifiedAt;

    // This run saved VerifyFailed after a full read
    private bool _failureRead;
    private bool? _trackFlagsDoNotStick;

    public ProcessFile(string mediaFile)
    {
        FileInfo = new FileInfo(mediaFile);
        _sidecarFile = new SidecarFile(FileInfo);
    }

    internal MediaProps FfProbeProps { get; private set; } = null!;
    internal MediaProps MkvMergeProps { get; private set; } = null!;
    internal MediaProps MediaInfoProps { get; private set; } = null!;
    public SidecarFile.StatesType State => _sidecarFile.State;
    public FileInfo FileInfo { get; private set; }

    // Only a verdict judged in this run deletes or registers a failed file
    public string? InvalidReason { get; private set; }

    // The media the verdict is about
    public (long Length, string Hash) InvalidMedia { get; private set; }

    public int ChangeCount { get; private set; }

    public bool Modified => ChangeCount > 0;

    // Call before saving a failure state, so the next run tries a file again that does not read
    private async Task<bool> SetInvalidAsync(
        string reason,
        CancellationToken stopToken,
        bool alreadyRead = false
    )
    {
        if (!alreadyRead && !await CanReadMediaAsync(stopToken))
        {
            return false;
        }
        InvalidReason ??= reason;
        return true;
    }

    public bool DeleteMismatchedSidecarFile()
    {
        // Is this a sidecar file
        if (!SidecarFile.IsSidecarFile(FileInfo))
        {
            // Nothing to do
            return true;
        }

        // Get the matching MKV file
        string mediaFile = SidecarFile.GetMkvName(FileInfo);

        // Does the media file exist
        if (File.Exists(mediaFile))
        {
            // File exists, nothing more to do
            return true;
        }

        // Media file does not exists, delete this sidecar file
        FileDelete.Delete(
            LogEventLevel.Information,
            "sidecar file",
            "No matching MKV file",
            FileInfo.FullName
        );

        // File deleted, do not continue processing
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.FileDeleted;
        return false;
    }

    public bool DeleteNonMkvFile()
    {
        // If MKV file nothing to do
        if (SidecarFile.IsMkvFile(FileInfo))
        {
            return true;
        }

        // Only delete if the option is enabled else just skip
        if (!Program.Config.ProcessOptions.DeleteUnwantedExtensions)
        {
            Log.Warning("Skipping non-MKV file : {FileName}", FileInfo.FullName);
            return false;
        }

        // Non-MKV file, delete
        FileDelete.Delete(
            LogEventLevel.Warning,
            "non-MKV file",
            "Unwanted extension",
            FileInfo.FullName
        );

        // File deleted, do not continue processing
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.FileDeleted;
        return false;
    }

    [SuppressMessage(
        "Globalization",
        "CA1308:Normalize strings to uppercase",
        Justification = "The extension is written in lowercase"
    )]
    public async Task<bool> MakeExtensionLowercaseAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Is the extension lowercase
        string lowerExtension = FileInfo.Extension.ToLowerInvariant();
        if (FileInfo.Extension.Equals(lowerExtension, StringComparison.Ordinal))
        {
            return true;
        }

        // Detected: file extension is not lowercase
        Log.Warning(
            "Uppercase file extension detected : Extension: {Extension} : {FileName}",
            FileInfo.Extension,
            FileInfo.FullName
        );

        // Make the extension lowercase
        Log.Information("Making file extension lowercase : {FileName}", FileInfo.FullName);
        string lowerName = Path.ChangeExtension(FileInfo.FullName, lowerExtension);
        string stepName = GetRenameStepName(lowerName);
        if (IsRenameCollision(lowerName) || IsRenameCollision(stepName))
        {
            return false;
        }

        // A case-only move on a case-insensitive Linux mount does nothing or fails, so rename through another name
        File.Move(FileInfo.FullName, stepName, false);
        try
        {
            File.Move(stepName, lowerName, false);
        }
        catch
        {
            if (!UndoRename(stepName))
            {
                ChangeCount++;
            }
            throw;
        }

        // Modified filename
        ChangeCount++;
        return await RefreshAsync(lowerName, killToken, stopToken);
    }

    // An MKV name, so a later run processes a stranded file rather than deleting it as a non-MKV file
    public static string GetRenameStepName(string lowerName) =>
        Path.ChangeExtension(lowerName, ".rename.mkv");

    private bool IsRenameCollision(string targetName)
    {
        if (Convert.CanReplace(FileInfo.FullName, targetName))
        {
            return false;
        }
        _renameCollision = true;
        return true;
    }

    private bool UndoRename(string stepName)
    {
        try
        {
            File.Move(stepName, FileInfo.FullName, false);
            return true;
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            // Report where the media is
            FileInfo = new FileInfo(stepName);
            return false;
        }
    }

    public bool IsWriteable() => FileInfo is { Exists: true, IsReadOnly: false };

    public bool IsSidecarAvailable() => _sidecarFile.Exists();

    public bool IsSidecarWriteable() => _sidecarFile.IsWriteable();

    public async Task<bool> RemuxByExtensionAsync(
        bool conditional,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Optional
        if (conditional && !Program.Config.ProcessOptions.ReMux)
        {
            return true;
        }

        // Does the extension match
        if (!Program.Config.ProcessOptions.ReMuxExtensions.Contains(FileInfo.Extension))
        {
            // Nothing to do
            return true;
        }

        // Detected: extension in the ReMux extension list
        Log.Warning(
            "ReMux extension detected : Extension: {Extension} : {FileName}",
            FileInfo.Extension,
            FileInfo.FullName
        );

        // ReMux the file
        Log.Information("Remux file matched by extension : {FileName}", FileInfo.FullName);
        if (IsRenameCollision(Path.ChangeExtension(FileInfo.FullName, ".mkv")))
        {
            return false;
        }

        // The media props are not read yet, so record the file that the check and the remux read
        _sidecarFile.RecordMediaRead();
        if (
            conditional
            && (
                !await VerifyContainerAsync(killToken, stopToken)
                || !await VerifySubtitleEncodingAsync(killToken, stopToken)
            )
        )
        {
            return false;
        }

        // ReMux the file, use the new filename
        (bool success, string outputName) = await ReMuxOrSetInvalidAsync(
            null,
            killToken,
            stopToken
        );
        if (!success)
        {
            return false;
        }

        // Extension may have changed
        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        return await RefreshAsync(outputName, killToken, stopToken);
    }

    public async Task<bool> RemuxNonMkvContainerAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Make sure that MKV named files are Matroska containers
        if (MkvMergeProps.IsContainerMkv())
        {
            // Nothing to do
            return true;
        }

        // Optional, but required for correct processing
        if (!Program.Config.ProcessOptions.ReMux)
        {
            // Error, MKV files must be Matroska, enable ReMux option
            Log.Error(
                "MKV file is not in Matroska format, ReMux option not enabled : Container: {Container} : {FileName}",
                MkvMergeProps.Container,
                FileInfo.FullName
            );
            return false;
        }

        // Detected: MKV file is not a Matroska container
        Log.Warning(
            "Non-Matroska container detected : Container: {Container} : {FileName}",
            MkvMergeProps.Container,
            FileInfo.FullName
        );

        // ReMux the file
        Log.Information(
            "ReMux {Container} to Matroska : {FileName}",
            MkvMergeProps.Container,
            FileInfo.FullName
        );

        // ReMux the file, use the new filename
        (bool success, string outputName) = await ReMuxOrSetInvalidAsync(
            MkvMergeProps,
            killToken,
            stopToken
        );
        if (!success)
        {
            return false;
        }

        // Extension may have changed
        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        return await RefreshAsync(outputName, killToken, stopToken);
    }

    private async Task<(bool Success, string OutputName)> ReMuxOrSetInvalidAsync(
        MediaProps? languageProps,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        (bool success, string outputName, bool rejected) = await ReMuxAsync();
        if (rejected && await CanTryAgainAsync("Remux", stopToken))
        {
            (success, outputName, rejected) = await ReMuxAsync();
            if (rejected)
            {
                _ = await SetInvalidAsync("Remux failed", stopToken);
            }
        }
        return (success, outputName);

        Task<(bool Success, string OutputName, bool Rejected)> ReMuxAsync() =>
            Convert.ReMuxToMkvRejectedAsync(
                FileInfo.FullName,
                languageProps,
                LogMediaReplaced,
                killToken,
                stopToken
            );
    }

    public bool HasMetadataErrors() =>
        FfProbeProps.AnyErrors || MkvMergeProps.AnyErrors || MediaInfoProps.AnyErrors;

    internal bool HasMetadataErrors(TrackProps.StateType stateType) =>
        AnyTrack(item => item.State == stateType);

    // Any of the actions, so a group such as StreamActions can be passed
    internal bool HasMetadataErrors(TrackProps.ActionsType actions) =>
        AnyTrack(item => (item.Actions & actions) != 0);

    private bool AnyTrack(Func<TrackProps, bool> predicate) =>
        FfProbeProps.GetTrackList().Any(predicate)
        || MkvMergeProps.GetTrackList().Any(predicate)
        || MediaInfoProps.GetTrackList().Any(predicate);

    public void ClearMetadataErrors()
    {
        // Clear all the error flags, including per track HasErrors which AnyErrors checks
        FfProbeProps.HasErrors = false;
        MkvMergeProps.HasErrors = false;
        MediaInfoProps.HasErrors = false;
        ClearTrackErrors(FfProbeProps);
        ClearTrackErrors(MkvMergeProps);
        ClearTrackErrors(MediaInfoProps);

        static void ClearTrackErrors(MediaProps mediaProps) =>
            mediaProps
                .GetTrackList()
                .ForEach(item =>
                {
                    item.HasErrors = false;
                    item.State = TrackProps.StateType.None;
                    item.Actions = TrackProps.ActionsType.None;
                });
    }

    public async Task<bool> RepairMetadataErrorsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Flags an earlier run set that are still missing did not stick
        _trackFlagsDoNotStick ??=
            _sidecarFile.State.HasFlag(SidecarFile.StatesType.SetFlags)
            && HasMetadataErrors(TrackProps.ActionsType.SetFlags);

        // Conditional
        if (!Program.Config.VerifyOptions.AutoRepair)
        {
            // If repair is not enabled just clear any error states
            ClearMetadataErrors();
            return true;
        }

        // Do not re-attempt repairs on a file that previously failed to converge, else monitor mode loops
        if (_sidecarFile.State.HasFlag(SidecarFile.StatesType.VerifyFailed))
        {
            ClearMetadataErrors();
            return true;
        }

        // Any metadata errors to repair
        if (!HasMetadataErrors())
        {
            // Nothing to do
            return true;
        }

        // Normalize invalid language tags in place, remuxing cannot fix these
        if (!await RepairLanguageTagsAsync(killToken, stopToken))
        {
            return false;
        }

        // Any metadata errors left to repair after normalizing language tags
        if (!HasMetadataErrors())
        {
            // Done
            return true;
        }

        // Start with remuxing
        if (!await RepairMetadataRemuxAsync(killToken, stopToken))
        {
            return false;
        }

        // Any metadata errors left to repair after remuxing
        if (!HasMetadataErrors())
        {
            // Done
            return true;
        }

        // Set track flags
        if (!await RepairMetadataFlagsAsync(killToken, stopToken))
        {
            return false;
        }

        // Errors a disabled repair leaves are reported, the file is not failed
        ReportUnrepairedMetadataErrors();
        return true;
    }

    private void ReportUnrepairedMetadataErrors()
    {
        // Leaving IETF tags unset is a deliberate opt-out, so it is not a warning
        if (
            !Program.Config.ProcessOptions.SetIetfLanguageTags
            && HasMetadataErrors(TrackProps.ActionsType.SetLanguage)
        )
        {
            Log.Information(
                "IETF language tags not set, SetIetfLanguageTags option not enabled : {FileName}",
                FileInfo.FullName
            );
        }

        (bool removeErrors, bool remuxErrors, bool setLanguageErrors) = GetRemuxErrors();
        if (
            !Program.Config.ProcessOptions.ReMux
            && (removeErrors || remuxErrors || setLanguageErrors)
        )
        {
            Log.Warning(
                "Metadata errors not repaired, ReMux option not enabled : Remove: {Remove}, ReMux: {ReMux}, SetLanguage: {SetLanguage} : {FileName}",
                removeErrors,
                remuxErrors,
                setLanguageErrors,
                FileInfo.FullName
            );
        }

        if (
            !Program.Config.ProcessOptions.SetTrackFlags
            && HasMetadataErrors(TrackProps.ActionsType.SetFlags)
        )
        {
            Log.Warning(
                "Track flags not set, SetTrackFlags option not enabled : {FileName}",
                FileInfo.FullName
            );
        }
    }

    private static bool HasInvalidLanguageTag(TrackProps item) =>
        // ISO 639 or IETF tag is set but cannot be mapped to its counterpart
        (
            !Language.IsUndefined(item.Language)
            && string.IsNullOrEmpty(Language.Lookup.GetIetfFromIso(item.Language))
        )
        || (
            !Language.IsUndefined(item.LanguageIetf)
            && string.IsNullOrEmpty(Language.Lookup.GetIsoFromIetf(item.LanguageIetf))
        );

    private static string ResolveLanguageTag(TrackProps item)
    {
        // A valid IETF tag wins and recovers the ISO 639 tag
        if (
            !Language.IsUndefined(item.LanguageIetf)
            && !string.IsNullOrEmpty(Language.Lookup.GetIsoFromIetf(item.LanguageIetf))
        )
        {
            return item.LanguageIetf;
        }

        // A valid ISO 639 tag recovers the IETF tag
        string ietfFromIso = Language.Lookup.GetIetfFromIso(item.Language);
        if (!Language.IsUndefined(item.Language) && !string.IsNullOrEmpty(ietfFromIso))
        {
            return ietfFromIso;
        }

        // Neither is valid
        return Language.Undefined;
    }

    public async Task<bool> RepairLanguageTagsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Invalid tags cannot be fixed by remuxing as mkvmerge preserves them, set them in place
        // Use MkvMerge for IETF language tags
        // Selected is Invalid, NotSelected is Keep
        SelectMediaProps selectMediaProps = new(MkvMergeProps, HasInvalidLanguageTag);
        if (selectMediaProps.Selected.Count == 0)
        {
            // Nothing to do
            return true;
        }

        // Detected: tracks with invalid language tags
        Log.Warning(
            "Invalid language tags detected : Tracks: {Tracks} : {FileName}",
            selectMediaProps.Selected.Count,
            FileInfo.FullName
        );

        Log.Information("Setting invalid language tags : {FileName}", FileInfo.FullName);
        selectMediaProps.WriteLine("Invalid", "Keep");

        // Recover from the valid tag, else undefined
        // MkvPropEdit sets the legacy language property to this value, the --normalize-language-ietf global
        // option then derives a consistent IETF tag, overwriting the invalid one
        selectMediaProps
            .Selected.GetTrackList()
            .ForEach(item => item.LanguageIetf = ResolveLanguageTag(item));

        // Include undefined to overwrite the invalid tag
        if (
            !await EditInPlaceAsync(() =>
                Tools.MkvPropEdit.SetTrackLanguageAsync(
                    FileInfo.FullName,
                    selectMediaProps.Selected,
                    killToken,
                    stopToken,
                    includeUndefined: true
                )
            )
        )
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.SetLanguage;
        if (!await RefreshAsync(true, killToken, stopToken))
        {
            return false;
        }

        // Stop if the tags are still invalid
        return !MkvMergeProps.GetTrackList().Exists(HasInvalidLanguageTag)
            || await SetVerifyFailedAsync("setting language tags", killToken, stopToken);
    }

    private async Task<bool> SetVerifyFailedAsync(
        string operation,
        CancellationToken killToken,
        CancellationToken stopToken,
        bool alreadyRead = false
    )
    {
        if (!await SetInvalidAsync("Verify failed", stopToken, alreadyRead))
        {
            return false;
        }

        // Mark verify failed so the file is reported
        Log.Error(
            "Verification failed, marking as VerifyFailed : {Operation} : {FileName}",
            operation,
            FileInfo.FullName
        );
        _sidecarFile.State |= SidecarFile.StatesType.VerifyFailed;
        _sidecarFile.State &= ~SidecarFile.StatesType.Verified;
        _sidecarFile.State &= ~SidecarFile.StatesType.Repaired;

        // Only an MKV file has a sidecar
        if (SidecarFile.IsMkvFile(FileInfo))
        {
            _ = await SaveStateAsync(killToken, stopToken);
        }

        // Always returns false to signal the repair did not succeed
        return false;
    }

    public async Task<bool> RepairMetadataRemuxAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        if (!Program.Config.ProcessOptions.ReMux)
        {
            // Done
            return true;
        }

        // Per MkvToolNix docs remux is the recommended approach to correcting language tags
        // Honor Program.Config.ProcessOptions.SetIetfLanguageTags as lots of older media does not have IETF tags set

        // Any tracks need remuxing, evaluate each once and reuse for the detection warning
        (bool removeErrors, bool remuxErrors, bool setLanguageErrors) = GetRemuxErrors();
        if (!removeErrors && !remuxErrors && !setLanguageErrors)
        {
            // Done
            return true;
        }

        // Detected: metadata errors requiring a remux
        Log.Warning(
            "Metadata errors detected : Remove: {Remove}, ReMux: {ReMux}, SetLanguage: {SetLanguage} : {FileName}",
            removeErrors,
            remuxErrors,
            setLanguageErrors,
            FileInfo.FullName
        );

        // A remux can fix a track that would be removed, so keep all tracks first
        if (removeErrors)
        {
            Log.Information("Remux to repair metadata errors : {FileName}", FileInfo.FullName);
            (bool remuxed, string remuxName) = await Convert.ReMuxToMkvAsync(
                FileInfo.FullName,
                MkvMergeProps,
                LogMediaReplaced,
                killToken,
                stopToken
            );
            if (stopToken.IsCancellationRequested || (!remuxed && _sidecarFile.IsMediaReplaced()))
            {
                return false;
            }

            // A track that breaks the remux can still be left out below
            if (remuxed)
            {
                // Refresh
                ChangeCount++;
                _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
                if (!await RefreshAsync(remuxName, killToken, stopToken))
                {
                    return false;
                }
                (removeErrors, remuxErrors, setLanguageErrors) = GetRemuxErrors();
                if (!removeErrors)
                {
                    // Another remux of every track would not fix what this one did not
                    return (!remuxErrors && !setLanguageErrors)
                        || await SetVerifyFailedAsync("remuxing", killToken, stopToken);
                }
            }
        }

        // Start with keeping all tracks
        // Selected is Keep
        // NotSelected is Remove
        SelectMediaProps selectMediaProps = new(MkvMergeProps, true);

        // TODO: Remove is currently only set by MediaInfo for subtitle tracks that need to be removed
        // Mapping of track Id's are non-trivial, use the Matroska header track number to find the matching tracks
        List<TrackProps> mediaInfoRemoveList = MediaInfoProps
            .GetTrackList()
            .FindAll(item => item.State == TrackProps.StateType.Remove);
        List<TrackProps> mkvMergeRemoveList = MkvMergeProps.MatchMediaInfoToMkvMerge(
            mediaInfoRemoveList
        );
        mkvMergeRemoveList.ForEach(item => item.State = TrackProps.StateType.Remove);
        Debug.Assert(mediaInfoRemoveList.Count == mkvMergeRemoveList.Count);

        // To be removed tracks
        selectMediaProps.Move(mkvMergeRemoveList, false);

        // Do not call SetState() on items that are not in scope, further processing is done by state

        // ReMux the file
        Log.Information("Remux to repair metadata errors : {FileName}", FileInfo.FullName);
        selectMediaProps.WriteLine("Keep", "Remove");

        // Conditional with tracks or all tracks
        (bool success, string outputName) =
            selectMediaProps.NotSelected.Count > 0
                ? await Convert.ReMuxToMkvAsync(
                    FileInfo.FullName,
                    selectMediaProps,
                    LogMediaReplaced,
                    killToken,
                    stopToken
                )
                : await Convert.ReMuxToMkvAsync(
                    FileInfo.FullName,
                    MkvMergeProps,
                    LogMediaReplaced,
                    killToken,
                    stopToken
                );
        if (!success)
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        if (!await RefreshAsync(outputName, killToken, stopToken))
        {
            return false;
        }

        // Stop if the remux did not resolve the errors it targets, else monitor mode loops
        (removeErrors, remuxErrors, setLanguageErrors) = GetRemuxErrors();
        return (!removeErrors && !remuxErrors && !setLanguageErrors)
            || await SetVerifyFailedAsync("remuxing", killToken, stopToken);
    }

    // SetLanguage needs a remux only when SetIetfLanguageTags is enabled
    private (bool Remove, bool ReMux, bool SetLanguage) GetRemuxErrors() =>
        (
            HasMetadataErrors(TrackProps.StateType.Remove),
            HasMetadataErrors(TrackProps.ActionsType.ReMux),
            Program.Config.ProcessOptions.SetIetfLanguageTags
                && HasMetadataErrors(TrackProps.ActionsType.SetLanguage)
        );

    public async Task<bool> RemuxRemoveExtraVideoTracksAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        if (MkvMergeProps.Video.Count <= 1)
        {
            // Nothing to do
            return true;
        }

        // Conditional
        if (!Program.Config.ProcessOptions.ReMux)
        {
            // Error, multiple video tracks are not supported, enable ReMux option
            Log.Error(
                "Multiple video tracks not supported, ReMux option not enabled : Video: {TrackCount} : {FileName}",
                MkvMergeProps.Video.Count,
                FileInfo.FullName
            );
            return false;
        }

        // Start with keeping all tracks
        // Selected is Keep
        // NotSelected is Remove
        SelectMediaProps selectMediaProps = new(MkvMergeProps, true);

        // Remove all but the first video track that is not cover art
        // Motion JPEG reads as cover art but can be the video, PNG is a still image
        (VideoProps keepVideo, string reason) = FindMainVideo(MkvMergeProps.Video);
        List<VideoProps> mkvMergeRemoveList = MkvMergeProps.Video.FindAll(item =>
            item != keepVideo
        );
        mkvMergeRemoveList.ForEach(item => item.State = TrackProps.StateType.Remove);

        // To be removed tracks
        selectMediaProps.Move(mkvMergeRemoveList, false);

        // Detected: multiple video tracks
        Log.Warning(
            "Extra video tracks detected : Video: {Video} : {FileName}",
            MkvMergeProps.Video.Count,
            FileInfo.FullName
        );
        Log.Information(
            "Main video selected : Track: {Selected}, Reason: {Reason}, Over: {Others} : {FileName}",
            DescribeTrack(keepVideo),
            reason,
            mkvMergeRemoveList.Select(DescribeTrack),
            FileInfo.FullName
        );

        // ReMux the file
        Log.Information("Remux to remove extra video tracks : {FileName}", FileInfo.FullName);
        selectMediaProps.WriteLine("Keep", "Remove");
        (bool success, string outputName) = await Convert.ReMuxToMkvAsync(
            FileInfo.FullName,
            selectMediaProps,
            LogMediaReplaced,
            killToken,
            stopToken
        );
        if (!success)
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        return await RefreshAsync(outputName, killToken, stopToken);
    }

    internal static (VideoProps Video, string Reason) FindMainVideo(List<VideoProps> videoList)
    {
        List<VideoProps> mainList = videoList.FindAll(item => !item.CoverArt);
        if (mainList.Count > 0)
        {
            return (
                mainList[0],
                mainList.Count < videoList.Count
                    ? "First that is not cover art"
                    : "First in the file"
            );
        }
        List<VideoProps> motionList = videoList.FindAll(item =>
            !item.Codec.Contains("png", StringComparison.OrdinalIgnoreCase)
            && !item.Format.Contains("png", StringComparison.OrdinalIgnoreCase)
        );
        return motionList.Count > 0 && motionList.Count < videoList.Count
            ? (motionList[0], "First cover art that is not PNG")
            : (videoList[0], "First in the file");
    }

    public async Task<bool> RemuxDuplicateTrackUidsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // MkvPropEdit finds a track by its UID, so an edit of a later track that shares one lands on the first
        // MkvMerge reports no UID for a track without one, so two of those share UID 0
        int uidCount = MkvMergeProps.GetTrackList().Select(item => item.Uid).Distinct().Count();
        if (uidCount == MkvMergeProps.Count)
        {
            return true;
        }

        Log.Warning(
            "Duplicate track UIDs detected : Tracks: {Tracks}, Uids: {Uids} : {FileName}",
            MkvMergeProps.Count,
            uidCount,
            FileInfo.FullName
        );

        if (!Program.Config.ProcessOptions.ReMux)
        {
            Log.Error(
                "Duplicate track UIDs not supported, ReMux option not enabled : {FileName}",
                FileInfo.FullName
            );
            return false;
        }

        Log.Information("Remux to repair duplicate track UIDs : {FileName}", FileInfo.FullName);
        (bool success, string outputName) = await Convert.ReMuxToMkvAsync(
            FileInfo.FullName,
            MkvMergeProps,
            LogMediaReplaced,
            killToken,
            stopToken
        );
        if (!success)
        {
            return false;
        }

        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        return await RefreshAsync(outputName, killToken, stopToken);
    }

    public async Task<bool> RepairMetadataFlagsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        if (!Program.Config.ProcessOptions.SetTrackFlags)
        {
            // Done
            return true;
        }

        // Any tracks to set flags on
        if (!HasMetadataErrors(TrackProps.ActionsType.SetFlags))
        {
            // Nothing to do
            return true;
        }

        // Flags that did not stick are not set again, else every run edits the file
        if (_trackFlagsDoNotStick == true)
        {
            Log.Information(
                "Track flags did not stick, not setting again : {FileName}",
                FileInfo.FullName
            );
            return true;
        }

        // Detected: tracks needing flags set
        Log.Warning(
            "Track flags to be set detected : Tracks: {Tracks} : {FileName}",
            MkvMergeProps
                .GetTrackList()
                .Count(item => item.Actions.HasFlag(TrackProps.ActionsType.SetFlags)),
            FileInfo.FullName
        );

        // Already flagged?
        if (_sidecarFile.State.HasFlag(SidecarFile.StatesType.SetFlags))
        {
            Log.Warning(
                "Metadata errors re-detected after setting flags : {FileName}",
                FileInfo.FullName
            );
        }

        // Setting flags
        Log.Information("Setting track flags on media file : {FileName}", FileInfo.FullName);

        // Set flags using MkvMergeInfo
        Debug.Assert(
            MkvMergeProps
                .GetTrackList()
                .Any(item => item.Actions.HasFlag(TrackProps.ActionsType.SetFlags))
        );
        if (
            !await EditInPlaceAsync(() =>
                Tools.MkvPropEdit.SetTrackFlagsAsync(
                    FileInfo.FullName,
                    MkvMergeProps,
                    killToken,
                    stopToken
                )
            )
        )
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.SetFlags;
        if (!await RefreshAsync(true, killToken, stopToken))
        {
            return false;
        }

        // Warn once, the state stops later runs from setting them again
        _trackFlagsDoNotStick = HasMetadataErrors(TrackProps.ActionsType.SetFlags);
        if (_trackFlagsDoNotStick == true)
        {
            Log.Warning(
                "Track flags did not stick, not setting again : {FileName}",
                FileInfo.FullName
            );
        }
        return true;
    }

    public async Task<bool> RepairDefaultFlagsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        if (!Program.Config.ProcessOptions.SetTrackFlags)
        {
            // Done
            return true;
        }

        // Normalize Default flags using MkvMergeInfo
        using PerFileLogLevel.HeldEvents choices = PerFileLogLevel.Hold();
        List<TrackProps> clearList = FindRedundantDefaultTracks(MkvMergeProps);
        if (clearList.Count == 0)
        {
            // Nothing to do
            return true;
        }

        // Detected: redundant Default flags, report Default-flagged count over total track count per
        // type so the reason is visible (1/1 = lone track, 2/4 = multiple defaults)
        Log.Warning(
            "Redundant Default flags detected : Video: {VideoDefault}/{VideoTotal}, Audio: {AudioDefault}/{AudioTotal}, Subtitle: {SubtitleDefault}/{SubtitleTotal} : {FileName}",
            MkvMergeProps.Video.Count(item => item.Flags.HasFlag(TrackProps.FlagsType.Default)),
            MkvMergeProps.Video.Count,
            MkvMergeProps.Audio.Count(item => item.Flags.HasFlag(TrackProps.FlagsType.Default)),
            MkvMergeProps.Audio.Count,
            MkvMergeProps.Subtitle.Count(item => item.Flags.HasFlag(TrackProps.FlagsType.Default)),
            MkvMergeProps.Subtitle.Count,
            FileInfo.FullName
        );
        choices.Write();

        // Re-detected after a previous clearing pass, e.g. reintroduced by re-encoding
        if (_sidecarFile.State.HasFlag(SidecarFile.StatesType.ClearedDefaultFlags))
        {
            Log.Warning("Default flags re-detected after clearing : {FileName}", FileInfo.FullName);
        }

        // Clear the redundant Default flags
        Log.Information("Clearing redundant Default flags : {FileName}", FileInfo.FullName);
        clearList.ForEach(item => item.WriteLine("Default"));
        if (
            !await EditInPlaceAsync(() =>
                Tools.MkvPropEdit.ClearDefaultFlagsAsync(
                    FileInfo.FullName,
                    clearList,
                    killToken,
                    stopToken
                )
            )
        )
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ClearedDefaultFlags;
        return await RefreshAsync(true, killToken, stopToken);
    }

    // Select the Default-flagged tracks to clear, leaving at most one meaningful default per type
    internal static List<TrackProps> FindRedundantDefaultTracks(MediaProps mediaProps)
    {
        List<TrackProps> clearList = [];

        // Video keeps the first default, audio the preferred language then format, subtitles none
        clearList.AddRange(SelectClearableDefaults(mediaProps.Video, KeepFirstTrack));
        clearList.AddRange(SelectClearableDefaults(mediaProps.Audio, FindPreferredDefaultAudio));
        clearList.AddRange(SelectClearableDefaults(mediaProps.Subtitle, _ => null));

        return clearList;
    }

    private static IEnumerable<TrackProps> SelectClearableDefaults(
        IEnumerable<TrackProps> trackList,
        Func<List<TrackProps>, TrackProps?> selectKeeper
    )
    {
        List<TrackProps> tracks = [.. trackList];
        List<TrackProps> defaults =
        [
            .. tracks.Where(item => item.Flags.HasFlag(TrackProps.FlagsType.Default)),
        ];

        // A lone track needs no Default flag
        if (tracks.Count == 1 && defaults.Count == 1)
        {
            Log.Information(
                "Default flag not needed : Track: {Track}, Reason: {Reason} : {FileName}",
                DescribeTrack(defaults[0]),
                "Only track of its type",
                defaults[0].Parent.FileName
            );
            return defaults;
        }

        // Multiple Default flags, keep the selected track and clear the rest
        if (defaults.Count > 1)
        {
            TrackProps? keeper = selectKeeper(defaults);
            if (keeper == null)
            {
                Log.Information(
                    "No Default flag kept : Tracks: {Tracks}, Reason: {Reason} : {FileName}",
                    defaults.Select(DescribeTrack),
                    "Several subtitle tracks are Default",
                    defaults[0].Parent.FileName
                );
            }
            return defaults.Where(item => !ReferenceEquals(item, keeper));
        }

        // Zero or one Default flag is already correct
        return [];
    }

    public async Task<bool> RepairMatroskaStructureAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional on Verify, this is a Direct Play verification check
        if (!Program.Config.ProcessOptions.Verify)
        {
            return true;
        }

        // The structural parse looks for a video track, skip audio only files
        if (MkvMergeProps.Video.Count == 0)
        {
            return true;
        }

        // Do not re-attempt on a file that previously failed to converge
        if (_sidecarFile.State.HasFlag(SidecarFile.StatesType.VerifyFailed))
        {
            return true;
        }

        // Read-only structural check
        if (await GetSeekIndexIssueAsync(stopToken) is not { } issue)
        {
            return false;
        }
        if (issue == MatroskaStructure.SeekIndexIssue.None)
        {
            // Seek index is usable, do not remux valid files
            return true;
        }

        Log.Warning("Matroska seek index unusable, {Issue} : {FileName}", issue, FileInfo.FullName);

        // Can we repair
        if (!Program.Config.VerifyOptions.AutoRepair || !Program.Config.ProcessOptions.ReMux)
        {
            // A parse error counts only after a full read
            return await SetVerifyFailedAsync(
                "Matroska structure check",
                killToken,
                stopToken,
                alreadyRead: issue == MatroskaStructure.SeekIndexIssue.ParseError
            );
        }

        // Remux to rewrite the container structure
        Log.Information("Remux to repair Matroska structure : {FileName}", FileInfo.FullName);
        (bool success, string outputName) = await Convert.ReMuxToMkvAsync(
            FileInfo.FullName,
            MkvMergeProps,
            LogMediaReplaced,
            killToken,
            stopToken
        );
        if (!success)
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        if (!await RefreshAsync(outputName, killToken, stopToken))
        {
            return false;
        }

        // Stop if the remux did not fix the structure, else monitor mode loops
        return await GetSeekIndexIssueAsync(stopToken) is { } remaining
            && (
                remaining == MatroskaStructure.SeekIndexIssue.None
                || await SetVerifyFailedAsync("Matroska structure remux", killToken, stopToken)
            );
    }

    // A read error looks like a structure that does not parse
    // Returns null when the file cannot be read
    private async Task<MatroskaStructure.SeekIndexIssue?> GetSeekIndexIssueAsync(
        CancellationToken stopToken
    )
    {
        MatroskaStructure.SeekIndexIssue issue = MatroskaStructure.GetSeekIndexIssue(
            FileInfo.FullName
        );
        return issue != MatroskaStructure.SeekIndexIssue.ParseError ? issue
            : await CanReadMediaAsync(stopToken)
                ? MatroskaStructure.GetSeekIndexIssue(FileInfo.FullName)
            : null;
    }

    public bool AnyTags() =>
        MkvMergeProps.AnyTags || FfProbeProps.AnyTags || MediaInfoProps.AnyTags;

    public async Task<bool> RemoveTagsAsync(
        CancellationToken killToken,
        CancellationToken stopToken,
        bool ignoreConfig = false
    )
    {
        // Optional
        if (!ignoreConfig && !Program.Config.ProcessOptions.RemoveTags)
        {
            return true;
        }

        // Remove attachments
        if (!await RemoveAttachmentsAsync(killToken, stopToken))
        {
            // Error
            return false;
        }

        // Does the file have tags
        if (!AnyTags())
        {
            // No tags
            return true;
        }

        // Detected: tags present
        Log.Warning(
            "Tags detected : MkvMerge: {MkvMerge}, FfProbe: {FfProbe}, MediaInfo: {MediaInfo} : {FileName}",
            MkvMergeProps.AnyTags,
            FfProbeProps.AnyTags,
            MediaInfoProps.AnyTags,
            FileInfo.FullName
        );

        // Already cleared?
        // Tags can re-appear after running FfMpeg or HandBrake
        if (_sidecarFile.State.HasFlag(SidecarFile.StatesType.ClearedTags))
        {
            Log.Warning("Tags re-detected after clearing : {FileName}", FileInfo.FullName);
        }

        // Remove tags
        Log.Information("Clearing all tags from media file : {FileName}", FileInfo.FullName);

        // Delete the tags
        if (
            !await EditInPlaceAsync(() =>
                Tools.MkvPropEdit.ClearTagsAsync(
                    FileInfo.FullName,
                    MkvMergeProps,
                    killToken,
                    stopToken
                )
            )
        )
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ClearedTags;
        return await RefreshAsync(true, killToken, stopToken);
    }

    public async Task<bool> RemoveAttachmentsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Any attachments, use MkvMergeInfo
        if (MkvMergeProps.Attachments == 0)
        {
            // No attachments
            return true;
        }

        // Detected: attachments present
        Log.Warning(
            "Attachments detected : Attachments: {Attachments} : {FileName}",
            MkvMergeProps.Attachments,
            FileInfo.FullName
        );

        // Already removed?
        if (_sidecarFile.State.HasFlag(SidecarFile.StatesType.RemovedAttachments))
        {
            Log.Warning("Attachments re-detected after clearing : {FileName}", FileInfo.FullName);
        }

        // Remove attachments
        Log.Information("Clearing attachments from media file : {FileName}", FileInfo.FullName);

        // Delete the attachments
        if (
            !await EditInPlaceAsync(() =>
                Tools.MkvPropEdit.ClearAttachmentsAsync(
                    FileInfo.FullName,
                    MkvMergeProps,
                    killToken,
                    stopToken
                )
            )
        )
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.RemovedAttachments;
        return await RefreshAsync(true, killToken, stopToken);
    }

    private bool AnyCoverArt() =>
        MkvMergeProps.HasCovertArt()
        || FfProbeProps.HasCovertArt()
        || MediaInfoProps.HasCovertArt();

    public async Task<bool> RemoveCoverArtAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Cover art an earlier run removed that a tool other than MkvMerge still reports remains
        _coverArtRemains ??=
            _sidecarFile.State.HasFlag(SidecarFile.StatesType.RemovedCoverArt)
            && !MkvMergeProps.HasCovertArt()
            && AnyCoverArt();

        // Any cover art
        if (!AnyCoverArt())
        {
            // Nothing to do
            return true;
        }

        // A Motion JPEG video reads as cover art, removing it would leave no video
        if (MkvMergeProps.HasCovertArt())
        {
            Log.Information(
                "Keeping video that reads as Cover Art, no other video track : {FileName}",
                FileInfo.FullName
            );

            // An attached image that another tool counts as a video track fails the track count check
            bool extraVideo =
                FfProbeProps.Video.Count > MkvMergeProps.Video.Count
                || MediaInfoProps.Video.Count > MkvMergeProps.Video.Count;
            if (!extraVideo)
            {
                return true;
            }
        }

        // Cover art that remained after removing it is not removed again, else every run edits the file
        if (_coverArtRemains == true)
        {
            Log.Information(
                "Cover Art remains after removing, not removing again : {FileName}",
                FileInfo.FullName
            );
            return true;
        }

        // Conditional
        if (!Program.Config.ProcessOptions.ReMux)
        {
            // Error, cover art interferes with processing and must be removed, enable ReMux option
            Log.Error(
                "Cover Art must be removed, ReMux option not enabled : {FileName}",
                FileInfo.FullName
            );
            return false;
        }

        if (MkvMergeProps.HasCovertArt())
        {
            return await RemoveAttachmentsAsync(killToken, stopToken);
        }

        // MkvMerge reports one video track here, and it is not cover art

        // Any FfProbe cover art
        if (FfProbeProps.HasCovertArt() && !await RemoveCoverArtFfProbeAsync(killToken, stopToken))
        {
            // Error
            return false;
        }

        // Any MediaInfo cover art
        if (
            MediaInfoProps.HasCovertArt()
            && !await RemoveCoverArtMediaInfoAsync(killToken, stopToken)
        )
        {
            // Error
            return false;
        }

        // Did we get it all
        if (!AnyCoverArt())
        {
            // Done
            return true;
        }

        // Warn once, the state stops later runs from removing it again
        Log.Warning(
            "Cover Art remains after removing : FfProbe: {FfProbe}, MediaInfo: {MediaInfo} : {FileName}",
            FfProbeProps.HasCovertArt(),
            MediaInfoProps.HasCovertArt(),
            FileInfo.FullName
        );
        _coverArtRemains = true;
        _sidecarFile.State |= SidecarFile.StatesType.RemovedCoverArt;
        return await SaveStateAsync(killToken, stopToken);
    }

    public async Task<bool> RemoveCoverArtMediaInfoAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Any MediaInfo cover art
        if (!MediaInfoProps.HasCovertArt())
        {
            // Nothing to do
            return true;
        }

        // Detected: cover art present
        Log.Warning(
            "Cover Art detected : Format: {Format} : {FileName}",
            MediaInfoProps.Video.First(item => item.CoverArt).Format,
            FileInfo.FullName
        );

        // Remove attachments in place, if any
        if (!await RemoveAttachmentsAsync(killToken, stopToken))
        {
            // Error
            return false;
        }

        // Any MediaInfo cover art
        if (!MediaInfoProps.HasCovertArt())
        {
            // No cover art
            return true;
        }

        // MkvMerge drops attachments by default, the FfMpeg remux fallback would keep them
        Log.Information("Removing Cover Art from media file : {FileName}", FileInfo.FullName);
        if (!await Convert.ReMuxAsync(FileInfo.FullName, LogMediaReplaced, killToken, stopToken))
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        _sidecarFile.State |= SidecarFile.StatesType.RemovedCoverArt;
        return await RefreshAsync(true, killToken, stopToken);
    }

    public async Task<bool> RemoveCoverArtFfProbeAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Any FfProbeInfo cover art
        if (!FfProbeProps.HasCovertArt())
        {
            // No cover art
            return true;
        }

        // Remove attachments, if any
        if (!await RemoveAttachmentsAsync(killToken, stopToken))
        {
            // Error
            return false;
        }

        // Any FfProbeInfo cover art
        if (!FfProbeProps.HasCovertArt())
        {
            // No cover art
            return true;
        }

        // Remove tags, if any
        if (!await RemoveTagsAsync(killToken, stopToken, true))
        {
            // Error
            return false;
        }

        // Done
        return true;
    }

    public async Task<bool> SetUnknownLanguageTracksAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        if (!Program.Config.ProcessOptions.SetUnknownLanguage)
        {
            return true;
        }

        // Select all tracks with unknown languages
        // Use MkvMerge for IETF language tags
        // Selected is Unknown
        // NotSelected is Known
        SelectMediaProps selectMediaProps = FindUnknownLanguageTracks();
        if (selectMediaProps.Selected.Count == 0)
        {
            // Nothing to do
            return true;
        }

        // Detected: tracks with unknown language
        Log.Warning(
            "Unknown language tracks detected : Tracks: {Tracks} : {FileName}",
            selectMediaProps.Selected.Count,
            FileInfo.FullName
        );

        Log.Information(
            "Setting unknown language tracks to {DefaultLanguage} : {FileName}",
            Program.Config.ProcessOptions.DefaultLanguage,
            FileInfo.FullName
        );
        selectMediaProps.WriteLine("Unknown", "Known");

        // Set the track language to the default language
        selectMediaProps
            .Selected.GetTrackList()
            .ForEach(item => item.LanguageIetf = Program.Config.ProcessOptions.DefaultLanguage);

        // Set languages
        if (
            !await EditInPlaceAsync(() =>
                Tools.MkvPropEdit.SetTrackLanguageAsync(
                    FileInfo.FullName,
                    selectMediaProps.Selected,
                    killToken,
                    stopToken
                )
            )
        )
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.SetLanguage;
        return await RefreshAsync(true, killToken, stopToken);
    }

    public async Task<bool> RemoveUnwantedLanguageTracksAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        if (!Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks)
        {
            return true;
        }

        // Use MkvMerge for IETF language tags
        // Selected is Keep
        // NotSelected is Remove
        using PerFileLogLevel.HeldEvents choices = PerFileLogLevel.Hold();
        SelectMediaProps selectMediaProps = FindUnwantedLanguageTracks(MkvMergeProps);
        if (selectMediaProps.NotSelected.Count == 0)
        {
            // Done
            return true;
        }

        // There must be something left to keep
        Debug.Assert(selectMediaProps.Selected.Count > 0);

        // Detected: tracks with unwanted languages
        Log.Warning(
            "Unwanted language tracks detected : Tracks: {Tracks} : {FileName}",
            selectMediaProps.NotSelected.Count,
            FileInfo.FullName
        );
        choices.Write();

        Log.Information("Removing unwanted language tracks : {FileName}", FileInfo.FullName);
        selectMediaProps.WriteLine("Keep", "Remove");

        // ReMux and only keep the selected tracks
        (bool success, string outputName) = await Convert.ReMuxToMkvAsync(
            FileInfo.FullName,
            selectMediaProps,
            LogMediaReplaced,
            killToken,
            stopToken
        );
        if (!success)
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        return await RefreshAsync(outputName, killToken, stopToken);
    }

    public async Task<bool> RemoveDuplicateTracksAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        if (!Program.Config.ProcessOptions.RemoveDuplicateTracks)
        {
            return true;
        }

        // Use MkvMerge logic
        // Selected is Keep
        // NotSelected is Remove
        using PerFileLogLevel.HeldEvents choices = PerFileLogLevel.Hold();
        SelectMediaProps selectMediaProps = FindDuplicateTracks(MkvMergeProps);
        if (selectMediaProps.NotSelected.Count == 0)
        {
            // Done
            return true;
        }

        // There must be something left to keep
        Debug.Assert(selectMediaProps.Selected.Count > 0);

        // Detected: duplicate tracks
        Log.Warning(
            "Duplicate tracks detected : Tracks: {Tracks} : {FileName}",
            selectMediaProps.NotSelected.Count,
            FileInfo.FullName
        );
        choices.Write();

        Log.Information("Removing duplicate tracks : {FileName}", FileInfo.FullName);
        selectMediaProps.WriteLine("Keep", "Remove");

        // ReMux and only keep the specified tracks
        (bool success, string outputName) = await Convert.ReMuxToMkvAsync(
            FileInfo.FullName,
            selectMediaProps,
            LogMediaReplaced,
            killToken,
            stopToken
        );
        if (!success)
        {
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        return await RefreshAsync(outputName, killToken, stopToken);
    }

    private async Task<(
        bool Success,
        VideoProps? VideoProps,
        FfMpegIdetInfo? IdetInfo
    )> FindInterlacedTracksAsync(
        bool conditional,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Return false on error
        // Set videoProps if interlaced, idetInfo is set when detected by the idet scan (null for a metadata flag)

        // Any video tracks
        FfMpegIdetInfo? idetInfo = null;
        if (FfProbeProps.Video.Count == 0)
        {
            // No video tracks
            return (true, null, idetInfo);
        }

        // Are any interlaced metadata flags set
        VideoProps? videoProps = FfProbeProps.Video.Find(item => item.Interlaced)
            ?? MediaInfoProps.Video.Find(item => item.Interlaced)
            ?? MkvMergeProps.Video.Find(item => item.Interlaced);
        if (videoProps != null)
        {
            // Interlaced metadata flag set
            return (true, videoProps, idetInfo);
        }

        // idet on the limited quickscan sample is unreliable, rely on the interlace metadata flags only
        if (Program.Options.QuickScan)
        {
            return (true, videoProps, idetInfo);
        }

        if (
            conditional
            && !_interlaceRescan
            && (
                State.HasFlag(SidecarFile.StatesType.ScannedInterlace)
                || State.HasFlag(SidecarFile.StatesType.Verified)
                || State.HasFlag(SidecarFile.StatesType.VerifyFailed)
                || State.HasFlag(SidecarFile.StatesType.DeInterlaced)
            )
        )
        {
            // Assume not interlaced
            return (true, videoProps, idetInfo);
        }

        // Count the frame types using the idet filter
        _interlaceRescan = false;
        bool counted;
        (counted, idetInfo) = await GetIdetInfoAsync(killToken, stopToken);
        if (!counted)
        {
            // Error, an idet execution or parse failure is unexpected, abort the file so the bug surfaces
            return (false, null, null);
        }
        if (idetInfo == null)
        {
            // Counts from a mostly undecodable stream are unreliable, record no verdict or scan state
            _interlaceScanSkipped = true;
            return (true, videoProps, idetInfo);
        }

        // Idet result
        bool interlaced = idetInfo.IsInterlaced();
        Log.Information(
            "Interlace scan counts : Interlaced: {Interlaced}, Multi: TFF: {MultiTff}, BFF: {MultiBff}, Progressive: {MultiProgressive}, Undetermined: {MultiUndetermined}, Single: TFF: {SingleTff}, BFF: {SingleBff}, Progressive: {SingleProgressive}, Undetermined: {SingleUndetermined}, Repeated: Neither: {RepeatedNeither}, Top: {RepeatedTop}, Bottom: {RepeatedBottom} : {FileName}",
            interlaced,
            idetInfo.MultiFrame.Tff,
            idetInfo.MultiFrame.Bff,
            idetInfo.MultiFrame.Progressive,
            idetInfo.MultiFrame.Undetermined,
            idetInfo.SingleFrame.Tff,
            idetInfo.SingleFrame.Bff,
            idetInfo.SingleFrame.Progressive,
            idetInfo.SingleFrame.Undetermined,
            idetInfo.RepeatedFields.Neither,
            idetInfo.RepeatedFields.Top,
            idetInfo.RepeatedFields.Bottom,
            FileInfo.FullName
        );
        if (!interlaced)
        {
            // Not interlaced, clear the idet info so the caller does not treat it as a detection
            idetInfo = null;
            return (
                await SetScannedAsync(
                    SidecarFile.StatesType.ScannedInterlace,
                    killToken,
                    stopToken
                ),
                videoProps,
                idetInfo
            );
        }

        // Use the first video track from FfProbe
        videoProps = FfProbeProps.Video.First();
        videoProps.Interlaced = true;
        return (true, videoProps, idetInfo);
    }

    private async Task<(bool Success, VideoProps? VideoProps)> FindClosedCaptionTracksAsync(
        bool conditional,
        CancellationToken killToken,
        CancellationToken stopToken,
        bool recordScan = true
    )
    {
        // Return false on error
        // Set videoProps if contains closed captions

        // Any video tracks
        if (FfProbeProps.Video.Count == 0)
        {
            // No video tracks
            return (true, null);
        }

        // Are any closed caption attributes set
        VideoProps? videoProps = FfProbeProps.Video.Find(item => item.ClosedCaptions)
            ?? MediaInfoProps.Video.Find(item => item.ClosedCaptions)
            ?? MkvMergeProps.Video.Find(item => item.ClosedCaptions);
        if (videoProps != null)
        {
            // Attribute set
            return (true, videoProps);
        }

        if (
            conditional
            && (
                State.HasFlag(SidecarFile.StatesType.ScannedCaptions)
                || State.HasFlag(SidecarFile.StatesType.Verified)
                || State.HasFlag(SidecarFile.StatesType.VerifyFailed)
                || State.HasFlag(SidecarFile.StatesType.ClearedCaptions)
            )
        )
        {
            // Assume no closed captions
            return (true, videoProps);
        }

        // Detect closed captions embedded in the video stream
        Log.Information("Finding Closed Captions in video stream : {FileName}", FileInfo.FullName);
        if (
            await Tools.FfProbe.GetClosedCaptionsAsync(FileInfo.FullName, killToken, stopToken)
            is not { } hasClosedCaptions
        )
        {
            // Error
            Log.Logger.LogErrorUnlessStopped(
                "Failed to find Closed Captions in video stream : {FileName}",
                FileInfo.FullName,
                stopToken
            );
            return (false, null);
        }

        // Mark the first video track when captions are present
        if (hasClosedCaptions)
        {
            // Use the first video track from FfProbe
            videoProps = FfProbeProps.Video.First();
            videoProps.ClosedCaptions = true;
            return (true, videoProps);
        }

        return (
            !recordScan
                || Program.Options.QuickScan
                || await SetScannedAsync(
                    SidecarFile.StatesType.ScannedCaptions,
                    killToken,
                    stopToken
                ),
            videoProps
        );
    }

    private async Task<bool> SetScannedAsync(
        SidecarFile.StatesType scanned,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        _sidecarFile.State |= scanned;
        return await SaveStateAsync(killToken, stopToken);
    }

    public async Task<bool> DeInterlaceAsync(
        bool conditional,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        if (conditional && !Program.Config.ProcessOptions.DeInterlace)
        {
            return true;
        }

        // Do we have any interlaced video
        (bool found, VideoProps? videoProps, FfMpegIdetInfo? idetInfo) =
            await FindInterlacedTracksAsync(conditional, killToken, stopToken);
        if (!found)
        {
            // Error
            return false;
        }
        if (videoProps == null)
        {
            // Not interlaced
            return true;
        }

        // Detected: interlaced video, idetInfo is set when the idet scan detected it, else a metadata flag
        if (idetInfo != null)
        {
            // idetInfo is only set when the idet scan detected interlaced content
            (bool interlaced, string reason) = idetInfo.IsInterlacedWithReason();
            Debug.Assert(interlaced);
            Log.Warning(
                "Interlaced video detected : Format: {Format}, Detected by: Idet, {Reason} : {FileName}",
                videoProps.Format,
                reason,
                FileInfo.FullName
            );
        }
        else
        {
            Log.Warning(
                "Interlaced video detected : Format: {Format}, Detected by: Metadata flag : {FileName}",
                videoProps.Format,
                FileInfo.FullName
            );
        }

        // Already deinterlaced?
        if (State.HasFlag(SidecarFile.StatesType.DeInterlaced))
        {
            // A metadata interlace flag can survive deinterlacing, so only an explicit deinterlace repeats it
            if (conditional)
            {
                Log.Warning(
                    "Skipping deinterlace of already deinterlaced media : Track: {Track} : {FileName}",
                    $"{videoProps.Id}:{videoProps.Format}:{videoProps.Codec}",
                    FileInfo.FullName
                );
                return true;
            }
            Log.Warning("Deinterlacing already deinterlaced media : {FileName}", FileInfo.FullName);
        }

        Log.Information("Deinterlacing interlaced media : {FileName}", FileInfo.FullName);
        videoProps.Actions |= TrackProps.ActionsType.DeInterlace;
        videoProps.WriteLine("Interlaced");

        // Create a temp filename for the deinterlaced output
        string deintName = Path.ChangeExtension(FileInfo.FullName, ".tmp9");
        Debug.Assert(FileInfo.FullName != deintName);
        if (!await ConvertUsingHandBrakeAsync(deintName, true, killToken, stopToken))
        {
            Log.Logger.LogErrorUnlessStopped(
                "Failed to deinterlace interlaced media : {FileName}",
                FileInfo.FullName,
                stopToken
            );
            return false;
        }

        // Replace the original only after every rewriting step succeeds
        if (!ReplaceMedia(deintName))
        {
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.DeInterlaced;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        _sidecarFile.State &= ~SidecarFile.VerifyStates;
        return await RefreshAsync(true, killToken, stopToken);
    }

    public async Task<bool> DeInterlaceAfterRepairAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Verified stays unsaved while the rescan is pending, so an interrupted rescan scans again next run
        if (!_interlaceRescan)
        {
            return true;
        }
        _interlaceScanSkipped = false;
        if (!await DeInterlaceAsync(true, killToken, stopToken))
        {
            return false;
        }
        if (_interlaceScanSkipped)
        {
            Log.Warning(
                "Interlace scan skipped again after rewriting the file : {FileName}",
                FileInfo.FullName
            );
            return false;
        }
        if (
            !_verifyDeferred
            || State.HasFlag(SidecarFile.StatesType.DeInterlaced)
            || _bitrateToolError
        )
        {
            return true;
        }
        _sidecarFile.State |= SidecarFile.StatesType.Verified;
        return await SaveStateAsync(killToken, stopToken);
    }

    public async Task<bool> RemoveClosedCaptionsAsync(
        bool conditional,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        if (conditional && !Program.Config.ProcessOptions.RemoveClosedCaptions)
        {
            return true;
        }

        // Do we have any closed captions
        (bool found, VideoProps? videoProps) = await FindClosedCaptionTracksAsync(
            conditional,
            killToken,
            stopToken
        );
        if (!found)
        {
            // Error
            return false;
        }
        if (videoProps == null)
        {
            // No closed captions
            return true;
        }

        // Detected: closed captions in the video stream
        Log.Warning(
            "Closed Captions detected : Format: {Format} : {FileName}",
            videoProps.Format,
            FileInfo.FullName
        );

        // Already removed?
        if (_sidecarFile.State.HasFlag(SidecarFile.StatesType.ClearedCaptions))
        {
            Log.Warning(
                "Closed Captions re-detected after removing : {FileName}",
                FileInfo.FullName
            );
        }

        Log.Information(
            "Removing Closed Captions from video stream : {FileName}",
            FileInfo.FullName
        );
        videoProps.WriteLine("Closed Captions");

        // Get SEI NAL unit based on video format
        int nalUnit = FfMpeg.GetNalUnit(videoProps.Format);
        if (nalUnit == 0)
        {
            // Error
            Log.Error(
                "Unsupported video format for Closed Captions removal : Format: {Format} : {FileName}",
                videoProps.Format,
                FileInfo.FullName
            );
            return false;
        }

        // https://trac.ffmpeg.org/ticket/5283
        // TODO: HDR10+ information may be removed from H265 content
        // Use MediaInfo tags
        VideoProps mediaInfoVideo = MediaInfoProps.Video.First();
        if (
            s_hdr10FormatList.Any(item =>
                mediaInfoVideo.FormatHdr.Contains(item, StringComparison.OrdinalIgnoreCase)
            )
        )
        {
            // TODO: Treating this as an error until verified with actual examples
            // Error
            Log.Error(
                "Removing Closed Captions may remove HDR10+ information : {Format} : {FileName}",
                mediaInfoVideo.FormatHdr,
                FileInfo.FullName
            );
            return false;
        }

        // Create a temp output filename
        string tempName = Path.ChangeExtension(FileInfo.FullName, ".tmp10");
        Debug.Assert(FileInfo.FullName != tempName);

        // Remove Closed Captions
        Log.Information("Removing closed captions using FfMpeg : {FileName}", FileInfo.FullName);
        if (
            !await Tools.FfMpeg.RemoveNalUnitsAsync(
                FileInfo.FullName,
                nalUnit,
                tempName,
                killToken,
                stopToken
            )
        )
        {
            // Error
            Log.Logger.LogErrorUnlessStopped(
                "Failed to remove closed captions using FfMpeg : {FileName}",
                FileInfo.FullName,
                stopToken
            );
            File.Delete(tempName);
            return false;
        }

        // ReMux using MkvMerge after FfMpeg encoding
        if (!await Convert.ReMuxAndRestoreTagsAsync(tempName, MkvMergeProps, killToken, stopToken))
        {
            // Error
            File.Delete(tempName);
            return false;
        }

        // Rename the temp file to the original file
        if (!ReplaceMedia(tempName))
        {
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ClearedCaptions;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        return await RefreshAsync(true, killToken, stopToken);
    }

    public async Task<bool> RemoveSubtitlesAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Only called by MkvProcess, not currently used in Process logic

        // Do we have any subtitles
        if (MkvMergeProps.Subtitle.Count == 0)
        {
            // No subtitles to remove
            return true;
        }

        // Detected: subtitle tracks present
        Log.Warning(
            "Subtitles detected : Subtitle: {Subtitle} : {FileName}",
            MkvMergeProps.Subtitle.Count,
            FileInfo.FullName
        );

        Log.Information("Removing subtitles : {FileName}", FileInfo.FullName);
        MkvMergeProps.Subtitle.ForEach(item => item.WriteLine("Subtitles"));

        // Create a temp output filename
        string tempName = Path.ChangeExtension(FileInfo.FullName, ".tmp6");
        Debug.Assert(FileInfo.FullName != tempName);

        // Remove Subtitles
        if (
            !await Tools.MkvMerge.RemoveSubtitlesAsync(
                FileInfo.FullName,
                tempName,
                killToken,
                stopToken
            )
        )
        {
            // Error
            Log.Logger.LogErrorUnlessStopped(
                "Failed to remove subtitles : {FileName}",
                FileInfo.FullName,
                stopToken
            );
            File.Delete(tempName);
            return false;
        }

        // Rename the temp file to the original file
        if (!ReplaceMedia(tempName))
        {
            return false;
        }

        // Refresh
        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        return await RefreshAsync(true, killToken, stopToken);
    }

    public async Task<bool> ReEncodeAsync(
        bool conditional,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        if (conditional && !Program.Config.ProcessOptions.ReEncode)
        {
            return true;
        }

        // Find all tracks that need re-encoding
        // Use FfProbeInfo for matching logic
        // Selected has the ReEncode action
        // NotSelected is copied
        SelectMediaProps selectMediaProps = FindNeedReEncode();
        if (selectMediaProps.Selected.Count == 0)
        {
            // Done
            return true;
        }

        // Detected: tracks requiring re-encoding
        Log.Warning(
            "Tracks requiring re-encode detected : Tracks: {Tracks} : {FileName}",
            selectMediaProps.Selected.Count,
            FileInfo.FullName
        );

        // Already reencoded?
        if (State.HasFlag(SidecarFile.StatesType.ReEncoded))
        {
            // The encoder output can still match the selection, so only an explicit reencode repeats it
            if (conditional)
            {
                Log.Warning(
                    "Skipping reencode of already reencoded media : Tracks: {Tracks} : {FileName}",
                    selectMediaProps
                        .Selected.GetTrackList()
                        .Select(item => $"{item.Id}:{item.Format}:{item.Codec}"),
                    FileInfo.FullName
                );
                return true;
            }
            Log.Warning("Reencoding already reencoded media : {FileName}", FileInfo.FullName);
        }

        Log.Information("Reencoding required tracks : {FileName}", FileInfo.FullName);
        selectMediaProps.WriteLine("ReEncode", "Passthrough");

        // ReEncode selected tracks, the FfMpeg map keeps the original track order
        (bool success, string outputName) = await Convert.ConvertToMkvAsync(
            FileInfo.FullName,
            selectMediaProps,
            MkvMergeProps,
            LogMediaReplaced,
            killToken,
            stopToken
        );
        if (!success)
        {
            // Convert will log error
            // Error
            return false;
        }

        // Refresh
        ChangeCount++;
        _interlaceRescan |= _interlaceScanSkipped && selectMediaProps.Selected.Video.Count > 0;
        _sidecarFile.State |= SidecarFile.StatesType.ReEncoded;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        _sidecarFile.State &= ~SidecarFile.VerifyStates;
        return await RefreshAsync(outputName, killToken, stopToken);
    }

    public bool VerifyTrackCounts()
    {
        // Use MkvMergeInfo

        // Tooling supports one and only one video track
        if (MkvMergeProps.Video.Count == 0)
        {
            Log.Error("File missing video track : {FileName}", FileInfo.FullName);
            MkvMergeProps.WriteLine("Unsupported");

            // Error
            return false;
        }
        if (MkvMergeProps.Video.Count > 1)
        {
            Log.Error(
                "File has more than one video track : Video: {Video} : {FileName}",
                MkvMergeProps.Video.Count,
                FileInfo.FullName
            );
            MkvMergeProps.WriteLine("Unsupported");

            // Error
            return false;
        }

        // Warn if audio track is missing
        if (MkvMergeProps.Audio.Count == 0)
        {
            Log.Warning("File missing audio : {FileName}", FileInfo.FullName);
            MkvMergeProps.WriteLine("Missing");

            // Warning only
        }

        return true;
    }

    public async Task<(bool Verified, bool CanRepair)> VerifyAsync(
        bool conditional,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Do not set any state, caller will set state

        // Init
        bool canRepair = false;
        _lastVerifyResult = VerifyResult.Clean;
        _bitrateToolError = false;

        // Skip if Verified
        if (conditional && _sidecarFile.State.HasFlag(SidecarFile.StatesType.Verified))
        {
            Debug.Assert(!_sidecarFile.State.HasFlag(SidecarFile.StatesType.VerifyFailed));
            Debug.Assert(!_sidecarFile.State.HasFlag(SidecarFile.StatesType.RepairFailed));
            return (true, canRepair);
        }

        // Skip if VerifyFailed
        if (conditional && _sidecarFile.State.HasFlag(SidecarFile.StatesType.VerifyFailed))
        {
            Debug.Assert(!_sidecarFile.State.HasFlag(SidecarFile.StatesType.Verified));
            Debug.Assert(!_sidecarFile.State.HasFlag(SidecarFile.StatesType.Repaired));
            return (false, canRepair);
        }

        // Verify track counts
        if (!VerifyTrackCounts())
        {
            // Error, can't repair
            return (false, canRepair);
        }

        // Verify HDR profile
        // Warning only
        _ = VerifyHdrProfile();

        // Verify bitrate, sets or clears the BitrateExceeded state
        _bitrateToolError = !await VerifyBitrateAsync(killToken, stopToken);

        // Verify the subtitle tracks first, a file with a damaged one fails whatever a repair does
        _lastVerifyResult = await ConfirmDamageAsync(
            () => VerifySubtitlesAsync(killToken, stopToken),
            stopToken
        );
        if (_lastVerifyResult != VerifyResult.Clean)
        {
            return (false, canRepair);
        }

        // Verify media streams, VerifyAndRepairAsync() stops on a tool error before it reads canRepair
        canRepair = true;
        _lastVerifyResult = await ConfirmDamageAsync(
            () => VerifyOriginalStreamsAsync(killToken, stopToken),
            stopToken
        );

        // Deterministic: pass only when clean, a timestamp-only or decode result is a repairable failure
        return (_lastVerifyResult == VerifyResult.Clean, canRepair);
    }

    // Runs before the first rewrite, since MkvMerge and FfMpeg can drop a damaged part and exit clean
    public async Task<bool> VerifyContainerAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        // A quick scan reads only the start of the file
        if (
            _containerVerified
            || !Program.Config.ProcessOptions.Verify
            || Program.Options.QuickScan
            || _sidecarFile.State.HasFlag(SidecarFile.StatesType.Verified)
        )
        {
            return true;
        }

        VerifyResult verifyResult = await ConfirmDamageAsync(
            () => Tools.FfProbe.VerifyContainerAsync(FileInfo.FullName, killToken, stopToken),
            stopToken
        );
        _containerVerified = verifyResult == VerifyResult.Clean;

        // The next run scans a file again that a signal or a tool error left unchecked
        // A VerifyFailed carried in from an earlier run returns no verdict from this run
        return
            verifyResult == VerifyResult.ContainerError
            && ToolErrorScope.SignalCount == 0
            && !_sidecarFile.State.HasFlag(SidecarFile.StatesType.VerifyFailed)
            ? await SetVerifyFailedAsync(
                "container damage",
                killToken,
                stopToken,
                alreadyRead: true
            )
            : _containerVerified;
    }

    // Runs before the first rewrite, since MkvMerge writes U+FFFD over text that is not UTF-8
    public async Task<bool> VerifySubtitleEncodingAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // VerifyFailed does not skip the check, since a later step can still rewrite the file
        // A remux by extension runs before the media props are read
        if (
            !Program.Config.ProcessOptions.Verify
            || _sidecarFile.State.HasFlag(SidecarFile.StatesType.Verified)
            || (MkvMergeProps is { } readProps && !readProps.Subtitle.Exists(item => !item.IsImage))
        )
        {
            return true;
        }

        VerifyResult verifyResult = await ConfirmDamageAsync(
            () => VerifySubtitlesAsync(killToken, stopToken),
            stopToken
        );
        if (verifyResult == VerifyResult.Clean)
        {
            return true;
        }
        if (verifyResult != VerifyResult.SubtitleError || ToolErrorScope.SignalCount > 0)
        {
            return false;
        }

        // A fresh read, since finding the kept tracks changes them
        if (
            await Tools.MkvMerge.GetMediaPropsAsync(FileInfo.FullName, killToken, stopToken)
            is not { } mediaProps
        )
        {
            return false;
        }
        List<SubtitleProps> trackList = [.. mediaProps.Subtitle];
        if (trackList.TrueForAll(item => item.IsImage))
        {
            return true;
        }

        // Read the tags before an undefined one is set to the default language
        List<bool> windows1252 = [.. trackList.Select(IsWindows1252Track)];
        Log.Information(
            "Checking which subtitle tracks the cleanup steps keep : {FileName}",
            FileInfo.FullName
        );
        List<SubtitleProps> keptList = FindKeptSubtitleTracks(
            mediaProps,
            !_sidecarFile.State.HasFlag(SidecarFile.StatesType.VerifyFailed)
        );

        // FfMpeg and FfProbe pick a track by its position in the FfProbe list
        if (
            (
                FfProbeProps
                ?? await Tools.FfProbe.GetMediaPropsAsync(FileInfo.FullName, killToken, stopToken)
            )
            is not { } ffProbeProps
        )
        {
            return false;
        }
        if (ffProbeProps.Subtitle.Count != trackList.Count)
        {
            Log.Error(
                "Subtitle track lists differ, the damaged track is unknown : MkvMerge: {MkvMerge}, FfProbe: {FfProbe} : {FileName}",
                trackList.Count,
                ffProbeProps.Subtitle.Count,
                FileInfo.FullName
            );
            return await SetSubtitleFailedAsync(killToken, stopToken);
        }

        // Packet bytes are known to be the text only in Matroska
        bool readText = mediaProps.IsContainerMkv();

        List<SubtitleProps> convertList = [];
        List<SubtitleProps> dropList = [];
        bool refused = false;
        for (int index = 0; index < trackList.Count; index++)
        {
            SubtitleProps track = trackList[index];
            if (track.IsImage)
            {
                continue;
            }
            bool kept = keptList.Contains(track);

            SubtitleEncoding encoding = SubtitleEncoding.Utf8;
            if (readText && IsConvertibleSubtitle(track))
            {
                if (
                    await Tools.FfMpeg.ReadSubtitleAsync(
                        FileInfo.FullName,
                        index,
                        track.Codec,
                        killToken,
                        stopToken
                    )
                    is not { } read
                )
                {
                    return false;
                }
                if (!read.Clean)
                {
                    if (kept)
                    {
                        refused = true;
                        LogSubtitleNotConverted(track, "Reading the track reported errors");
                    }
                    else
                    {
                        dropList.Add(track);
                    }
                    continue;
                }
                encoding = SubtitleText.Classify(read.Text);
            }

            if (encoding == SubtitleEncoding.Utf8)
            {
                if (!kept)
                {
                    continue;
                }
                VerifyResult trackResult = await ConfirmDamageAsync(
                    () =>
                        Tools.FfProbe.VerifySubtitleAsync(
                            FileInfo.FullName,
                            index,
                            killToken,
                            stopToken
                        ),
                    stopToken
                );
                if (trackResult == VerifyResult.Clean)
                {
                    continue;
                }
                if (trackResult != VerifyResult.SubtitleError || ToolErrorScope.SignalCount > 0)
                {
                    return false;
                }
                refused = true;
                LogSubtitleNotConverted(track, "Does not decode");
            }
            else if (!kept)
            {
                dropList.Add(track);
            }
            else if (encoding == SubtitleEncoding.Windows1252 && windows1252[index])
            {
                convertList.Add(track);
            }
            else
            {
                refused = true;
                LogSubtitleNotConverted(
                    track,
                    encoding switch
                    {
                        SubtitleEncoding.Mixed => "Holds both UTF-8 and other bytes",
                        SubtitleEncoding.UndefinedByte => "Byte undefined in Windows-1252",
                        SubtitleEncoding.Utf8 or SubtitleEncoding.Windows1252 =>
                            "Language does not use Windows-1252",
                        _ => throw new NotImplementedException(),
                    }
                );
            }
        }

        if (refused)
        {
            return await SetSubtitleFailedAsync(killToken, stopToken);
        }

        // Drop a removed track now, since an earlier remux of every track refuses its text
        bool verifyFailed = _sidecarFile.State.HasFlag(SidecarFile.StatesType.VerifyFailed);
        return (
                convertList.Count == 0
                && (dropList.Count == 0 || !Program.Config.ProcessOptions.ReMux || verifyFailed)
            )
            || (
                verifyFailed
                || !Program.Config.ProcessOptions.ReMux
                || (convertList.Count > 0 && !Program.Config.VerifyOptions.AutoRepair)
                    ? await SetSubtitleFailedAsync(killToken, stopToken)
                    : await ConvertSubtitlesAsync(
                        mediaProps,
                        convertList,
                        dropList,
                        killToken,
                        stopToken
                    )
            );
    }

    // MkvMerge converts no other text codec
    private static bool IsConvertibleSubtitle(SubtitleProps track) =>
        track.Codec is "S_TEXT/UTF8" or "S_TEXT/ASS" or "S_TEXT/SSA" or "S_ASS" or "S_SSA";

    // Every usable tag must agree, a wrong guess writes wrong letters that read as valid UTF-8
    private static bool IsWindows1252Track(TrackProps track)
    {
        List<string> languages = [];
        if (
            !Language.Undefined.Equals(
                Language.Lookup.GetIsoFromIetf(track.LanguageIetf),
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            languages.Add(track.LanguageIetf);
        }
        languages.Add(Language.Lookup.GetIetfFromIso(track.Language));
        _ = languages.RemoveAll(Language.IsUndefined);

        return languages.Count == 0
            ? SubtitleText.IsWindows1252Language(Language.Undefined)
            : languages.TrueForAll(SubtitleText.IsWindows1252Language);
    }

    // The choice of the later language step, this changes the tracks
    internal static List<SubtitleProps> FindKeptSubtitleTracks(
        MediaProps mediaProps,
        bool repairTags
    )
    {
        if (repairTags && Program.Config.VerifyOptions.AutoRepair)
        {
            mediaProps
                .GetTrackList()
                .FindAll(HasInvalidLanguageTag)
                .ForEach(item => item.LanguageIetf = ResolveLanguageTag(item));
        }
        if (Program.Config.ProcessOptions.SetUnknownLanguage)
        {
            mediaProps
                .GetTrackList()
                .FindAll(item => Language.IsUndefined(item.LanguageIetf))
                .ForEach(item => item.LanguageIetf = Program.Config.ProcessOptions.DefaultLanguage);
        }
        return Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks
            ? FindUnwantedLanguageTracks(mediaProps).Selected.Subtitle
            : mediaProps.Subtitle;
    }

    private void LogSubtitleNotConverted(SubtitleProps track, string reason) =>
        Log.Error(
            "Subtitle track not converted to UTF-8 : Track: {Track}, Reason: {Reason} : {FileName}",
            DescribeTrack(track),
            reason,
            FileInfo.FullName
        );

    // A VerifyFailed carried in from an earlier run returns no verdict from this run
    private async Task<bool> SetSubtitleFailedAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        !_sidecarFile.State.HasFlag(SidecarFile.StatesType.VerifyFailed)
        && await SetVerifyFailedAsync("subtitle encoding", killToken, stopToken);

    private async Task<bool> ConvertSubtitlesAsync(
        MediaProps mediaProps,
        List<SubtitleProps> convertList,
        List<SubtitleProps> dropList,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        _ = mediaProps.Subtitle.RemoveAll(dropList.Contains);
        List<SubtitleProps> outputList = mediaProps.Subtitle;
        string tempName = Path.ChangeExtension(FileInfo.FullName, ".tmp13");
        Debug.Assert(FileInfo.FullName != tempName);

        if (convertList.Count > 0)
        {
            Log.Warning(
                "Converting subtitle tracks from Windows-1252 to UTF-8 : Tracks: {Tracks}, Removing: {Removed} : {FileName}",
                convertList.Select(DescribeTrack),
                dropList.Select(DescribeTrack),
                FileInfo.FullName
            );
        }
        else
        {
            Log.Warning(
                "Removing damaged subtitle tracks : Tracks: {Tracks} : {FileName}",
                dropList.Select(DescribeTrack),
                FileInfo.FullName
            );
        }

        for (bool firstTry = true; ; firstTry = false)
        {
            bool written = await Tools.MkvMerge.ConvertSubtitlesAsync(
                FileInfo.FullName,
                tempName,
                convertList.Select(item => item.Id),
                dropList.Count == 0 ? null : mediaProps,
                killToken,
                stopToken
            );
            bool? converted = written
                ? await IsConvertedAsync(tempName, outputList, convertList, killToken, stopToken)
                : null;
            if (converted == true)
            {
                break;
            }

            File.Delete(tempName);
            Log.Logger.LogErrorUnlessStopped(
                convertList.Count > 0
                    ? "Failed to convert subtitle tracks to UTF-8 : {FileName}"
                    : "Failed to remove damaged subtitle tracks : {FileName}",
                FileInfo.FullName,
                stopToken
            );
            if (converted == null)
            {
                return false;
            }
            if (!firstTry)
            {
                return await SetSubtitleFailedAsync(killToken, stopToken);
            }
            if (!await CanTryAgainAsync("Subtitle conversion", stopToken))
            {
                return false;
            }
        }

        if (!ReplaceMedia(tempName))
        {
            return false;
        }

        ChangeCount++;
        _sidecarFile.State |= SidecarFile.StatesType.ReMuxed;
        if (SidecarFile.IsMkvFile(FileInfo))
        {
            return await RefreshAsync(true, killToken, stopToken);
        }

        // Only an MKV file has a sidecar, and the remux by extension that follows reads the media props
        _sidecarFile.RecordMediaRead();
        return true;
    }

    // Null when a tool gave no result
    private static async Task<bool?> IsConvertedAsync(
        string fileName,
        List<SubtitleProps> outputList,
        List<SubtitleProps> convertList,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        if (
            await Tools.MkvMerge.GetMediaPropsAsync(fileName, killToken, stopToken)
            is not { } mediaProps
        )
        {
            return null;
        }
        if (mediaProps.Subtitle.Count != outputList.Count)
        {
            return false;
        }
        foreach (SubtitleProps track in convertList)
        {
            if (
                await Tools.FfMpeg.ReadSubtitleAsync(
                    fileName,
                    outputList.IndexOf(track),
                    track.Codec,
                    killToken,
                    stopToken
                )
                is not { } read
            )
            {
                return null;
            }
            if (
                !read.Clean
                || read.Text.Length == 0
                || SubtitleText.Classify(read.Text) != SubtitleEncoding.Utf8
                || SubtitleText.HasReplacementCharacter(read.Text)
            )
            {
                return false;
            }
        }
        return true;
    }

    private async Task<VerifyResult> VerifySubtitlesAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        if (
            _subtitlesVerifiedAt == ChangeCount - _editCount
            || FfProbeProps is { Subtitle.Count: 0 }
        )
        {
            return VerifyResult.Clean;
        }

        // Only the check before a remux by extension has no media props yet
        VerifyResult verifyResult = await Tools.FfProbe.VerifySubtitlesAsync(
            FileInfo.FullName,
            MkvMergeProps is null,
            killToken,
            stopToken
        );
        if (verifyResult == VerifyResult.Clean)
        {
            _subtitlesVerifiedAt = ChangeCount - _editCount;
        }
        else if (verifyResult == VerifyResult.SubtitleError)
        {
            Log.Logger.LogErrorUnlessStopped(
                "Failed to verify subtitle tracks : {FileName}",
                FileInfo.FullName,
                stopToken
            );
        }
        else if (verifyResult == VerifyResult.ToolError)
        {
            Log.Logger.LogErrorUnlessStopped(
                "Failed to run subtitle verification : {FileName}",
                FileInfo.FullName,
                stopToken
            );
        }
        return verifyResult;
    }

    private async Task<VerifyResult> VerifyOriginalStreamsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        (VerifyResult verifyResult, _verifyDamage) = await VerifyMediaStreamsAsync(
            FileInfo,
            killToken,
            stopToken
        );
        return verifyResult;
    }

    private async Task<(VerifyResult Result, VerifyDamage Damage)> VerifyMediaStreamsAsync(
        FileInfo fileInfo,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Verify
        (VerifyResult verifyResult, VerifyDamage damage) = await Tools.FfMpeg.VerifyMediaAsync(
            fileInfo.FullName,
            FfProbeProps.Audio.Count,
            killToken,
            stopToken
        );

        // Log the classified outcome so a failure is diagnosable, unless it was a cancellation
        if (!stopToken.IsCancellationRequested)
        {
            if (verifyResult == VerifyResult.DecodeError)
            {
                Log.Error("Failed to verify media streams : {FileName}", fileInfo.FullName);
            }
            else if (verifyResult == VerifyResult.ToolError)
            {
                Log.Error(
                    "Failed to run media stream verification : {FileName}",
                    fileInfo.FullName
                );
            }
            else if (verifyResult == VerifyResult.TimestampOnly)
            {
                // Correctable failure, the decision Warning is emitted later if the repair runs
                Log.Information(
                    "Verify detected non-monotonic DTS timestamps : {FileName}",
                    fileInfo.FullName
                );
            }
        }
        return (verifyResult, damage);
    }

    // An unproven verdict retries next run, and a rename collision's sidecar names the other file
    private string? KeepFailedFileReason(CancellationToken stopToken) =>
        _renameCollision ? "Rename collision"
        : stopToken.IsCancellationRequested ? "Cancelled"
        : ToolErrorScope.Count > 0 ? "Tool error"
        : ToolErrorScope.SignalCount > 0 ? "Tool signal"
        : _sidecarFile.IsMediaReplaced() ? "Media changed"
        : null;

    public async Task<bool> HandleFailedFileAsync(
        string failedOperation,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        if (State.HasFlag(SidecarFile.StatesType.ProcessFailed))
        {
            return false;
        }
        // Taken before the check for replaced media, so it is the file that was judged
        if (InvalidReason != null)
        {
            InvalidMedia = _sidecarFile.GetMediaIdentity();
        }
        string? keepReason = KeepFailedFileReason(stopToken);
        if (keepReason != null)
        {
            Log.Information(
                "Keeping failed file : {Reason:l} : {FileName}",
                keepReason,
                FileInfo.FullName
            );
            InvalidReason = null;
            return false;
        }

        if (InvalidReason != null)
        {
            if (Program.Config.VerifyOptions.RegisterInvalidFiles)
            {
                Log.Information(
                    "Registering invalid file : {Reason:l}, {Operation:l} : {FileName}",
                    InvalidReason,
                    failedOperation,
                    FileInfo.FullName
                );
                return false;
            }
            if (
                Program.Config.VerifyOptions.DeleteInvalidFiles
                && DeleteFailedFile($"{InvalidReason}, {failedOperation}")
            )
            {
                return true;
            }
        }

        await SetProcessFailedAsync(failedOperation, killToken, stopToken);
        return false;
    }

    // A failing disk or a lost network share makes healthy media look damaged to the tools
    private async Task<bool> CanReadMediaAsync(CancellationToken stopToken)
    {
        try
        {
            await using FileStream stream = File.OpenRead(FileInfo.FullName);
            await stream.CopyToAsync(Stream.Null, stopToken);
            return true;
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException && Log.Logger.LogAndHandle(e))
        {
            ToolErrorScope.Record();
            return false;
        }
    }

    // A read error that clears fails a step once, so only a step that fails again judges the media
    // The read can take minutes, so the check for replaced media comes after it
    private async Task<bool> CanTryAgainAsync(string operation, CancellationToken stopToken)
    {
        if (!await CanReadMediaAsync(stopToken) || KeepFailedFileReason(stopToken) != null)
        {
            return false;
        }
        Log.Information(
            "Trying again to confirm the failure : {Operation:l} : {FileName}",
            operation,
            FileInfo.FullName
        );
        return true;
    }

    // Damage shows in every run, and a read error that clears does not
    private async Task<VerifyResult> ConfirmDamageAsync(
        Func<Task<VerifyResult>> verify,
        CancellationToken stopToken
    )
    {
        VerifyResult firstResult = await verify();
        if (!IsDamage(firstResult) || ToolErrorScope.SignalCount > 0)
        {
            return firstResult;
        }
        if (!await CanReadMediaAsync(stopToken))
        {
            return VerifyResult.ToolError;
        }
        Log.Information("Verifying again to confirm damage : {FileName}", FileInfo.FullName);
        VerifyResult secondResult = await verify();
        return IsDamage(secondResult) && !await CanReadMediaAsync(stopToken)
            ? VerifyResult.ToolError
            : secondResult;
    }

    private static bool IsDamage(VerifyResult verifyResult) =>
        verifyResult
            is VerifyResult.ContainerError
                or VerifyResult.SubtitleError
                or VerifyResult.DecodeError;

    private async Task SetProcessFailedAsync(
        string failedOperation,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        if (
            !Program.Config.ProcessOptions.UseSidecarFiles
            || !SidecarFile.IsMkvFile(FileInfo)
            || _sidecarFile.ToolInfoFailed
        )
        {
            Log.Information(
                "Keeping failed file : {Reason:l} : {FileName}",
                failedOperation,
                FileInfo.FullName
            );
            return;
        }

        // A verdict or a saved failure has read the file already
        // After a failed in-place edit, only this comparison shows a file replaced during the read
        (long Length, string Hash) media = _sidecarFile.GetMediaIdentity();
        if (
            InvalidReason == null
            && !_failureRead
            && (!await CanReadMediaAsync(stopToken) || _sidecarFile.GetMediaIdentity() != media)
        )
        {
            Log.Information(
                "Keeping failed file : {Reason:l} : {FileName}",
                KeepFailedFileReason(stopToken) ?? "Media changed",
                FileInfo.FullName
            );
            return;
        }
        Log.Warning(
            "Keeping failed file, marking as ProcessFailed : {Operation:l} : {FileName}",
            failedOperation,
            FileInfo.FullName
        );
        _sidecarFile.State |= SidecarFile.StatesType.ProcessFailed;
        if (!await SaveStateAsync(killToken, stopToken))
        {
            Log.Logger.LogErrorUnlessStopped(
                "Failed to save ProcessFailed state : {FileName}",
                FileInfo.FullName,
                stopToken
            );
        }
    }

    public bool DeleteFailedFile(string reason)
    {
        if (!FileDelete.TryDelete(LogEventLevel.Warning, "media file", reason, FileInfo.FullName))
        {
            return false;
        }

        // Set the sidecar state as deleted
        // Media file no longer exists, but in-memory state does
        _sidecarFile.State |= SidecarFile.StatesType.FileDeleted;

        // The media file is gone, so a sidecar left behind does not make the delete fail
        if (SidecarFile.IsMkvFile(FileInfo))
        {
            string sidecarName = SidecarFile.GetSidecarName(FileInfo);
            if (Path.Exists(sidecarName))
            {
                _ = FileDelete.TryDelete(
                    LogEventLevel.Information,
                    "sidecar file",
                    "Media file deleted",
                    sidecarName
                );
            }
        }

        // Return true if deleted
        return true;
    }

    public async Task<bool> VerifyAndRepairAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        if (!Program.Config.ProcessOptions.Verify)
        {
            return true;
        }

        // Verify (verify does not set any state, it just tests state)
        (bool verified, bool canRepair) = await VerifyAsync(true, killToken, stopToken);
        if (verified)
        {
            // A pending interlace rescan saves Verified once it finds the file progressive
            if (_interlaceRescan && !_sidecarFile.State.HasFlag(SidecarFile.StatesType.Verified))
            {
                _verifyDeferred = true;
                return true;
            }

            // Set Verified state if not already set, and not when the bitrate analysis hit a tool error
            if (!_sidecarFile.State.HasFlag(SidecarFile.StatesType.Verified) && !_bitrateToolError)
            {
                _sidecarFile.State |= SidecarFile.StatesType.Verified;
                _sidecarFile.State &= ~SidecarFile.StatesType.VerifyFailed;
                _sidecarFile.State &= ~SidecarFile.StatesType.PostDecodeTimestamps;
                _sidecarFile.State &= ~SidecarFile.StatesType.ProcessFailed;
                Debug.Assert(!_sidecarFile.State.HasFlag(SidecarFile.StatesType.RepairFailed));

                // Update state
                return await SaveStateAsync(killToken, stopToken);
            }

            // Done
            return true;
        }

        // Cancel requested, or the verify did not run, leave the state unchanged
        if (stopToken.IsCancellationRequested || _lastVerifyResult == VerifyResult.ToolError)
        {
            return false;
        }

        // Verify failed and can't repair
        // Or previous repair failed
        // Or repair not enabled
        if (
            !canRepair
            || _sidecarFile.State.HasFlag(SidecarFile.StatesType.RepairFailed)
            || !Program.Config.VerifyOptions.AutoRepair
        )
        {
            // A signal ended a verify, leave the state unchanged so the next run verifies again
            if (ToolErrorScope.SignalCount > 0)
            {
                return false;
            }

            // A VerifyFailed carried in from an earlier run returns no verdict from this run
            // Set VerifyFailed state if not already set
            if (!_sidecarFile.State.HasFlag(SidecarFile.StatesType.VerifyFailed))
            {
                // A track count mismatch fails the file without a verdict
                bool judged = canRepair || _lastVerifyResult == VerifyResult.SubtitleError;
                if (
                    !await (
                        judged
                            ? SetInvalidAsync(
                                "Verify failed",
                                stopToken,
                                alreadyRead: IsDamage(_lastVerifyResult)
                            )
                            : CanReadMediaAsync(stopToken)
                    )
                )
                {
                    return false;
                }

                _failureRead = true;
                _sidecarFile.State |= SidecarFile.StatesType.VerifyFailed;
                _sidecarFile.State &= ~SidecarFile.StatesType.Verified;
                _sidecarFile.State &= ~SidecarFile.StatesType.Repaired;

                // Update state
                _ = await SaveStateAsync(killToken, stopToken);
            }

            // Error
            return false;
        }

        // Sanity check
        Debug.Assert(!_sidecarFile.State.HasFlag(SidecarFile.StatesType.Verified));

        // Non-monotonic DTS takes the timestamp repair ladder
        if (_lastVerifyResult == VerifyResult.TimestampOnly)
        {
            return await RepairTimestampsAndSetStateAsync(killToken, stopToken);
        }

        // Attempt repair, if repair fails the original file will not be modified
        int toolErrors = ToolErrorScope.Count;
        (bool repaired, bool reEncoded) = await RepairAndReVerifyAsync(false, killToken, stopToken);

        // Cancel requested
        if (stopToken.IsCancellationRequested)
        {
            return false;
        }

        // Repair failed
        if (!repaired)
        {
            // A repair tool did not run, a signal ended a verify, or a remux was refused, so no verdict
            if (
                ToolErrorScope.Count != toolErrors
                || ToolErrorScope.SignalCount > 0
                || ToolErrorScope.RefusalCount > 0
            )
            {
                return false;
            }

            // Repair failed and verify failed state
            if (!await SetInvalidAsync("Repair failed", stopToken))
            {
                return false;
            }
            _sidecarFile.State |= SidecarFile.StatesType.VerifyFailed;
            _sidecarFile.State &= ~SidecarFile.StatesType.Verified;
            _sidecarFile.State |= SidecarFile.StatesType.RepairFailed;
            _sidecarFile.State &= ~SidecarFile.StatesType.Repaired;

            // Update state
            _ = await SaveStateAsync(killToken, stopToken);

            // Error
            return false;
        }

        // Verified and repaired state
        return await SetRepairedStateAsync(reEncoded, killToken, stopToken);
    }

    private async Task<bool> SetRepairedStateAsync(
        bool reEncoded,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        _interlaceRescan = _interlaceScanSkipped;
        _verifyDeferred = _interlaceRescan;
        _sidecarFile.State = _interlaceRescan
            ? _sidecarFile.State & ~SidecarFile.StatesType.Verified
            : _sidecarFile.State | SidecarFile.StatesType.Verified;
        _sidecarFile.State &= ~SidecarFile.StatesType.VerifyFailed;
        _sidecarFile.State |= SidecarFile.StatesType.Repaired;
        _sidecarFile.State &= ~SidecarFile.StatesType.RepairFailed;
        _sidecarFile.State &= ~SidecarFile.StatesType.PostDecodeTimestamps;
        _sidecarFile.State &= ~SidecarFile.StatesType.ProcessFailed;
        ChangeCount++;
        if (!await RefreshAsync(true, killToken, stopToken))
        {
            return false;
        }

        // A re-encode changes the bitrate, measure the refreshed media again
        if (reEncoded)
        {
            _bitrateToolError = !await VerifyBitrateAsync(killToken, stopToken);
        }
        if (_bitrateToolError)
        {
            _sidecarFile.State &= ~SidecarFile.StatesType.Verified;
        }
        return await SaveStateAsync(killToken, stopToken);
    }

    private async Task<bool> VerifyBitrateAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Skip if no bitrate limit
        if (Program.Config.VerifyOptions.MaximumBitrate == 0)
        {
            return true;
        }

        // Bitrate over the limited quickscan sample is not representative of the whole file
        if (Program.Options.QuickScan)
        {
            return true;
        }

        // TODO: Verify that bitrate is acceptable for the resolution of the content, i.e. no YIFY, no fake 4K
        // https://4kmedia.org/real-or-fake-4k/
        // https://en.wikipedia.org/wiki/YIFY

        // Calculate bitrate, a failure is a warning and keeps the last measured state
        // Return false only when a tool error ended the analysis
        int toolErrors = ToolErrorScope.Count;
        if (await GetBitrateInfoAsync(killToken, stopToken) is not { } bitrateInfo)
        {
            Log.Warning("Failed to calculate bitrate info : {FileName}", FileInfo.FullName);
            return ToolErrorScope.Count == toolErrors;
        }

        // Print bitrate
        bitrateInfo.WriteLine(FileInfo.FullName);

        // Combined bitrate exceeded threshold
        if (bitrateInfo.CombinedBitrate.Exceeded > 0)
        {
            Log.Warning(
                "Maximum bitrate exceeded : {CombinedBitrate} > {MaximumBitrate} : {FileName}",
                Bitrate.ToBitsPerSecond(bitrateInfo.CombinedBitrate.Maximum),
                Bitrate.ToBitsPerSecond(Program.Config.VerifyOptions.MaximumBitrate / 8),
                FileInfo.FullName
            );

            // Caller must RefreshAsync()
            _sidecarFile.State |= SidecarFile.StatesType.BitrateExceeded;

            // Warning only
        }
        else
        {
            _sidecarFile.State &= ~SidecarFile.StatesType.BitrateExceeded;
        }

        // Audio bitrate exceeds video bitrate, may indicate an error with the video track
        if (bitrateInfo.AudioBitrate.Average > bitrateInfo.VideoBitrate.Average)
        {
            Log.Warning(
                "Audio bitrate exceeds Video bitrate : {AudioBitrate} > {VideoBitrate} : {FileName}",
                Bitrate.ToBitsPerSecond(bitrateInfo.AudioBitrate.Average),
                Bitrate.ToBitsPerSecond(bitrateInfo.VideoBitrate.Average),
                FileInfo.FullName
            );

            // Warning only
        }

        return true;
    }

    private bool VerifyHdrProfile()
    {
        // Verify that HDR profiles are HDR or Dolby Vision Profile 7+
        // If HDR10 compatibility is not reported the video can't play (without funky colors) on non-DV hardware
        // https://en.wikipedia.org/wiki/High-dynamic-range_video
        // https://en.wikipedia.org/wiki/Dolby_Vision

        // From MediaInfo:

        // HDR:
        /*
        <HDR_Format>SMPTE ST 2086</HDR_Format>
        <HDR_Format_Compatibility>HDR10</HDR_Format_Compatibility>
        */

        // Dolby Vision Profile 5
        /*
        <HDR_Format>Dolby Vision</HDR_Format>
        <HDR_Format_Version>1.0</HDR_Format_Version>
        <HDR_Format_Profile>dvhe.05</HDR_Format_Profile>
        <HDR_Format_Level>06</HDR_Format_Level>
        <HDR_Format_Settings>BL+RPU</HDR_Format_Settings>
        */

        // Dolby Vision Profile 7
        /*
        <HDR_Format>Dolby Vision / SMPTE ST 2086</HDR_Format>
        <HDR_Format_Version>1.0 / </HDR_Format_Version>
        <HDR_Format_Profile>dvhe.07 / </HDR_Format_Profile>
        <HDR_Format_Level>06 / </HDR_Format_Level>
        <HDR_Format_Settings>BL+EL+RPU / </HDR_Format_Settings>
        <HDR_Format_Compatibility>Blu-ray / HDR10</HDR_Format_Compatibility>
        */

        // Dolby Vision Profile 8.1
        /*
        <HDR_Format>Dolby Vision / SMPTE ST 2086</HDR_Format>
        <HDR_Format_Version>1.0 / </HDR_Format_Version>
        <HDR_Format_Profile>dvhe.08 / </HDR_Format_Profile>
        <HDR_Format_Level>09 / </HDR_Format_Level>
        <HDR_Format_Settings>BL+RPU / </HDR_Format_Settings>
        <HDR_Format_Compatibility>Blu-ray / HDR10</HDR_Format_Compatibility>
        */

        // Use MediaInfoInfo and find all HDR tracks
        List<VideoProps> hdrTracks = MediaInfoProps.Video.FindAll(videoItem =>
            !string.IsNullOrEmpty(videoItem.FormatHdr)
        );
        if (hdrTracks.Count == 0)
        {
            // No HDR tracks
            return true;
        }

        // Find tracks that are not HDR10 (SMPTE ST 2086) or HDR10+ (SMPTE ST 2094) compatible
        List<VideoProps> nonHdr10Tracks = hdrTracks.FindAll(videoProps =>
            s_hdr10FormatList.All(hdr10Format =>
                !videoProps.FormatHdr.Contains(hdr10Format, StringComparison.OrdinalIgnoreCase)
            )
        );
        nonHdr10Tracks.ForEach(videoItem =>
        {
            Log.Warning(
                "Video is not HDR10 compatible : {Hdr} not in {Hdr10}: {FileName}",
                videoItem.FormatHdr,
                s_hdr10FormatList,
                FileInfo.FullName
            );

            // Warning only
        });

        return true;
    }

    private async Task<(bool Repaired, bool ReEncoded)> RepairAndReVerifyAsync(
        bool remuxOnly,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Sanity check
        Debug.Assert(!_sidecarFile.State.HasFlag(SidecarFile.StatesType.Verified));

        // Trying again may not succeed unless the tools changed
        if (_sidecarFile.State.HasFlag(SidecarFile.StatesType.RepairFailed))
        {
            Log.Warning("Repairing previously repaired media : {FileName}", FileInfo.FullName);
        }

        // TODO: HandBrake sometimes fails with what looks like a remux error
        // ERROR: avformatMux: track 1, av_interleaved_write_frame failed with error 'Invalid argument'
        // M[15:35:43] libhb: work result = 4

        // TODO: FfMpeg fails to decode some files
        // https://trac.ffmpeg.org/search?q=%22Invalid+NAL+unit+size%22&noquickjump=1&milestone=on&ticket=on&wiki=on

        // TODO: FfMpeg x265 requires input resolution to be multiple of chroma subsampling
        // https://stackoverflow.com/questions/50371919/ffmpeg-cannot-open-libx265-encoder-error-initializing-output-stream-00-err
        // http://www.ffmpeg-archive.org/scaling-failed-height-must-be-an-integer-td4671624.html
        // E.g. 1280 x 718 will fail, 1280 x 720 will work
        // https://ffmpeg.org/ffmpeg-filters.html#crop
        // -vf crop='iw-mod(iw,4)':'ih-mod(ih,4)'

        // Tier 1: a plain remux rewrites the container and its timestamps, clearing a demux-visible break
        // such as a non-monotonic DTS without re-encoding
        // MkvMerge also drops the broken bytes of a damaged AC-3 or E-AC-3 track
        if (await TryRemuxRepairAsync(killToken, stopToken))
        {
            return (true, false);
        }
        if (
            stopToken.IsCancellationRequested
            || _sidecarFile.IsMediaReplaced()
            || ToolErrorScope.RefusalCount > 0
        )
        {
            return (false, false);
        }

        // A re-encode passes a post-decode only DTS by dropping the colliding frames
        if (remuxOnly)
        {
            Log.Warning(
                "Non-monotonic DTS is post-decode only, skipping re-encode repair : {FileName}",
                FileInfo.FullName
            );
            return (false, false);
        }

        // Tier 2: re-encode only the damaged tracks, a healthy track keeps its quality
        if (await FindDamagedTracksAsync(killToken, stopToken) is not { } damagedTracks)
        {
            return (false, false);
        }
        if (await TryTrackRepairAsync(damagedTracks, killToken, stopToken))
        {
            return (true, true);
        }
        if (
            stopToken.IsCancellationRequested
            || _sidecarFile.IsMediaReplaced()
            || ToolErrorScope.RefusalCount > 0
        )
        {
            return (false, false);
        }

        // Tier 3: re-encode every track, which fixes decode corruption and timestamp breaks a remux cannot
        bool repaired = await TryRepairAsync(".tmp12", EncodeAllTracksAsync, killToken, stopToken);
        return (repaired, repaired);
    }

    // Writes the repair to a temp file, and replaces the original only when the result verifies clean
    // A timestamp-only result is not clean, a file marked Verified that still fails is skipped by later runs
    private async Task<bool> TryRepairAsync(
        string tempExtension,
        Func<string, CancellationToken, CancellationToken, Task<bool>> writeAsync,
        CancellationToken killToken,
        CancellationToken stopToken,
        Func<string, CancellationToken, CancellationToken, Task<bool>>? checkAsync = null
    )
    {
        string tempName = Path.ChangeExtension(FileInfo.FullName, tempExtension);
        Debug.Assert(FileInfo.FullName != tempName);
        if (
            !await writeAsync(tempName, killToken, stopToken)
            || (await VerifyMediaStreamsAsync(new FileInfo(tempName), killToken, stopToken)).Result
                != VerifyResult.Clean
            || (checkAsync != null && !await checkAsync(tempName, killToken, stopToken))
        )
        {
            File.Delete(tempName);
            return false;
        }
        if (!ReplaceMedia(tempName))
        {
            return false;
        }
        Log.Information("Repair succeeded : {FileName}", FileInfo.FullName);
        return true;
    }

    private async Task<bool> EncodeAllTracksAsync(
        string tempName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        Log.Information(
            "Attempting media repair by reencoding using FfMpeg : {FileName}",
            FileInfo.FullName
        );
        if (
            await Tools.FfMpeg.ConvertToMkvAsync(
                FileInfo.FullName,
                null,
                tempName,
                killToken,
                stopToken
            )
        )
        {
            return await Convert.ReMuxAndRestoreTagsAsync(
                tempName,
                MkvMergeProps,
                killToken,
                stopToken
            );
        }
        if (stopToken.IsCancellationRequested)
        {
            return false;
        }
        Log.Error("Failed to reencode using FfMpeg : {FileName}", FileInfo.FullName);

        // Try again using HandBrake
        File.Delete(tempName);
        Log.Information(
            "Attempting media repair by reencoding using HandBrake : {FileName}",
            FileInfo.FullName
        );
        if (await ConvertUsingHandBrakeAsync(tempName, false, killToken, stopToken))
        {
            return true;
        }
        Log.Logger.LogErrorUnlessStopped(
            "Failed to reencode using HandBrake : {FileName}",
            FileInfo.FullName,
            stopToken
        );
        return false;
    }

    // A named track is damaged even when it decodes clean by itself
    internal static SelectMediaProps SelectDamagedTracks(
        MediaProps mediaProps,
        IReadOnlySet<TrackProps> failedTracks,
        VerifyDamage damage
    )
    {
        // Selected has the ReEncode action
        // NotSelected is copied
        SelectMediaProps selectMediaProps = new(mediaProps, false);
        List<TrackProps> trackList = [.. mediaProps.Video, .. mediaProps.Audio];
        foreach (TrackProps trackProps in trackList)
        {
            if (
                failedTracks.Contains(trackProps)
                || FfMpeg.IsNamedDamaged(trackProps, trackList, damage)
            )
            {
                selectMediaProps.Move(trackProps, true);
            }
        }
        return selectMediaProps;
    }

    // Verify stops at the first error, so decode every track by itself
    // Returns null when a decode did not run
    private async Task<SelectMediaProps?> FindDamagedTracksAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        HashSet<TrackProps> failedTracks = [];
        List<TrackProps> trackList = [.. FfProbeProps.Video, .. FfProbeProps.Audio];
        foreach (TrackProps trackProps in trackList)
        {
            VerifyResult verifyResult = await Tools.FfMpeg.VerifyTrackAsync(
                FileInfo.FullName,
                trackProps,
                trackList,
                killToken,
                stopToken
            );
            if (verifyResult == VerifyResult.ToolError)
            {
                return null;
            }
            if (verifyResult != VerifyResult.Clean)
            {
                _ = failedTracks.Add(trackProps);
            }
        }

        SelectMediaProps selectMediaProps = SelectDamagedTracks(
            FfProbeProps,
            failedTracks,
            _verifyDamage
        );
        SelectVideoForAudioReEncode(selectMediaProps);
        selectMediaProps.SetState(TrackProps.StateType.Keep, TrackProps.StateType.Keep);
        selectMediaProps.SetActions(TrackProps.ActionsType.ReEncode);
        return selectMediaProps;
    }

    private async Task<bool> TryTrackRepairAsync(
        SelectMediaProps damagedTracks,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        if (damagedTracks.Selected.Count == 0)
        {
            Log.Information(
                "No track fails to decode by itself, reencoding all tracks : {FileName}",
                FileInfo.FullName
            );
            return false;
        }
        if (damagedTracks.NotSelected.Video.Count + damagedTracks.NotSelected.Audio.Count == 0)
        {
            Log.Information(
                "No video or audio track can be copied, reencoding all tracks : {FileName}",
                FileInfo.FullName
            );
            return false;
        }

        Log.Information(
            "Attempting media repair by reencoding the damaged tracks using FfMpeg : {FileName}",
            FileInfo.FullName
        );
        damagedTracks.WriteLine("ReEncode", "Passthrough");
        return await TryRepairAsync(
            ".tmp15",
            async (tempName, killToken, stopToken) =>
                await Tools.FfMpeg.ConvertToMkvAsync(
                    FileInfo.FullName,
                    damagedTracks,
                    tempName,
                    killToken,
                    stopToken
                )
                && await Convert.ReMuxAndRestoreTagsAsync(
                    tempName,
                    MkvMergeProps,
                    killToken,
                    stopToken
                ),
            killToken,
            stopToken,
            TrackSpansKeptAsync
        );
    }

    // A clean verify does not prove that a track still plays at the same time
    private async Task<bool> TrackSpansKeptAsync(
        string repaired,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // A snippet is shorter than the original by design
        if (Program.Options.TestSnippets)
        {
            return true;
        }
        if (
            await GetTrackSpansAsync(FileInfo.FullName, killToken, stopToken) is not { } before
            || await GetTrackSpansAsync(repaired, killToken, stopToken) is not { } after
        )
        {
            return false;
        }
        if (!before.Matches(after, SyncToleranceSeconds))
        {
            Log.Information(
                "Reencoding the damaged tracks changed the track timing : {FileName}",
                FileInfo.FullName
            );
            return false;
        }
        return true;
    }

    // Returns false only on cancel, the scan reports and never blocks the HandBrake run
    private async Task<bool> ReportClosedCaptionsDroppedAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // A Verified or VerifyFailed file may never have been scanned with RemoveClosedCaptions off
        if (
            State.HasFlag(SidecarFile.StatesType.ScannedCaptions)
            || State.HasFlag(SidecarFile.StatesType.ClearedCaptions)
        )
        {
            return true;
        }

        // Its own scope, so a scan tool error does not decide the repair outcome
        bool scanned;
        VideoProps? captionVideo;
        using (ToolErrorScope.BeginScope())
        {
            (scanned, captionVideo) = await FindClosedCaptionTracksAsync(
                false,
                killToken,
                stopToken,
                recordScan: false
            );
        }

        if (!scanned)
        {
            if (stopToken.IsCancellationRequested)
            {
                return false;
            }
            Log.Warning(
                "Unknown if HandBrake drops Closed Captions in the video stream : {FileName}",
                FileInfo.FullName
            );
        }
        else if (captionVideo != null)
        {
            Log.Warning(
                "HandBrake drops the Closed Captions in the video stream : Format: {Format} : {FileName}",
                captionVideo.Format,
                FileInfo.FullName
            );
        }
        return true;
    }

    // HandBrake drops WebVTT subtitles, the IETF tags, the track flags, and embedded closed captions
    // It encodes without subtitles, MkvMerge merges the original subtitles back, and the tags and flags are restored
    private async Task<bool> ConvertUsingHandBrakeAsync(
        string outputName,
        bool deInterlace,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        if (!await ReportClosedCaptionsDroppedAsync(killToken, stopToken))
        {
            return false;
        }

        string handBrakeName = Path.ChangeExtension(FileInfo.FullName, ".tmp8");
        Debug.Assert(FileInfo.FullName != handBrakeName);
        if (
            !await Tools.HandBrake.ConvertToMkvAsync(
                FileInfo.FullName,
                handBrakeName,
                deInterlace,
                killToken,
                stopToken
            )
        )
        {
            File.Delete(handBrakeName);
            return false;
        }

        bool merged;
        if (MkvMergeProps.Subtitle.Count == 0)
        {
            Log.Information("Remuxing the HandBrake output : {FileName}", FileInfo.FullName);
            merged = await Tools.MkvMerge.ReMuxToMkvAsync(
                handBrakeName,
                outputName,
                killToken,
                stopToken
            );
        }
        else
        {
            MediaProps subtitleProps = new(MediaTool.ToolType.MkvMerge, FileInfo.FullName);
            subtitleProps.Subtitle.AddRange(MkvMergeProps.Subtitle);
            Log.Information(
                "Remuxing subtitles and the HandBrake output : {FileName}",
                FileInfo.FullName
            );
            merged = await Tools.MkvMerge.MergeToMkvAsync(
                handBrakeName,
                FileInfo.FullName,
                subtitleProps,
                outputName,
                killToken,
                stopToken
            );
        }
        File.Delete(handBrakeName);
        if (!merged)
        {
            Log.Logger.LogErrorUnlessStopped(
                "Failed to merge the HandBrake output : {FileName}",
                FileInfo.FullName,
                stopToken
            );
            File.Delete(outputName);
            return false;
        }

        // The subtitle tracks come from the original with their flags
        MediaProps trackOrder = Convert.GetHandBrakeTrackOrder(MkvMergeProps);
        if (
            !await Convert.RestoreLanguageTagsAsync(outputName, trackOrder, killToken, stopToken)
            || !await Tools.MkvPropEdit.RestoreTrackFlagsAsync(
                outputName,
                [.. trackOrder.Video, .. trackOrder.Audio],
                killToken,
                stopToken
            )
        )
        {
            File.Delete(outputName);
            return false;
        }
        return true;
    }

    private async Task<bool> TryRemuxRepairAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        Log.Information(
            "Attempting media repair by remuxing using MkvMerge : {FileName}",
            FileInfo.FullName
        );
        return await TryRepairAsync(
            ".tmp11",
            (tempName, killToken, stopToken) =>
                Tools.MkvMerge.ReMuxToMkvAsync(FileInfo.FullName, tempName, killToken, stopToken),
            killToken,
            stopToken
        );
    }

    public async Task<bool> RepairTimestampsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Only process Matroska files, the audio timestamp repair does not require a video stream
        if (!SidecarFile.IsMkvFile(FileInfo.FullName))
        {
            return true;
        }

        // Classify the current verify state
        _lastVerifyResult = await VerifySubtitlesAsync(killToken, stopToken);
        if (_lastVerifyResult == VerifyResult.Clean)
        {
            _lastVerifyResult = await VerifyOriginalStreamsAsync(killToken, stopToken);
        }

        // Cancel requested
        if (stopToken.IsCancellationRequested)
        {
            return false;
        }

        switch (_lastVerifyResult)
        {
            case VerifyResult.Clean:
                // Nothing to repair, clear any stale failure flags and mark verified
                _sidecarFile.State |= SidecarFile.StatesType.Verified;
                _sidecarFile.State &= ~SidecarFile.StatesType.VerifyFailed;
                _sidecarFile.State &= ~SidecarFile.StatesType.RepairFailed;
                _sidecarFile.State &= ~SidecarFile.StatesType.PostDecodeTimestamps;
                _sidecarFile.State &= ~SidecarFile.StatesType.ProcessFailed;
                return await SaveStateAsync(killToken, stopToken);
            case VerifyResult.TimestampOnly:
                // Detected non-monotonic DTS, run the timestamp repair ladder
                return await RepairTimestampsAndSetStateAsync(killToken, stopToken);
            case VerifyResult.SubtitleError:
            case VerifyResult.ContainerError:
            case VerifyResult.DecodeError:
                // Genuine decode corruption, not repairable here, leave the state unchanged
                return true;
            case VerifyResult.ToolError:
                // The verify did not run, leave the state unchanged and report the failure
                return false;
            default:
                throw new NotImplementedException();
        }
    }

    private async Task<bool> RepairTimestampsAndSetStateAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Do not touch state on cancellation, a tool that did not run, or a signal-ended verify
        int toolErrors = ToolErrorScope.Count;
        bool ToolFailed() =>
            stopToken.IsCancellationRequested
            || ToolErrorScope.Count != toolErrors
            || ToolErrorScope.SignalCount > 0
            || ToolErrorScope.RefusalCount > 0;

        // A failed packet analysis falls back to the remux and re-encode tiers
        DtsInfo? dtsInfo = (await GetPacketAnalysisAsync(false, killToken, stopToken))?.DtsInfo;
        if (dtsInfo == null)
        {
            if (ToolFailed())
            {
                return false;
            }
            Log.Warning("Failed to analyze packet timestamps : {FileName}", FileInfo.FullName);
        }

        // Escalate from setts to remux to re-encode, and the first clean re-verify wins
        // A post-decode only DTS stops after the remux
        (bool repaired, bool residualPostDecode) = await TryLosslessTimestampRepairAsync(
            dtsInfo,
            killToken,
            stopToken
        );
        if (!repaired && (_sidecarFile.IsMediaReplaced() || ToolErrorScope.RefusalCount > 0))
        {
            return false;
        }
        bool postDecodeOnly = residualPostDecode || DtsInfo.IsPostDecodeOnly(dtsInfo);
        (bool ladderRepaired, bool reEncoded) = repaired
            ? (true, false)
            : await RepairAndReVerifyAsync(postDecodeOnly, killToken, stopToken);
        if (ladderRepaired)
        {
            return await SetRepairedStateAsync(reEncoded, killToken, stopToken);
        }
        if (ToolFailed())
        {
            return false;
        }

        // A post-decode only DTS is a kept failure, not a verdict of invalid media
        if (
            !await (
                postDecodeOnly
                || _sidecarFile.State.HasFlag(SidecarFile.StatesType.PostDecodeTimestamps)
                    ? CanReadMediaAsync(stopToken)
                    : SetInvalidAsync("Repair failed", stopToken)
            )
        )
        {
            return false;
        }

        // No tier could repair the detected DTS, it stays reported as a failure, a detected issue is
        // not cleared
        _failureRead = true;
        _sidecarFile.State |= SidecarFile.StatesType.VerifyFailed;
        _sidecarFile.State &= ~SidecarFile.StatesType.Verified;
        _sidecarFile.State |= SidecarFile.StatesType.RepairFailed;
        _sidecarFile.State &= ~SidecarFile.StatesType.Repaired;

        if (postDecodeOnly)
        {
            _sidecarFile.State |= SidecarFile.StatesType.PostDecodeTimestamps;
        }
        _ = await SaveStateAsync(killToken, stopToken);
        return false;
    }

    private async Task<(bool Repaired, bool ResidualPostDecode)> TryLosslessTimestampRepairAsync(
        DtsInfo? dtsInfo,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // The audio-only setts filter repairs only an audio DTS, so it runs only when no video stream is flagged
        if (dtsInfo == null || !dtsInfo.NonMonotonicIsAudioOnly)
        {
            return (false, false);
        }

        // Rewrite timestamps losslessly to a temp file
        string tempName = Path.ChangeExtension(FileInfo.FullName, ".tmp14");
        Debug.Assert(FileInfo.FullName != tempName);

        // Decision to modify the media, log once at Warning before the rewrite so it shows at Warning level
        Log.Warning("Repairing non-monotonic DTS timestamps : {FileName}", FileInfo.FullName);
        if (
            !await Tools.FfMpeg.SetTimestampsAsync(
                FileInfo.FullName,
                tempName,
                dtsInfo.AudioRepairSteps,
                killToken,
                stopToken
            )
        )
        {
            File.Delete(tempName);
            return (false, false);
        }

        // The MkvMerge pass drops tags and attachments like every other rewrite, and the gate judges its output
        if (!await Convert.ReMuxAsync(tempName, killToken, stopToken))
        {
            File.Delete(tempName);
            return (false, false);
        }

        // Reject unless the payload is byte-identical and the result verifies clean
        if (
            !await TimestampRepairRegressionGateAsync(
                FileInfo.FullName,
                tempName,
                killToken,
                stopToken
            )
        )
        {
            File.Delete(tempName);
            return (false, false);
        }
        (VerifyResult verifyResult, _) = await VerifyMediaStreamsAsync(
            new FileInfo(tempName),
            killToken,
            stopToken
        );
        if (verifyResult != VerifyResult.Clean)
        {
            // A timestamp failure left after setts cleared every demux-visible DTS arises after decode
            bool residualPostDecode =
                verifyResult == VerifyResult.TimestampOnly
                && await GetPacketAnalysisAsync(tempName, false, killToken, stopToken)
                    is { } residualAnalysis
                && DtsInfo.IsPostDecodeOnly(residualAnalysis.DtsInfo);
            File.Delete(tempName);
            return (false, residualPostDecode);
        }
        if (!await Convert.RestoreLanguageTagsAsync(tempName, MkvMergeProps, killToken, stopToken))
        {
            File.Delete(tempName);
            return (false, false);
        }

        // Replace the original with the repaired file
        if (!ReplaceMedia(tempName))
        {
            return (false, false);
        }
        Log.Information("Timestamp repair succeeded : {FileName}", FileInfo.FullName);
        return (true, false);
    }

    // A timestamp nudge must not shift a packet by more than the A/V sync perceptibility threshold
    private const double SyncToleranceSeconds = 0.040;

    private static async Task<bool> TimestampRepairRegressionGateAsync(
        string original,
        string repaired,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Payload must be byte-identical; the streamhash muxer hashes packet data only, not timestamps,
        // so a matching hash proves only the timestamps changed
        if (
            await Tools.FfMpeg.GetStreamHashesAsync(original, killToken, stopToken)
                is not { } beforeHash
            || await Tools.FfMpeg.GetStreamHashesAsync(repaired, killToken, stopToken)
                is not { } afterHash
            || beforeHash.Count != afterHash.Count
            || !beforeHash.All(kvp =>
                afterHash.TryGetValue(kvp.Key, out string? hash) && hash == kvp.Value
            )
        )
        {
            return false;
        }

        // The streamhash proves the samples are identical but not where they play
        return await TimestampRepairSyncPreservedAsync(original, repaired, killToken, stopToken);
    }

    private static async Task<bool> TimestampRepairSyncPreservedAsync(
        string original,
        string repaired,
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        await GetPacketTimesAsync(original, killToken, stopToken) is { } before
        && await GetPacketTimesAsync(repaired, killToken, stopToken) is { } after
        && before.Matches(after, SyncToleranceSeconds);

    private static async Task<PacketTimes?> GetPacketTimesAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        PacketTimes packetTimes = new();
        return await ReadPacketsAsync(fileName, packetTimes.Add, killToken, stopToken)
            ? packetTimes
            : null;
    }

    private static async Task<TrackSpans?> GetTrackSpansAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        TrackSpans trackSpans = new();
        return await ReadPacketsAsync(fileName, trackSpans.Add, killToken, stopToken)
            ? trackSpans
            : null;
    }

    private static Task<bool> ReadPacketsAsync(
        string fileName,
        Action<FfMpegToolJsonSchema.Packet> addPacket,
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        Tools.FfProbe.GetAnalysisPacketsAsync(
            fileName,
            packet =>
            {
                addPacket(packet);
                return true;
            },
            false,
            killToken,
            stopToken
        );

    public async Task<bool> SetLastWriteTimeUtcAsync(
        DateTime lastWriteTimeUtc,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Conditional
        if (!Program.Config.ProcessOptions.RestoreFileTimestamp)
        {
            return true;
        }

        // Setting an unchanged timestamp still raises a change event, and the monitor would never settle
        if (File.GetLastWriteTimeUtc(FileInfo.FullName) == lastWriteTimeUtc)
        {
            return true;
        }

        // The timestamp and the saved state belong to the media last read
        if (LogMediaReplaced())
        {
            return false;
        }

        // Set modified timestamp
        File.SetLastWriteTimeUtc(FileInfo.FullName, lastWriteTimeUtc);

        // Refresh sidecar info
        return await RefreshAsync(true, killToken, stopToken);
    }

    private async Task<bool> RefreshAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Media filename changed
        // Compare case sensitive for Linux support
        Debug.Assert(!string.IsNullOrEmpty(fileName));
        if (!FileInfo.FullName.Equals(fileName, StringComparison.Ordinal))
        {
            // Refresh sidecar file info but preserve existing state, mark as renamed
            FileInfo = new FileInfo(fileName);
            SidecarFile.StatesType state = _sidecarFile.State | SidecarFile.StatesType.FileReNamed;
            _sidecarFile = new SidecarFile(FileInfo) { State = state };
        }

        // Refresh sidecar info
        return await RefreshAsync(true, killToken, stopToken);
    }

    // The edit names tracks of the media last read, so a file that replaced it is not edited
    private async Task<bool> EditInPlaceAsync(Func<Task<bool>> edit)
    {
        if (LogMediaReplaced())
        {
            return false;
        }
        if (await edit())
        {
            _editCount++;
            return true;
        }
        _sidecarFile.EditFailed = true;
        return false;
    }

    // The output was made from the media last read, so it does not overwrite a file that replaced it
    private bool ReplaceMedia(string tempName) =>
        Convert.ReplaceInput(FileInfo.FullName, tempName, FileInfo.FullName, LogMediaReplaced);

    private bool LogMediaReplaced()
    {
        if (!_sidecarFile.IsMediaReplaced())
        {
            return false;
        }
        Log.Warning(
            "Media file changed during processing, keeping it as it is : {FileName}",
            FileInfo.FullName
        );
        return true;
    }

    // Without a sidecar the state is not persisted, and a RefreshAsync() would probe the unchanged media again
    private async Task<bool> SaveStateAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        !Program.Config.ProcessOptions.UseSidecarFiles
        || await RefreshAsync(false, killToken, stopToken);

    private async Task<bool> RefreshAsync(
        bool modified,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Call RefreshAsync() at each processing function exit
        // Set modified to true if the media file has been modified
        // Set modified to false if only the state has been modified

        // Load info from sidecar
        if (Program.Config.ProcessOptions.UseSidecarFiles)
        {
            // Open will read, create, update
            if (!await _sidecarFile.OpenAsync(killToken, stopToken, modified))
            {
                // Failed to read or create sidecar
                return false;
            }

            // Assign results
            FfProbeProps = _sidecarFile.FfProbeProps;
            MkvMergeProps = _sidecarFile.MkvMergeProps;
            MediaInfoProps = _sidecarFile.MediaInfoProps;

            return true;
        }

        // Get info directly from tools
        _sidecarFile.RecordMediaRead();
        if (
            await MediaProps.GetMediaPropsAsync(FileInfo, killToken, stopToken) is not { } toolProps
        )
        {
            return false;
        }

        // Assign results
        MediaInfoProps = toolProps.MediaInfo;
        MkvMergeProps = toolProps.MkvMerge;
        FfProbeProps = toolProps.FfProbe;

        // Print info at Debug; this per-file track dump is diagnostic detail, not a user action
        MediaInfoProps.WriteLine(LogEventLevel.Debug);
        MkvMergeProps.WriteLine(LogEventLevel.Debug);
        FfProbeProps.WriteLine(LogEventLevel.Debug);

        return true;
    }

    public bool VerifyMediaInfo()
    {
        // Comparing track ids generated between media tools are not directly possible
        // MkvMerge and MediaInfo Uid's are the same when reported, Number's and Id's are tool specific

        // Make sure the track counts match
        if (
            FfProbeProps.Audio.Count != MkvMergeProps.Audio.Count
            || MkvMergeProps.Audio.Count != MediaInfoProps.Audio.Count
            || FfProbeProps.Video.Count != MkvMergeProps.Video.Count
            || MkvMergeProps.Video.Count != MediaInfoProps.Video.Count
            || FfProbeProps.Subtitle.Count != MkvMergeProps.Subtitle.Count
            || MkvMergeProps.Subtitle.Count != MediaInfoProps.Subtitle.Count
        )
        {
            // Something is very wrong; bad logic, bad media, bad tools?
            Log.Error("Tool track count discrepancy : {FileName}", FileInfo.FullName);
            MediaInfoProps.WriteLine();
            MkvMergeProps.WriteLine();
            FfProbeProps.WriteLine();

            // Break in debug builds
            Debug.Assert(false);
            return false;
        }

        return true;
    }

    public Task<bool> GetMediaPropsAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) => GetMediaPropsAsync(false, killToken, stopToken);

    internal async Task<bool> GetMediaPropsAsync(
        bool skipProcessFailed,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Only MKV files in production use
        Debug.Assert(SidecarFile.IsMkvFile(FileInfo));

        // Get media info
        bool refreshed = await RefreshAsync(false, killToken, stopToken);
        if (!refreshed && ToolsRejected() && await CanTryAgainAsync("Media tools", stopToken))
        {
            // Update a sidecar that the first try read, else its old media info reads as replaced media
            refreshed = await RefreshAsync(true, killToken, stopToken);
            if (!refreshed && ToolsRejected())
            {
                _ = await SetInvalidAsync("Media tools rejected the file", stopToken);
            }
        }
        if (!refreshed)
        {
            Log.Logger.LogErrorUnlessStopped(
                "Failed to get media tool info : {FileName}",
                FileInfo.FullName,
                stopToken
            );
            return false;
        }

        // A file an earlier run failed is not processed again until the media file changes
        if (skipProcessFailed && _sidecarFile.State.HasFlag(SidecarFile.StatesType.ProcessFailed))
        {
            Log.Warning(
                "Skipping file that failed processing in an earlier run : {FileName}",
                FileInfo.FullName
            );
            return false;
        }

        // Verify that all codecs and tracks are supported
        if (MediaInfoProps.Unsupported || FfProbeProps.Unsupported || MkvMergeProps.Unsupported)
        {
            Log.Error("Unsupported media info : {FileName}", FileInfo.FullName);
            if (MediaInfoProps.Unsupported)
            {
                MediaInfoProps.WriteLine("Unsupported");
            }
            if (MkvMergeProps.Unsupported)
            {
                MkvMergeProps.WriteLine("Unsupported");
            }
            if (FfProbeProps.Unsupported)
            {
                FfProbeProps.WriteLine("Unsupported");
            }
            return false;
        }

        // Done
        return true;

        // Without a sidecar only the media tools can fail
        bool ToolsRejected() =>
            !Program.Config.ProcessOptions.UseSidecarFiles || _sidecarFile.ToolInfoFailed;
    }

    internal async Task<BitrateInfo?> GetBitrateInfoAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        (
            await GetPacketAnalysisAsync(Program.Options.QuickScan, killToken, stopToken)
        )?.BitrateInfo;

    internal Task<(BitrateInfo BitrateInfo, DtsInfo DtsInfo)?> GetPacketAnalysisAsync(
        bool quickScan,
        CancellationToken killToken,
        CancellationToken stopToken
    ) => GetPacketAnalysisAsync(FileInfo.FullName, quickScan, killToken, stopToken);

    private async Task<(BitrateInfo BitrateInfo, DtsInfo DtsInfo)?> GetPacketAnalysisAsync(
        string fileName,
        bool quickScan,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Use the default track, else the first track
        VideoProps? videoProps = FfProbeProps.Video.Find(item =>
            item.Flags.HasFlag(TrackProps.FlagsType.Default)
        );
        videoProps ??= FfProbeProps.Video.FirstOrDefault();
        AudioProps? audioProps = FfProbeProps.Audio.Find(item =>
            item.Flags.HasFlag(TrackProps.FlagsType.Default)
        );
        audioProps ??= FfProbeProps.Audio.FirstOrDefault();

        // Read all packets once, computing the bitrate and the DTS monotonicity in a single pass
        BitrateInfo packetBitrate = new(
            videoProps?.Id ?? -1,
            audioProps?.Id ?? -1,
            Program.Config.VerifyOptions.MaximumBitrate / 8
        );
        DtsInfo packetDts = new();

        if (
            !await Tools.FfProbe.GetAnalysisPacketsAsync(
                fileName,
                packet =>
                {
                    packetBitrate.Add(packet);
                    packetDts.Add(packet);
                    return true;
                },
                quickScan,
                killToken,
                stopToken
            )
        )
        {
            return null;
        }

        // Calculate bitrate
        packetBitrate.Calculate();
        return (packetBitrate, packetDts);
    }

    private async Task<(bool Success, FfMpegIdetInfo? IdetInfo)> GetIdetInfoAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Count the frame types using the idet filter
        (bool counted, FfMpegIdetInfo? idetInfo) = await FfMpegIdetInfo.GetIdetInfoAsync(
            FileInfo.FullName,
            killToken,
            stopToken
        );
        if (!counted)
        {
            // Error
            Log.Logger.LogErrorUnlessStopped(
                "Failed to count interlaced frames : {FileName}",
                FileInfo.FullName,
                stopToken
            );
            return (false, idetInfo);
        }

        return (true, idetInfo);
    }

    internal SelectMediaProps FindUnknownLanguageTracks()
    {
        // IETF languages will only be set for MkvMerge
        // Select all tracks with undefined languages
        // Selected is Unknown
        // NotSelected is Known
        SelectMediaProps selectMediaProps = new(MkvMergeProps, item =>
            Language.IsUndefined(item.LanguageIetf)
        );
        return selectMediaProps;
    }

    internal SelectMediaProps FindNeedReEncode()
    {
        // Filter logic values are based on FfProbe attributes
        // Start with empty selection
        // Selected has the ReEncode action
        // NotSelected is copied
        SelectMediaProps selectMediaProps = new(FfProbeProps);

        // Add audio and video tracks
        // Select tracks matching the reencode lists
        FfProbeProps.Video.ForEach(item =>
            selectMediaProps.Add(
                item,
                Program.Config.ProcessOptions.ReEncodeVideo.Any(item.CompareVideo)
            )
        );
        FfProbeProps.Audio.ForEach(item =>
            selectMediaProps.Add(
                item,
                Program.Config.ProcessOptions.ReEncodeAudioFormats.Contains(item.Format)
            )
        );

        // Keep all subtitles
        selectMediaProps.Add(FfProbeProps.Subtitle, false);

        SelectVideoForAudioReEncode(selectMediaProps);
        selectMediaProps.SetState(TrackProps.StateType.Keep, TrackProps.StateType.Keep);
        selectMediaProps.SetActions(TrackProps.ActionsType.ReEncode);
        return selectMediaProps;
    }

    private void SelectVideoForAudioReEncode(SelectMediaProps selectMediaProps)
    {
        // If we are encoding audio, the video track may need to be reencoded at the same time
        // [matroska @ 00000195b3585c80] Timestamps are unset in a packet for stream 0.
        // [matroska @ 00000195b3585c80] Can't write packet with unknown timestamp
        // av_interleaved_write_frame(): Invalid argument
        if (selectMediaProps.Selected.Audio.Count > 0 && selectMediaProps.Selected.Video.Count == 0)
        {
            // If the video is not H264, H265 or AV1 (by experimentation), then tag the video to also be reencoded
            List<VideoProps> reEncodeVideo = selectMediaProps.NotSelected.Video.FindAll(item =>
                !s_reEncodeVideoOnAudioReEncodeList.Contains(
                    item.Format,
                    StringComparer.OrdinalIgnoreCase
                )
            );
            if (reEncodeVideo.Count > 0)
            {
                selectMediaProps.Move(reEncodeVideo, true);
                Log.Warning(
                    "Audio reencoding requires video reencoding : Audio: {FormatA}, Video: {FormatV} : {FileName}",
                    selectMediaProps.Selected.Audio.Select(item => $"{item.Format}:{item.Codec}"),
                    reEncodeVideo.Select(item => $"{item.Format}:{item.Codec}:{item.Profile}"),
                    FileInfo.FullName
                );
            }
        }
    }

    internal static SelectMediaProps FindDuplicateTracks(MediaProps mkvMergeProps)
    {
        // IETF languages will only be set for MkvMerge
        // Start with all tracks as NotSelected
        // Selected is Keep
        // NotSelected is Remove
        SelectMediaProps selectMediaProps = new(mkvMergeProps, false);

        // Get a track list
        List<TrackProps> trackList = mkvMergeProps.GetTrackList();

        // Get a list of all the IETF track languages
        List<string> languageList = Language.GetLanguageList(trackList);

        // Map each language to its corresponding track list
        List<List<TrackProps>> tracksByLanguage =
        [
            .. languageList.Select(language =>
                trackList.FindAll(item =>
                    language.Equals(item.LanguageIetf, StringComparison.OrdinalIgnoreCase)
                )
            ),
        ];

        List<TrackProps> defaultList = [];
        List<TrackProps> originalList = [];
        foreach (List<TrackProps> trackLanguageList in tracksByLanguage)
        {
            // Keep all tracks with flags other than Default and Original
            // Default marks a choice between tracks and not a different kind of track, and a later step can clear it
            // Original describes the language, which duplicates share
            List<TrackProps> flagTrackList = trackLanguageList.FindAll(HasKindFlag);
            selectMediaProps.Move(flagTrackList, true);

            // Keep one other track of each type
            // E.g. for subtitles it could be forced, hearing impaired, and one normal
            List<TrackProps> normalTrackList = [.. trackLanguageList.Except(flagTrackList)];
            List<TrackProps> flagChoiceList = flagTrackList.FindAll(flagged =>
                normalTrackList.Count(item => item.GetType() == flagged.GetType()) > 1
            );
            if (flagChoiceList.Count > 0)
            {
                Log.Information(
                    "Flagged tracks kept : Tracks: {Tracks}, Reason: {Reason} : {FileName}",
                    flagChoiceList.Select(DescribeTrack),
                    "Flags other than Default and Original",
                    mkvMergeProps.FileName
                );
            }
            KeepBest([.. normalTrackList.OfType<VideoProps>()], tracks => [KeepFirstTrack(tracks)]);
            KeepBest([.. normalTrackList.OfType<AudioProps>()], FindKeptAudio);
            KeepBest([.. normalTrackList.OfType<SubtitleProps>()], FindKeptSubtitles);
        }

        // A kept track takes over the Default flag, else a player can start in another language
        // A lone track of its type needs no Default flag
        List<TrackProps> keptList = selectMediaProps.Selected.GetTrackList();
        foreach (TrackProps item in defaultList)
        {
            bool lone = keptList.Count(track => track.GetType() == item.GetType()) == 1;
            Log.Information(
                "Default flag of a removed duplicate : Kept track: {Track}, Moved: {Moved}, Reason: {Reason} : {FileName}",
                DescribeTrack(item),
                !lone,
                lone ? "Only track of its type" : "Kept track replaces the duplicate",
                mkvMergeProps.FileName
            );
            if (!lone)
            {
                item.Flags |= TrackProps.FlagsType.Default;
            }
        }

        // A lone track takes over the Original flag too, since KeepOriginalLanguage reads it
        foreach (TrackProps item in originalList)
        {
            Log.Information(
                "Original flag of a removed duplicate : Kept track: {Track}, Reason: {Reason} : {FileName}",
                DescribeTrack(item),
                "Kept track replaces the duplicate",
                mkvMergeProps.FileName
            );
            item.Flags |= TrackProps.FlagsType.Original;
        }

        // We should have at least one of each kind of track, if any exists
        Debug.Assert(selectMediaProps.Selected.Video.Count > 0 || mkvMergeProps.Video.Count == 0);
        Debug.Assert(selectMediaProps.Selected.Audio.Count > 0 || mkvMergeProps.Audio.Count == 0);
        Debug.Assert(
            selectMediaProps.Selected.Subtitle.Count > 0 || mkvMergeProps.Subtitle.Count == 0
        );

        // Selected is Keep
        // NotSelected is Remove
        selectMediaProps.SetState(TrackProps.StateType.Keep, TrackProps.StateType.Remove);
        return selectMediaProps;

        // The first kept track takes over the flags of the removed tracks
        void KeepBest(List<TrackProps> tracks, Func<List<TrackProps>, List<TrackProps>> selectKept)
        {
            if (tracks.Count == 0)
            {
                return;
            }

            List<TrackProps> kept = selectKept(tracks);
            selectMediaProps.Move(kept, true);

            if (TakesOver(TrackProps.FlagsType.Default))
            {
                defaultList.Add(kept[0]);
            }
            if (TakesOver(TrackProps.FlagsType.Original))
            {
                originalList.Add(kept[0]);
            }

            // A kept track with the flag keeps it, only a removed track passes it on
            bool TakesOver(TrackProps.FlagsType flag) =>
                !kept.Exists(track => track.Flags.HasFlag(flag))
                && tracks.Exists(track => track.Flags.HasFlag(flag));
        }
    }

    // Audio that is an alternative to the main track, and not a version of it
    private const TrackProps.FlagsType AlternateAudioFlags =
        TrackProps.FlagsType.Commentary
        | TrackProps.FlagsType.Descriptions
        | TrackProps.FlagsType.HearingImpaired
        | TrackProps.FlagsType.VisualImpaired;

    private static bool HasKindFlag(TrackProps trackProps) =>
        (trackProps.Flags & ~(TrackProps.FlagsType.Default | TrackProps.FlagsType.Original))
        != TrackProps.FlagsType.None;

    internal static SelectMediaProps FindUnwantedLanguageTracks(MediaProps mkvMergeProps)
    {
        // Note that zxx, und, and the default language will always be added to Program.Config.ProcessOptions.KeepLanguages

        // IETF language field will only be set for MkvMerge
        // Select tracks with wanted languages, or the original language if set to keep
        // Selected is Keep
        // NotSelected is Remove
        SelectMediaProps selectMediaProps = new(mkvMergeProps, item =>
            Language.IsMatch(item.LanguageIetf, Program.Config.ProcessOptions.KeepLanguages)
            || (
                Program.Config.ProcessOptions.KeepOriginalLanguage
                && item.Flags.HasFlag(TrackProps.FlagsType.Original)
            )
        );

        // Keep at least one video track if any
        if (selectMediaProps.Selected.Video.Count == 0 && mkvMergeProps.Video.Count > 0)
        {
            // Use the first track
            VideoProps videoProps = mkvMergeProps.Video.First();
            selectMediaProps.Move(videoProps, true);
            Log.Warning(
                "No video track matching requested language : {Available} not in {Languages}, selecting {Selected} : {FileName}",
                Language.GetLanguageList(mkvMergeProps.Video),
                Program.Config.ProcessOptions.KeepLanguages,
                videoProps.LanguageIetf,
                mkvMergeProps.FileName
            );
        }

        // Keep at least one audio track if any
        if (selectMediaProps.Selected.Audio.Count == 0 && mkvMergeProps.Audio.Count > 0)
        {
            // Use the preferred audio codec track from the unselected tracks
            AudioProps audioProps = FindPreferredAudio(selectMediaProps.NotSelected.Audio);
            selectMediaProps.Move(audioProps, true);
            TrackProps? backupProps = FindBackupAudio(
                audioProps,
                selectMediaProps.NotSelected.Audio.FindAll(item =>
                    item.LanguageIetf.Equals(
                        audioProps.LanguageIetf,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
            );
            if (backupProps != null)
            {
                selectMediaProps.Move(backupProps, true);
            }
            Log.Warning(
                "No audio track matching requested language : {Available} not in {Languages}, selecting {Selected} : {FileName}",
                Language.GetLanguageList(mkvMergeProps.Audio),
                Program.Config.ProcessOptions.KeepLanguages,
                audioProps.LanguageIetf,
                mkvMergeProps.FileName
            );
        }

        // No language matching subtitle tracks
        if (selectMediaProps.Selected.Subtitle.Count == 0 && mkvMergeProps.Subtitle.Count > 0)
        {
            Log.Warning(
                "No subtitle track matching requested language : {Available} not in {Languages} : {FileName}",
                Language.GetLanguageList(mkvMergeProps.Subtitle),
                Program.Config.ProcessOptions.KeepLanguages,
                mkvMergeProps.FileName
            );
        }

        if (selectMediaProps.NotSelected.Count > 0)
        {
            Log.Information(
                "Track languages compared : Keep: {Languages}, Keep original language: {KeepOriginal}, Remove: {Removed} : {FileName}",
                Program.Config.ProcessOptions.KeepLanguages,
                Program.Config.ProcessOptions.KeepOriginalLanguage,
                selectMediaProps.NotSelected.GetTrackList().Select(DescribeTrack),
                mkvMergeProps.FileName
            );
        }

        // Selected is Keep
        // NotSelected is Remove
        selectMediaProps.SetState(TrackProps.StateType.Keep, TrackProps.StateType.Remove);
        return selectMediaProps;
    }

    internal static AudioProps FindPreferredAudio(IEnumerable<TrackProps> trackInfoList)
    {
        List<AudioProps> audioPropsList = [.. trackInfoList.OfType<AudioProps>()];
        Debug.Assert(audioPropsList.Count > 0);

        // The sort is stable, so equal tracks keep the file order
        List<AudioProps> rankedList =
        [
            .. audioPropsList
                .OrderBy(IsAlternateAudio)
                .ThenBy(item => GetPreferredAudioRank(item.Format))
                .ThenByDescending(item => item.Channels),
        ];
        AudioProps audioProps = rankedList[0];
        if (rankedList.Count > 1)
        {
            Log.Information(
                "Preferred audio selected : Track: {Selected}, Reason: {Reason}, Over: {Others}, Preferred: {Preferred} : {FileName}",
                DescribeTrack(audioProps),
                GetAudioReason(
                    audioProps,
                    rankedList[1],
                    Program.Config.ProcessOptions.PreferredAudioFormats,
                    "Order of PreferredAudioFormats"
                ),
                rankedList.Skip(1).Select(DescribeTrack),
                Program.Config.ProcessOptions.PreferredAudioFormats,
                audioProps.Parent.FileName
            );
        }
        return audioProps;
    }

    // Some formats, such as TrueHD, play on few devices and hold no simpler version inside the track
    internal static AudioProps? FindBackupAudio(
        TrackProps selected,
        IEnumerable<TrackProps> trackInfoList
    )
    {
        List<string> backupFormats = Program.Config.ProcessOptions.BackupAudioFormats ?? [];
        if (GetAudioRank(selected.Format, backupFormats) != int.MaxValue)
        {
            return null;
        }

        List<AudioProps> rankedList =
        [
            .. trackInfoList
                .OfType<AudioProps>()
                .Where(item =>
                    item != selected
                    && !IsAlternateAudio(item)
                    && GetAudioRank(item.Format, backupFormats) != int.MaxValue
                )
                .OrderBy(item => GetAudioRank(item.Format, backupFormats))
                .ThenByDescending(item => item.Channels),
        ];
        if (rankedList.Count == 0)
        {
            return null;
        }

        Log.Information(
            "Backup audio kept : Track: {Backup}, Beside: {Selected}, Reason: {Reason}, Chosen by: {Rule}, Over: {Others}, Backup: {Formats} : {FileName}",
            DescribeTrack(rankedList[0]),
            DescribeTrack(selected),
            "Best track is not in BackupAudioFormats",
            rankedList.Count == 1
                ? "Only candidate"
                : GetAudioReason(
                    rankedList[0],
                    rankedList[1],
                    backupFormats,
                    "Order of BackupAudioFormats"
                ),
            rankedList.Skip(1).Select(DescribeTrack),
            backupFormats,
            selected.Parent.FileName
        );
        return rankedList[0];
    }

    private static bool IsAlternateAudio(AudioProps audioProps) =>
        (audioProps.Flags & AlternateAudioFlags) != TrackProps.FlagsType.None;

    // The first rule that separates the selected track from the next best one
    private static string GetAudioReason(
        AudioProps selected,
        AudioProps next,
        List<string> formatList,
        string formatReason
    ) =>
        IsAlternateAudio(selected) != IsAlternateAudio(next) ? "Main track before an alternate one"
        : GetAudioRank(selected.Format, formatList) != GetAudioRank(next.Format, formatList)
            ? formatReason
        : selected.Channels != next.Channels ? "Most channels"
        : "First in the file";

    private static List<TrackProps> FindKeptAudio(List<TrackProps> trackList)
    {
        TrackProps preferred = FindPreferredAudio(trackList);
        TrackProps? backup = FindBackupAudio(preferred, trackList);
        return backup == null ? [preferred] : [preferred, backup];
    }

    private static List<TrackProps> FindKeptSubtitles(List<TrackProps> trackList)
    {
        // One text and one image track are versions of one subtitle, any others can be in different scripts
        bool isPair =
            trackList.Count == 2
            && ((SubtitleProps)trackList[0]).IsText != ((SubtitleProps)trackList[1]).IsText;
        if (trackList.Count == 1 || isPair || !Language.IsScriptUnknown(trackList[0].LanguageIetf))
        {
            return [KeepFirstTrack(trackList)];
        }

        Log.Information(
            "Subtitle tracks kept : Tracks: {Tracks}, Reason: {Reason} : {FileName}",
            trackList.Select(DescribeTrack),
            "Script not stated",
            trackList[0].Parent.FileName
        );
        return trackList;
    }

    private static TrackProps KeepFirstTrack(List<TrackProps> trackList)
    {
        if (trackList.Count > 1)
        {
            Log.Information(
                "First track selected : Track: {Selected}, Reason: {Reason}, Over: {Others} : {FileName}",
                DescribeTrack(trackList[0]),
                "First in the file",
                trackList.Skip(1).Select(DescribeTrack),
                trackList[0].Parent.FileName
            );
        }
        return trackList[0];
    }

    private static string DescribeTrack(TrackProps trackProps)
    {
        string description =
            $"{trackProps.Type} {trackProps.Id}, {trackProps.Format}, {trackProps.LanguageIetf}, Flags: {trackProps.Flags}";
        if (trackProps is not AudioProps audioProps)
        {
            return description;
        }
        int rank = GetPreferredAudioRank(audioProps.Format);
        string rankText = rank == int.MaxValue ? "unlisted" : $"{rank + 1}";
        return $"{description}, Channels: {audioProps.Channels}, Preference: {rankText}";
    }

    // The longest entry the format starts with sets the rank, so DTS-ES matches dts, and DTS-HD its own entry
    private static int GetAudioRank(string format, List<string> formatList) =>
        formatList
            .Index()
            .Where(entry => format.StartsWith(entry.Item, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(entry => entry.Item.Length)
            .Select(entry => entry.Index)
            .FirstOrDefault(int.MaxValue);

    private static int GetPreferredAudioRank(string format) =>
        GetAudioRank(format, Program.Config.ProcessOptions.PreferredAudioFormats);

    private static TrackProps FindPreferredDefaultAudio(List<TrackProps> trackList)
    {
        // A player starts one audio track, so the language decides before the format
        List<TrackProps> languageList = trackList.FindAll(item =>
            Language.IsMatch(item.LanguageIetf, [Program.Config.ProcessOptions.DefaultLanguage])
        );
        bool defaultLanguage = languageList.Count > 0;
        if (!defaultLanguage)
        {
            languageList = trackList.FindAll(item =>
                item.LanguageIetf.Equals(
                    trackList[0].LanguageIetf,
                    StringComparison.OrdinalIgnoreCase
                )
            );
        }

        // The format decides only between tracks in that language
        TrackProps trackProps = FindPreferredAudio(languageList);
        if (languageList.Count == trackList.Count)
        {
            // The language excluded nothing, so it is not the reason
            return trackProps;
        }
        Log.Information(
            "Default audio selected : Track: {Selected}, Reason: {Reason}, From: {Tracks} : {FileName}",
            DescribeTrack(trackProps),
            defaultLanguage ? "In DefaultLanguage" : "Language of the first Default track",
            trackList.Select(DescribeTrack),
            trackProps.Parent.FileName
        );
        return trackProps;
    }

    internal static bool IsTempFile(FileInfo fileInfo) =>
        // All temp files are to be named tmp[x] where x is an incrementing number
        // All uses of temp files must be uniquely named allowing nested use without overlap in temp file names
        fileInfo.Extension.StartsWith(".tmp", StringComparison.OrdinalIgnoreCase);
}
