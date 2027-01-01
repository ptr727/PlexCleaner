using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public class MediaInfoLogTests
{
    [Fact]
    public void GetMediaPropsFromJson_AttachedImages_LogNoUnknownTrackWarning()
    {
        (MediaProps mediaProps, IReadOnlyList<string> warnings) = ParseWithTracks("Image", "Image");

        _ = mediaProps.Video.Should().ContainSingle();
        _ = mediaProps.Audio.Should().ContainSingle();
        _ = mediaProps.Subtitle.Should().BeEmpty();
        _ = mediaProps.HasErrors.Should().BeFalse();
        _ = warnings.Should().BeEmpty();
    }

    [Fact]
    public void GetMediaPropsFromJson_UnknownTrackType_LogsWarning()
    {
        (MediaProps mediaProps, IReadOnlyList<string> warnings) = ParseWithTracks("Other");

        _ = mediaProps.Video.Should().ContainSingle();
        _ = mediaProps.Audio.Should().ContainSingle();
        _ = warnings.Should().ContainSingle().Which.Should().Contain("Unknown track type");
    }

    private static (MediaProps MediaProps, IReadOnlyList<string> Warnings) ParseWithTracks(
        params string[] types
    )
    {
        IEnumerable<string> tracks = types.Select(type => $$"""{ "@type": "{{type}}" }""");
        string json = $$"""
            {
                "media": {
                    "track": [
                        { "@type": "General", "Format": "Matroska" },
                        { "@type": "Video", "Format": "AVC", "CodecID": "V_MPEG4/ISO/AVC", "StreamOrder": "0", "ID": "1", "UniqueID": "1" },
                        { "@type": "Audio", "Format": "AAC", "CodecID": "A_AAC-2", "StreamOrder": "1", "ID": "2", "UniqueID": "2" },
                        {{string.Join(",", tracks)}}
                    ]
                }
            }
            """;
        MediaProps? mediaProps = null;
        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            mediaProps = MediaInfo.Tool.GetMediaPropsFromJson(json, "test.mkv")
        );
        _ = mediaProps.Should().NotBeNull();
        return (mediaProps, [.. LogCapture.Messages(events, LogEventLevel.Warning)]);
    }
}
