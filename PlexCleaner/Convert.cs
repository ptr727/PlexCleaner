using System.Diagnostics;
using Serilog.Events;

namespace PlexCleaner;

internal static class Convert
{
    public static async Task<(bool Success, string OutputName)> ConvertToMkvAsync(
        string inputName,
        SelectMediaProps selectMediaProps,
        MediaProps originalProps,
        Func<bool> isInputReplaced,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Match the logic in ReMuxToMKV()

        // Create a MKV and temp filename based on the input name
        // Input may already be MKV file
        string outputName = Path.ChangeExtension(inputName, ".mkv");
        string tempName = Path.ChangeExtension(inputName, ".tmp1");
        Debug.Assert(inputName != tempName);

        // Convert using ffmpeg
        // Selected has the ReEncode action
        // NotSelected is copied
        Log.Information("Reencode using FfMpeg : {FileName}", inputName);
        if (
            !await Tools.FfMpeg.ConvertToMkvAsync(
                inputName,
                selectMediaProps,
                tempName,
                killToken,
                stopToken
            )
        )
        {
            Log.Logger.LogErrorUnlessStopped(
                "Failed to reencode using FfMpeg : {FileName}",
                inputName,
                stopToken
            );
            File.Delete(tempName);
            return (false, outputName);
        }

        if (!await ReMuxAndRestoreAsync(tempName, originalProps, killToken, stopToken))
        {
            File.Delete(tempName);
            return (false, outputName);
        }

        return (ReplaceInput(inputName, tempName, outputName, isInputReplaced), outputName);
    }

    public static async Task<(bool Success, string OutputName)> ReMuxToMkvAsync(
        string inputName,
        MediaProps? originalProps,
        Func<bool> isInputReplaced,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        (bool success, string outputName, _) = await ReMuxToMkvRejectedAsync(
            inputName,
            originalProps,
            isInputReplaced,
            killToken,
            stopToken
        );
        return (success, outputName);
    }

    public static async Task<(
        bool Success,
        string OutputName,
        bool Rejected
    )> ReMuxToMkvRejectedAsync(
        string inputName,
        MediaProps? originalProps,
        Func<bool> isInputReplaced,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // This function will try both MkvMerge and FfMpeg
        bool rejected = false;

        // Match the logic in ConvertToMKV()

        // Create a MKV and temp filename based on the input name
        // Input may already be MKV file
        string outputName = Path.ChangeExtension(inputName, ".mkv");
        string tempName = Path.ChangeExtension(inputName, ".tmp2");
        Debug.Assert(inputName != tempName);

        // MkvMerge and FfMpeg both have problems dealing with some AVI files, so we will try both
        // E.g. https://github.com/FFmpeg/FFmpeg/commit/8de1ee9f725aa3c550f425bd3120bcd95d5b2ea8
        // E.g. https://github.com/mbunkus/mkvtoolnix/issues/2123

        // Try MKV first
        Log.Information("Remux using MkvMerge : {FileName}", inputName);
        (bool success, bool inputCutOff, bool textReplaced) =
            await Tools.MkvMerge.ReMuxToMkvCutOffAsync(inputName, tempName, killToken, stopToken);
        if (!success)
        {
            // Failed, delete temp file
            File.Delete(tempName);

            // Cancel requested
            if (stopToken.IsCancellationRequested)
            {
                return (false, outputName, rejected);
            }

            Log.Error("Failed to remux using MkvMerge : {FileName}", inputName);

            // FfMpeg writes the shorter file with no error, and replaced text does not judge the media
            if (inputCutOff || textReplaced)
            {
                rejected = inputCutOff;
                return (false, outputName, rejected);
            }

            // Retry using FfMpeg
            Log.Information("Remux using FfMpeg : {FileName}", inputName);
            if (!await Tools.FfMpeg.ReMuxToMkvAsync(inputName, tempName, killToken, stopToken))
            {
                // Failed, delete temp file
                File.Delete(tempName);

                // Cancel requested
                if (stopToken.IsCancellationRequested)
                {
                    return (false, outputName, rejected);
                }

                Log.Error("Failed to remux using FfMpeg : {TempFileName}", tempName);

                // Error
                rejected = true;
                return (false, outputName, rejected);
            }

            // ReMux using MkvMerge after FfMpeg or HandBrake encoding
            if (!await ReMuxAsync(tempName, killToken, stopToken))
            {
                File.Delete(tempName);
                return (false, outputName, rejected);
            }

            // A caller that has not read the props yet passes none, so read them only for this fallback
            // An input MkvMerge cannot identify keeps the fallback, but a cancel must not skip the restore
            if (originalProps == null)
            {
                if (
                    await Tools.MkvMerge.GetMediaPropsAsync(inputName, killToken, stopToken) is
                    { } props
                )
                {
                    originalProps = props;
                }
                else if (stopToken.IsCancellationRequested)
                {
                    File.Delete(tempName);
                    return (false, outputName, rejected);
                }
            }

            // Only a Matroska input carries IETF language tags and track flags to restore
            if (
                originalProps?.IsContainerMkv() == true
                && !await RestoreTagsAndFlagsAsync(tempName, originalProps, killToken, stopToken)
            )
            {
                File.Delete(tempName);
                return (false, outputName, rejected);
            }
        }

        return (
            ReplaceInput(inputName, tempName, outputName, isInputReplaced),
            outputName,
            rejected
        );
    }

