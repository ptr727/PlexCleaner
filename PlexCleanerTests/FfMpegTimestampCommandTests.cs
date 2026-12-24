using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

public sealed class FfMpegTimestampCommandTests
{
    [Fact]
    public void GetSetTimestampsCommand_FiltersEachStreamByItsStep()
    {
        string arguments = FfMpeg
            .Tool.GetSetTimestampsCommand(
                "ffmpeg",
                "media.mkv",
                "media.tmp14",
                new Dictionary<long, int> { [1] = 0, [3] = 1 }
            )
            .Arguments;

        _ = arguments.Should().Contain("-copyts");
        _ = arguments
            .Should()
            .Contain("-bsf:1 \"setts=pts=max(PTS\\,PREV_OUTPTS+0):dts=max(DTS\\,PREV_OUTDTS+0)\"");
        _ = arguments
            .Should()
            .Contain("-bsf:3 \"setts=pts=max(PTS\\,PREV_OUTPTS+1):dts=max(DTS\\,PREV_OUTDTS+1)\"");
        _ = arguments.Should().NotContain("-bsf:a");
    }
}
