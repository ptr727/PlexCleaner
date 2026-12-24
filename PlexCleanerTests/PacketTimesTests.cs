using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

public sealed class PacketTimesTests
{
    private const double Tolerance = 0.040;

    private static PacketTimes Times(params (long Stream, double Pts, double Dts)[] packets)
    {
        PacketTimes packetTimes = new();
        foreach ((long stream, double pts, double dts) in packets)
        {
            packetTimes.Add(
                new()
                {
                    StreamIndex = stream,
                    PtsTime = pts,
                    DtsTime = dts,
                }
            );
        }
        return packetTimes;
    }

    private static PacketTimes Times(params double[] times) =>
        Times([.. times.Select(time => (1L, time, time))]);

    [Fact]
    public void Matches_DuplicateNudgedByOneMillisecond_True() =>
        Times(0.0, 0.032, 0.032, 0.096)
            .Matches(Times(0.0, 0.032, 0.033, 0.096), Tolerance)
            .Should()
            .BeTrue();

    [Theory]
    [InlineData(1.040, true)]
    [InlineData(1.0404, false)]
    [InlineData(1.041, false)]
    public void Matches_ShiftAtTolerance_Inclusive(double shifted, bool matches) =>
        Times(1.0).Matches(Times(shifted), Tolerance).Should().Be(matches);

    [Fact]
    public void Matches_MiddleShiftedWithSameStartAndEnd_False() =>
        Times(0.0, 1.0, 2.0, 3.0)
            .Matches(Times(0.0, 1.0, 2.156, 3.0), Tolerance)
            .Should()
            .BeFalse();

    [Theory]
    [InlineData(0.5, 1.0, 2.0)]
    [InlineData(0.0, 1.0, 2.5)]
    public void Matches_StartOrEndShifted_False(double first, double second, double third) =>
        Times(0.0, 1.0, 2.0).Matches(Times(first, second, third), Tolerance).Should().BeFalse();

    [Fact]
    public void Matches_PacketMissing_False() =>
        Times(0.0, 1.0, 2.0).Matches(Times(0.0, 1.0), Tolerance).Should().BeFalse();

    [Fact]
    public void Matches_StreamMissing_False()
    {
        PacketTimes both = Times((0, 0.0, 0.0), (1, 0.0, 0.0));
        PacketTimes one = Times((0, 0.0, 0.0));

        _ = both.Matches(one, Tolerance).Should().BeFalse();
        _ = one.Matches(both, Tolerance).Should().BeFalse();
    }

    [Fact]
    public void Matches_NoTimedPackets_False() =>
        new PacketTimes().Matches(new PacketTimes(), Tolerance).Should().BeFalse();

    [Fact]
    public void Matches_PtsAddedToDtsOnlyPacket_ComparesDts()
    {
        PacketTimes original = Times((0, double.NaN, 1.0));

        _ = original.Matches(Times((0, 1.12, 1.0)), Tolerance).Should().BeTrue();
        _ = original.Matches(Times((0, 1.0, 1.12)), Tolerance).Should().BeFalse();
    }

    [Fact]
    public void Matches_NoSharedClock_False() =>
        Times((0, double.NaN, 1.0))
            .Matches(Times((0, 1.0, double.NaN)), Tolerance)
            .Should()
            .BeFalse();

    [Fact]
    public void Add_CoverArtWithoutTime_Skipped() =>
        Times((0, 0.0, 0.0), (2, double.NaN, double.NaN))
            .Matches(Times((0, 0.0, 0.0)), Tolerance)
            .Should()
            .BeTrue();
}
