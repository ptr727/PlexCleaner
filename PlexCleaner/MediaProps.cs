using System.Diagnostics;
using Serilog.Events;

namespace PlexCleaner;

public class MediaProps(MediaTool.ToolType parser, string fileName)
{
    public MediaTool.ToolType Parser => parser;
    public string FileName => fileName;

    public List<VideoProps> Video { get; private set; } = [];
    public List<AudioProps> Audio { get; private set; } = [];
    public List<SubtitleProps> Subtitle { get; private set; } = [];

    public bool HasTags { get; set; }

    public bool AnyTags =>
        HasTags
        || Video.Any(item => item.HasTags)
        || Audio.Any(item => item.HasTags)
        || Subtitle.Any(item => item.HasTags);

    public bool HasErrors { get; set; }

    public bool AnyErrors =>
        HasErrors
        || Video.Any(item => item.HasErrors)
        || Audio.Any(item => item.HasErrors)
        || Subtitle.Any(item => item.HasErrors);

    public bool Unsupported =>
        Video.Any(item => item.State == TrackProps.StateType.Unsupported)
        || Audio.Any(item => item.State == TrackProps.StateType.Unsupported)
        || Subtitle.Any(item => item.State == TrackProps.StateType.Unsupported);

    public TimeSpan Duration { get; set; }
    public string Container { get; set; } = string.Empty;

    public int Attachments { get; set; }
    public int Chapters { get; set; }

    // Combined track count
    public int Count => Video.Count + Audio.Count + Subtitle.Count;

    // ffprobe reports "matroska,webm"
    // mkvmerge and mediainfo reports "matroska"
    public bool IsContainerMkv() =>
        !string.IsNullOrEmpty(Container)
        && Container.Contains("matroska", StringComparison.OrdinalIgnoreCase);

    public bool HasCovertArt() => Video.Any(item => item.CoverArt);

    public void WriteLine(LogEventLevel level = LogEventLevel.Information)
    {
        Video.ForEach(item => item.WriteLine(level));
        Audio.ForEach(item => item.WriteLine(level));
        Subtitle.ForEach(item => item.WriteLine(level));
    }

    public void WriteLine(string prefix)
    {
        Video.ForEach(item => item.WriteLine(prefix));
        Audio.ForEach(item => item.WriteLine(prefix));
        Subtitle.ForEach(item => item.WriteLine(prefix));
    }

    public List<TrackProps> GetTrackList()
    {
        // Combine all tracks
        List<TrackProps> trackLick = [];
        trackLick.AddRange(Video);
        trackLick.AddRange(Audio);
        trackLick.AddRange(Subtitle);

        // Sort items by Id
        return [.. trackLick.OrderBy(item => item.Id)];
    }

    public static bool GetMediaProps(
        FileInfo fileInfo,
        out MediaProps ffProbe,
        out MediaProps mkvMerge,
        out MediaProps mediaInfo,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        mkvMerge = null!;
        mediaInfo = null!;
        return GetMediaProps(
                fileInfo,
                MediaTool.ToolType.FfProbe,
                out ffProbe,
                killToken,
                stopToken
            )
            && GetMediaProps(
                fileInfo,
                MediaTool.ToolType.MkvMerge,
                out mkvMerge,
                killToken,
                stopToken
            )
            && GetMediaProps(
                fileInfo,
                MediaTool.ToolType.MediaInfo,
                out mediaInfo,
                killToken,
                stopToken
            );
    }

    // Will throw on failure
    public static bool GetMediaProps(
        FileInfo fileInfo,
        MediaTool.ToolType parser,
        out MediaProps mediaProps,
        CancellationToken killToken,
        CancellationToken stopToken
    ) =>
        // Use the specified stream parser tool
        parser switch
        {
            MediaTool.ToolType.MediaInfo => Tools.MediaInfo.GetMediaProps(
                fileInfo.FullName,
                out mediaProps,
                killToken,
                stopToken
            ),
            MediaTool.ToolType.MkvMerge => Tools.MkvMerge.GetMediaProps(
                fileInfo.FullName,
                out mediaProps,
                killToken,
                stopToken
            ),
            MediaTool.ToolType.FfProbe => Tools.FfProbe.GetMediaProps(
                fileInfo.FullName,
                out mediaProps,
                killToken,
                stopToken
            ),
            MediaTool.ToolType.None => throw new NotImplementedException(),
            MediaTool.ToolType.FfMpeg => throw new NotImplementedException(),
            MediaTool.ToolType.HandBrake => throw new NotImplementedException(),
            MediaTool.ToolType.MkvPropEdit => throw new NotImplementedException(),
            MediaTool.ToolType.SevenZip => throw new NotImplementedException(),
            MediaTool.ToolType.MkvExtract => throw new NotImplementedException(),
            _ => throw new NotSupportedException($"Unsupported parser type: {parser}"),
        };

    public List<TrackProps> MatchMediaInfoToMkvMerge(List<TrackProps> mediaInfoTrackList)
    {
        // This currently only works for MkvMerge
        Debug.Assert(Parser == MediaTool.ToolType.MkvMerge);

        // Get a MkvMerge track list
        List<TrackProps> mkvMergeTrackList = GetTrackList();

        // Match by MediaInfo.Number == MkvMerge.Number
        List<TrackProps> matchedTrackList = [];
        mediaInfoTrackList.ForEach(mediaInfoItem =>
            matchedTrackList.Add(
                // First() will throw if not found
                mkvMergeTrackList.First(mkvMergeItem => mkvMergeItem.Number == mediaInfoItem.Number)
            )
        );

        // Make sure all items matched
        Debug.Assert(mediaInfoTrackList.Count == matchedTrackList.Count);

        return matchedTrackList;
    }
}