    public static async Task<(bool Success, string OutputName)> ReMuxToMkvAsync(
        string inputName,
        SelectMediaProps selectMediaProps,
        Func<bool> isInputReplaced,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // This function will only use MkvMerge
        // This only works on MKV files and MkvMerge MediaProps types
        Debug.Assert(selectMediaProps.Selected.Parser == MediaTool.ToolType.MkvMerge);
        Debug.Assert(SidecarFile.IsMkvFile(inputName));

        // Match the logic in ConvertToMKV()

        // Create a MKV and temp filename based on the input name
        // Input may already be MKV file
        string outputName = Path.ChangeExtension(inputName, ".mkv");
        string tempName = Path.ChangeExtension(inputName, ".tmp3");
        Debug.Assert(inputName != tempName);

        // ReMux keeping specific tracks
        // Selected is Keep
        // NotSelected is Remove
        Log.Information("Remux using MkvMerge : {FileName}", inputName);
        if (
            !await Tools.MkvMerge.ReMuxToMkvAsync(
                inputName,
                selectMediaProps,
                tempName,
                killToken,
                stopToken
            )
        )
        {
            Log.Logger.LogErrorUnlessStopped(
                "Failed to remux using MkvMerge : {FileName}",
                inputName,
                stopToken
            );
            File.Delete(tempName);
            return (false, outputName);
        }

        return (ReplaceInput(inputName, tempName, outputName, isInputReplaced), outputName);
    }

