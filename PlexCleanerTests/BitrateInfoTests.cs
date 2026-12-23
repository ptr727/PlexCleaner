using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

public sealed class BitrateInfoTests
{
    [Theory]
    [InlineData(2.5, 2.5, 0.5, 100, true)]
    [InlineData(2.5, double.NaN, double.NaN, 100, true)]
    [InlineData(double.NaN, 2.5, 0.5, 100, true)]
    [InlineData(double.NaN, double.NaN, 0.5, 100, false)]
    [InlineData(0.0, 2.5, 0.5, 100, false)]
    [InlineData(-1.0, 2.5, 0.5, 100, false)]
    [InlineData(2.5, 0.0, 0.5, 100, false)]
    [InlineData(2.5, -1.0, 0.5, 100, false)]
    [InlineData(2.5, 2.5, 1.5, 100, false)]
    [InlineData(2.5, 2.5, 0.5, 0, false)]
    public void Add_Counts_Only_Packets_With_A_Usable_Time_And_Size(
        double pts,
        double dts,
        double duration,
        long size,
        bool counted
    )
    {
        BitrateInfo bitrateInfo = new(0, 1, 0);
        FfMpegToolJsonSchema.Packet packet = NewPacket(0, "video", pts, size);
        packet.DtsTime = dts;
        packet.DurationTime = duration;

        bitrateInfo.Calculate([packet]);

        _ = bitrateInfo.Duration.Should().Be(counted ? 3 : 0);
        _ = bitrateInfo.VideoBitrate.Maximum.Should().Be(counted ? size : 0);
    }

    [Fact]
    public void Calculate_Splits_Streams_And_Ignores_Others()
    {
        BitrateInfo bitrateInfo = new(0, 1, 250);

        bitrateInfo.Calculate([
            NewPacket(0, "video", 0.5, 200),
            NewPacket(1, "audio", 0.5, 100),
            NewPacket(2, "subtitle", 0.5, 1000),
            NewPacket(0, "video", 1.5, 200),
        ]);

        _ = bitrateInfo.VideoBitrate.Maximum.Should().Be(200);
        _ = bitrateInfo.VideoBitrate.Exceeded.Should().Be(0);
        _ = bitrateInfo.AudioBitrate.Maximum.Should().Be(100);
        _ = bitrateInfo.CombinedBitrate.Maximum.Should().Be(300);
        _ = bitrateInfo.CombinedBitrate.Minimum.Should().Be(200);
        _ = bitrateInfo.CombinedBitrate.Exceeded.Should().Be(1);
    }

    private static FfMpegToolJsonSchema.Packet NewPacket(
        long streamIndex,
        string codecType,
        double pts,
        long size
    ) =>
        new()
        {
            StreamIndex = streamIndex,
            CodecType = codecType,
            PtsTime = pts,
            DtsTime = pts,
            Size = size,
        };
}
