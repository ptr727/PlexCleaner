using System.Globalization;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

// Sequential because these swap the global Serilog Log.Logger
[Collection("Sequential")]
public class FfProbeLogTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    public void LogErrorOutput_EmptyOrWhitespace_LogsNothing(string error) =>
        // A cancelled process produces no stderr; do not log an empty "" line
        _ = LogCapture.Capture(() => FfProbe.Tool.LogErrorOutput(error)).Should().BeEmpty();

    [Fact]
    public void LogErrorOutput_WithText_LogsAsError()
    {
        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            FfProbe.Tool.LogErrorOutput("boom")
        );
        _ = events.Should().ContainSingle();
        _ = events[0].Level.Should().Be(LogEventLevel.Error);
        _ = events[0].RenderMessage(CultureInfo.InvariantCulture).Should().Contain("boom");
    }

    [Fact]
    public void GetMediaPropsFromJson_Attachments_LogNoUnknownTrackWarning()
    {
        (MediaProps mediaProps, IReadOnlyList<string> warnings) = ParseWithTracks(
            "attachment",
            "attachment"
        );

        _ = mediaProps.Video.Should().ContainSingle();
        _ = mediaProps.Audio.Should().ContainSingle();
        _ = mediaProps.Subtitle.Should().BeEmpty();
        _ = mediaProps.HasErrors.Should().BeFalse();
        _ = warnings.Should().BeEmpty();
    }

    [Fact]
    public void GetMediaPropsFromJson_UnknownTrackType_LogsWarning()
    {
        (MediaProps mediaProps, IReadOnlyList<string> warnings) = ParseWithTracks("data");

        _ = mediaProps.Video.Should().ContainSingle();
        _ = mediaProps.Audio.Should().ContainSingle();
        _ = warnings.Should().ContainSingle().Which.Should().Contain("Unknown track type");
    }

    private static (MediaProps MediaProps, IReadOnlyList<string> Warnings) ParseWithTracks(
        params string[] codecTypes
    )
    {
        IEnumerable<string> streams = codecTypes.Select(codecType =>
            $$"""{ "codec_type": "{{codecType}}" }"""
        );
        string json = $$"""
            {
                "streams": [
                    { "index": 0, "codec_name": "h264", "codec_long_name": "H.264", "profile": "High", "codec_type": "video" },
                    { "index": 1, "codec_name": "aac", "codec_long_name": "AAC", "codec_type": "audio" },
                    {{string.Join(",", streams)}}
                ],
                "format": { "format_name": "matroska,webm" }
            }
            """;
        MediaProps? mediaProps = null;
        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            mediaProps = FfProbe.Tool.GetMediaPropsFromJson(json, "test.mkv")
        );
        _ = mediaProps.Should().NotBeNull();
        return (mediaProps, [.. LogCapture.Messages(events, LogEventLevel.Warning)]);
    }
}
