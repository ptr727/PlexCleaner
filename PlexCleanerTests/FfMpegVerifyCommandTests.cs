using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public class FfMpegVerifyCommandTests
{
    [Theory]
    [InlineData("9.0", true)]
    [InlineData("8.1.2", true)]
    [InlineData("8.0", true)]
    [InlineData("8.0.1", true)]
    [InlineData("7.1.1", false)]
    [InlineData("6.1.1", false)]
    [InlineData("4.4.2", false)]
    [InlineData("", true)]
    [InlineData("N-121234-g0123456789", true)]
    public void IsSupportedVersion_FfMpegFamilyMinimum(string version, bool expected)
    {
        _ = MediaTool
            .IsSupportedVersion(version, new FfMpeg.Tool().MinimumVersion)
            .Should()
            .Be(expected);
        _ = MediaTool
            .IsSupportedVersion(version, new FfProbe.Tool().MinimumVersion)
            .Should()
            .Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.0")]
    public void IsSupportedVersion_NoMinimum_True(string version) =>
        _ = MediaTool.IsSupportedVersion(version, null).Should().BeTrue();

    [Theory]
    [InlineData("ffmpeg version 9.0-1ubuntu1 Copyright (c) 2000-2026", "9.0", true)]
    [InlineData("ffmpeg version n9.0-1-g0123456789-20261001 Copyright (c)", "9.0", true)]
    [InlineData("ffmpeg version 8.1.2-2ubuntu2 Copyright (c) 2000-2026", "8.1.2", true)]
    [InlineData("ffmpeg version 7.1.1-full_build-www.gyan.dev Copyright", "7.1.1", false)]
    [InlineData("ffmpeg version 6.1.1-3ubuntu5 Copyright (c) 2000-2023", "6.1.1", false)]
    [InlineData("ffmpeg version 5.1.6-0+deb12u1 Copyright (c) 2000-2024", "5.1.6", false)]
    [InlineData("ffmpeg version 4.4.2-0ubuntu0.22.04.1 Copyright (c) 2000", "4.4.2", false)]
    public void GetVersion_DistroVersionLine_GatesOnMinimum(
        string versionLine,
        string expectedVersion,
        bool expectedSupported
    )
    {
        MediaToolInfo mediaToolInfo = new();
        _ = FfMpeg.Tool.GetVersion(versionLine, mediaToolInfo).Should().BeTrue();

        _ = mediaToolInfo.Version.Should().Be(expectedVersion);
        _ = MediaTool
            .IsSupportedVersion(mediaToolInfo.Version, new FfMpeg.Tool().MinimumVersion)
            .Should()
            .Be(expectedSupported);
    }

    [Fact]
    public void GetVerifyMediaCommand_EncodesVideoInDemuxTimeBase()
    {
        string arguments = FfMpeg.Tool.GetVerifyMediaCommand("ffmpeg", "media.mkv", 1).Arguments;

        _ = arguments.Should().Contain("-enc_time_base:v demux -f null -");
        _ = arguments.Should().NotContain("-enc_time_base:a");
        _ = arguments
            .IndexOf("-enc_time_base:v", StringComparison.Ordinal)
            .Should()
            .BeGreaterThan(arguments.IndexOf("-i ", StringComparison.Ordinal));
    }

    [Fact]
    public void GetVerifyMediaCommand_GivesEachTrackItsOwnOutput()
    {
        string arguments = FfMpeg.Tool.GetVerifyMediaCommand("ffmpeg", "media.mkv", 2).Arguments;

        _ = arguments
            .Split("-f null -", StringSplitOptions.RemoveEmptyEntries)
            .Select(output =>
                output[output.IndexOf("-map", StringComparison.Ordinal)..].Split(' ')[1]
            )
            .Should()
            .Equal("0:V?", "0:a:0", "0:a:1");
    }

    [Fact]
    public void GetVerifyTrackCommand_MapsOnlyTheTrack()
    {
        string arguments = FfMpeg.Tool.GetVerifyTrackCommand("ffmpeg", "media.mkv", 2).Arguments;

        _ = arguments.Split("-map ").Should().HaveCount(2);
        _ = arguments.Should().Contain("-map 0:2 ");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(2L, false)]
    public void GetVerifyCommand_QuickScan_LimitsOnlyTheWholeFile(long? trackId, bool limited)
    {
        bool quickScan = Program.Options.QuickScan;
        try
        {
            Program.Options.QuickScan = false;
            string full = GetArguments(trackId);
            Program.Options.QuickScan = true;
            string quick = GetArguments(trackId);

            _ = (quick != full).Should().Be(limited);
        }
        finally
        {
            Program.Options.QuickScan = quickScan;
        }

        static string GetArguments(long? trackId) =>
            (
                trackId is { } id
                    ? FfMpeg.Tool.GetVerifyTrackCommand("ffmpeg", "media.mkv", id)
                    : FfMpeg.Tool.GetVerifyMediaCommand("ffmpeg", "media.mkv", 1)
            ).Arguments;
    }

    [Fact]
    public void GetVerifySubtitlesCommand_DecodesEverySubtitleTrack() =>
        _ = FfProbe
            .Tool.GetVerifySubtitlesCommand("ffprobe", "media.mkv")
            .Arguments.Should()
            .Contain("-loglevel error -select_streams s -count_frames")
            .And.NotContain("-read_intervals");

    // The container check matches the level prefix, so a run without it finds no damage
    [Fact]
    public void GetVerifyContainerCommand_CountsPacketsWithLevelPrefix() =>
        _ = FfProbe
            .Tool.GetVerifyContainerCommand("ffprobe", "media.mkv")
            .Arguments.Should()
            .Contain("-loglevel level+warning -count_packets");

    [Fact]
    public void GetVerifyMediaCommand_ExitsOnError()
    {
        string arguments = FfMpeg.Tool.GetVerifyMediaCommand("ffmpeg", "media.mkv", 1).Arguments;

        _ = arguments.Should().Contain("-xerror");
    }

    // A decoder logs hidden damage below error level, and the classifier reads the level tag
    [Theory]
    [InlineData(null)]
    [InlineData(2L)]
    public void GetVerifyCommand_LogsInfoWithLevelTag(long? trackId)
    {
        string arguments = (
            trackId is { } id
                ? FfMpeg.Tool.GetVerifyTrackCommand("ffmpeg", "media.mkv", id)
                : FfMpeg.Tool.GetVerifyMediaCommand("ffmpeg", "media.mkv", 1)
        ).Arguments;

        _ = arguments.Split("-loglevel ").Should().HaveCount(2);
        _ = arguments.Should().Contain("-loglevel level+info ");
        _ = arguments.Should().NotContain("-threads");
    }
}