    // A temp file is not checked, since no other program replaces it
    public static Task<bool> ReMuxAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    ) => ReMuxAsync(fileName, () => false, killToken, stopToken);

    public static async Task<bool> ReMuxAsync(
        string fileName,
        Func<bool> isInputReplaced,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // This function will only use MkvMerge
        // The file will be replaced with the remuxed file

        // Create a temp output filename
        string tempName = Path.ChangeExtension(fileName, ".tmp4");
        Debug.Assert(fileName != tempName);

        // ReMux
        Log.Information("Remux using MkvMerge : {FileName}", fileName);
        if (!await Tools.MkvMerge.ReMuxToMkvAsync(fileName, tempName, killToken, stopToken))
        {
            Log.Logger.LogErrorUnlessStopped(
                "Failed to remux using MkvMerge : {FileName}",
                fileName,
                stopToken
            );
            File.Delete(tempName);
            return false;
        }

        // Rename the temp file to the original file
        return ReplaceInput(fileName, tempName, fileName, isInputReplaced);
    }

    // Completes a temp file that FfMpeg wrote
    public static async Task<bool> ReMuxAndRestoreAsync(
        string tempName,
        MediaProps originalProps,
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        await ReMuxAsync(tempName, killToken, stopToken)
        && await RestoreTagsAndFlagsAsync(tempName, originalProps, killToken, stopToken);

    // FfMpeg and HandBrake discard IETF language tags and change track flags, restore both from the tracks before the rewrite
    public static async Task<bool> RestoreTagsAndFlagsAsync(
        string fileName,
        MediaProps originalProps,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        Debug.Assert(originalProps.Parser == MediaTool.ToolType.MkvMerge);
        if (
            await Tools.MkvMerge.GetMediaPropsJsonAsync(fileName, killToken, stopToken)
            is not { } json
        )
        {
            return false;
        }

        // A rewrite that drops or reorders tracks fails, the tags and flags would land on the wrong tracks
        try
        {
            if (!HasSameTracks(MkvToolJsonSchema.MkvMerge.FromJson(json).Tracks, originalProps))
            {
                Log.Error(
                    "Rewritten tracks do not match the original tracks : {FileName}",
                    fileName
                );
                return false;
            }
        }
        catch (Exception e)
            when (Log.Logger.LogAndHandle(
                    e,
                    MediaTool.OperationName(nameof(RestoreTagsAndFlagsAsync))
                )
            )
        {
            return false;
        }
        if (
            !await Tools.MkvPropEdit.SetTrackLanguageAsync(
                fileName,
                originalProps,
                killToken,
                stopToken
            )
        )
        {
            return false;
        }

        // MkvMerge reports no default flag for another container, so an unset flag there does not mean off
        return !originalProps.IsContainerMkv()
            || await Tools.MkvPropEdit.RestoreTrackFlagsAsync(
                fileName,
                originalProps.GetTrackList(),
                killToken,
                stopToken
            );
    }

    // HandBrake writes the video, then the audio, then the subtitle tracks, so number copies of the tags that way
    public static MediaProps GetHandBrakeTrackOrder(MediaProps mediaProps)
    {
        MediaProps ordered = new(mediaProps.Parser, mediaProps.FileName)
        {
            Container = mediaProps.Container,
        };
        long number = 1;
        ordered.Video.AddRange(
            mediaProps.Video.Select(item => CopyTags(new VideoProps(ordered), item, number++))
        );
        ordered.Audio.AddRange(
            mediaProps.Audio.Select(item => CopyTags(new AudioProps(ordered), item, number++))
        );
        ordered.Subtitle.AddRange(
            mediaProps.Subtitle.Select(item => CopyTags(new SubtitleProps(ordered), item, number++))
        );
        return ordered;
    }

    private static T CopyTags<T>(T copy, TrackProps item, long number)
        where T : TrackProps
    {
        copy.Number = number;
        copy.Language = item.Language;
        copy.LanguageIetf = item.LanguageIetf;
        copy.Flags = item.Flags & ~item.TitleFlags;
        return copy;
    }

    // Compare the JSON tracks, parsing them into MediaProps would log every missing IETF tag
    private static bool HasSameTracks(List<MkvToolJsonSchema.Track> tracks, MediaProps mediaProps)
    {
        List<TrackProps> trackList = mediaProps.GetTrackList();
        return tracks.Count == trackList.Count
            && trackList.All(item =>
                tracks.Any(track =>
                    track.Properties.Number == item.Number
                    && track.Type.Equals(GetMkvMergeTrackType(item), StringComparison.Ordinal)
                    && (
                        (item is VideoProps && Language.IsUndefined(track.Properties.Language))
                        || track.Properties.Language.Equals(item.Language, StringComparison.Ordinal)
                    )
                )
            );
    }

    private static string GetMkvMergeTrackType(TrackProps trackProps) =>
        trackProps switch
        {
            VideoProps => "video",
            AudioProps => "audio",
            SubtitleProps => "subtitles",
            _ => throw new NotImplementedException(),
        };

    // A rename or move onto targetName replaces an existing entry other than fileName itself
    public static bool WouldReplaceOtherFile(string fileName, string targetName) =>
        Path.Exists(targetName) && !IsSameFile(fileName, targetName);

    private static bool IsSameFile(string fileName, string targetName)
    {
        if (fileName.Equals(targetName, StringComparison.Ordinal))
        {
            return true;
        }
        if (!fileName.Equals(targetName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // A case-only rename names the file itself unless the directory lists the exact target name
        string targetFileName = Path.GetFileName(targetName);
        return Path.Exists(targetName)
            && !Directory
                .EnumerateFileSystemEntries(
                    Path.GetDirectoryName(Path.GetFullPath(targetName))!,
                    targetFileName,
                    new EnumerationOptions
                    {
                        MatchCasing = MatchCasing.CaseInsensitive,
                        AttributesToSkip = 0,
                    }
                )
                .Any(entry =>
                    Path.GetFileName(entry).Equals(targetFileName, StringComparison.Ordinal)
                );
    }

    public static bool CanReplace(string fileName, string targetName)
    {
        if (!WouldReplaceOtherFile(fileName, targetName))
        {
            return true;
        }
        Log.Error("Target file already exists : {TargetName} : {FileName}", targetName, fileName);
        return false;
    }

    // The output was made from the input last read, so a file that replaced the input is kept
    public static bool ReplaceInput(
        string inputName,
        string tempName,
        string outputName,
        Func<bool> isInputReplaced
    )
    {
        if (isInputReplaced())
        {
            File.Delete(tempName);
            return false;
        }

        // Overwrite only the input itself, so another file at the output name fails the move
        bool inPlace = IsSameFile(inputName, outputName);
        try
        {
            File.Move(tempName, outputName, inPlace);
        }
        catch
        {
            DeleteTempFile(tempName);
            throw;
        }
        if (inPlace)
        {
            return true;
        }

        // The media is at the output name, so a failed delete still reports the output and the modification
        _ = FileDelete.TryDelete(
            LogEventLevel.Information,
            "input file",
            $"Converted to \"{outputName}\"",
            inputName
        );
        return true;
    }

    // A failed cleanup is logged so the move failure is the exception that propagates
    private static void DeleteTempFile(string tempName)
    {
        try
        {
            File.Delete(tempName);
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            Log.Error("Failed to delete the temp file : {FileName}", tempName);
        }
    }
}
