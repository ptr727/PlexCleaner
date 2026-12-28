using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class FfMpegIdetCommandTests
{
    [Fact]
    public void GetIdetCommand_RaisesInterlaceThreshold()
    {
        string arguments = FfMpeg.Tool.GetIdetCommand("ffmpeg", "media.mkv").Arguments;

        _ = arguments.Should().Contain("idet=intl_thres=1.1");
        _ = arguments.Should().NotContain("-loglevel");
        _ = arguments.Should().NotContain("-xerror");
    }
}
