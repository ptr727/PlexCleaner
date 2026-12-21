using System.Diagnostics;
using Serilog.Events;

namespace PlexCleaner;

public static class Convert
{
    public static (bool Success, string OutputName) ConvertToMkv(
        string inputName,
        SelectMediaProps selectMediaProps,
        MediaProps languageProps,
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
            !Tools
                .FfMpeg.ConvertToMkvAsync(
                    inputName,
                    selectMediaProps,
                    tempName,
                    killToken,
                    stopToken
                )
                .GetAwaiter()
                .GetResult()
        )
        {
            Log.Error("Failed to reencode using FfMpeg : {FileName}", inputName);
            File.Delete(tempName);
            return (false, outputName);
        }

        if (!ReMux(tempName, killToken, stopToken))
        {
            File.Delete(tempName);
            return (false, outputName);
        }

        if (!RestoreLanguageTags(tempName, languageProps, killToken, stopToken))
        {
            File.Delete(tempName);
            return (false, outputName);
        }

        ReplaceInput(inputName, tempName, outputName);
        return (true, outputName);
    }

    public static (bool Success, string OutputName) ReMuxToMkv(
        string inputName,
        MediaProps? languageProps,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        (bool success, string outputName, _) = ReMuxToMkvRejected(
            inputName,
            languageProps,
            killToken,
            stopToken
        );
        return (success, outputName);
    }

    public static (bool Success, string OutputName, bool Rejected) ReMuxToMkvRejected(
        string inputName,
        MediaProps? languageProps,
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
        if (
            !Tools
                .MkvMerge.ReMuxToMkvAsync(inputName, tempName, killToken, stopToken)
                .GetAwaiter()
                .GetResult()
        )
        {
            // Failed, delete temp file
            File.Delete(tempName);

            // Cancel requested
            if (stopToken.IsCancellationRequested)
            {
                return (false, outputName, rejected);
            }

            Log.Error("Failed to remux using MkvMerge : {FileName}", inputName);

            // Retry using FfMpeg
            Log.Information("Remux using FfMpeg : {FileName}", inputName);
            if (
                !Tools
                    .FfMpeg.ReMuxToMkvAsync(inputName, tempName, killToken, stopToken)
                    .GetAwaiter()
                    .GetResult()
            )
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
            if (!ReMux(tempName, killToken, stopToken))
            {
                File.Delete(tempName);
                return (false, outputName, rejected);
            }

            // A caller that has not read the props yet passes none, so read them only for this fallback
            // An input MkvMerge cannot identify keeps the fallback, but a cancel must not skip the restore
            if (languageProps == null)
            {
                if (
                    Tools
                        .MkvMerge.GetMediaPropsAsync(inputName, killToken, stopToken)
                        .GetAwaiter()
                        .GetResult() is
                    { } props
                )
                {
                    languageProps = props;
                }
                else if (stopToken.IsCancellationRequested)
                {
                    File.Delete(tempName);
                    return (false, outputName, rejected);
                }
            }

            // Only a Matroska input carries IETF language tags to restore
            if (
                languageProps?.IsContainerMkv() == true
                && !RestoreLanguageTags(tempName, languageProps, killToken, stopToken)
            )
            {
                File.Delete(tempName);
                return (false, outputName, rejected);
            }
        }

        ReplaceInput(inputName, tempName, outputName);
        return (true, outputName, rejected);
    }

    public static (bool Success, string OutputName) ReMuxToMkv(
        string inputName,
        SelectMediaProps selectMediaProps,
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
            !Tools
                .MkvMerge.ReMuxToMkvAsync(
                    inputName,
                    selectMediaProps,
                    tempName,
                    killToken,
                    stopToken
                )
                .GetAwaiter()
                .GetResult()
        )
        {
            Log.Error("Failed to remux using MkvMerge : {FileName}", inputName);
            File.Delete(tempName);
            return (false, outputName);
        }

        ReplaceInput(inputName, tempName, outputName);
        return (true, outputName);
    }

    public static bool ReMux(
        string fileName,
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
        if (
            !Tools
                .MkvMerge.ReMuxToMkvAsync(fileName, tempName, killToken, stopToken)
                .GetAwaiter()
                .GetResult()
        )
        {
            Log.Error("Failed to remux using MkvMerge : {FileName}", fileName);
            File.Delete(tempName);
            return false;
        }

        // Rename the temp file to the original file
        File.Move(tempName, fileName, true);

        return true;
    }

    // FfMpeg and HandBrake discard IETF language tags, restore them from the tracks before the rewrite
    public static bool RestoreLanguageTags(
        string fileName,
        MediaProps languageProps,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        Debug.Assert(languageProps.Parser == MediaTool.ToolType.MkvMerge);
        if (
            Tools
                .MkvMerge.GetMediaPropsJsonAsync(fileName, killToken, stopToken)
                .GetAwaiter()
                .GetResult()
            is not { } json
        )
        {
            return false;
        }

        // A rewrite that drops or reorders tracks fails, the tags would land on the wrong tracks
        try
        {
            if (!HasSameTracks(MkvToolJsonSchema.MkvMerge.FromJson(json).Tracks, languageProps))
            {
                Log.Error(
                    "Rewritten tracks do not match the original tracks : {FileName}",
                    fileName
                );
                return false;
            }
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            return false;
        }
        return Tools
            .MkvPropEdit.SetTrackLanguageAsync(fileName, languageProps, killToken, stopToken)
            .GetAwaiter()
            .GetResult();
    }

    // HandBrake writes the video, then the audio, then the subtitle tracks, so number copies of the tags that way
    public static MediaProps GetHandBrakeTrackOrder(MediaProps mediaProps)
    {
        MediaProps ordered = new(mediaProps.Parser, mediaProps.FileName);
        long number = 1;
        ordered.Video.AddRange(
            mediaProps.Video.Select(item => CopyLanguage(new VideoProps(ordered), item, number++))
        );
        ordered.Audio.AddRange(
            mediaProps.Audio.Select(item => CopyLanguage(new AudioProps(ordered), item, number++))
        );
        ordered.Subtitle.AddRange(
            mediaProps.Subtitle.Select(item =>
                CopyLanguage(new SubtitleProps(ordered), item, number++)
            )
        );
        return ordered;
    }

    private static T CopyLanguage<T>(T copy, TrackProps item, long number)
        where T : TrackProps
    {
        copy.Number = number;
        copy.Language = item.Language;
        copy.LanguageIetf = item.LanguageIetf;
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

    private static void ReplaceInput(string inputName, string tempName, string outputName)
    {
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
            return;
        }

        // The media is at the output name, so a failed delete still reports the output and the modification
        _ = FileDelete.TryDelete(
            LogEventLevel.Information,
            "input file",
            $"Converted to \"{outputName}\"",
            inputName
        );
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
