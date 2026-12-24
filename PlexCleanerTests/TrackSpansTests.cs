using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

public sealed class TrackSpansTests
{
    private const double Tolerance = 0.040;

    private static TrackSpans Spans(params (long Stream, double Pts, double Duration)[] packets)
    {
        TrackSpans spans = new();
        foreach ((long stream, double pts, double duration) in packets)
        {
            spans.Add(
                new()
                {
                    StreamIndex = stream,
                    PtsTime = pts,
                    DurationTime = duration,
                }
            );
        }
        return spans;
    }

    private static TrackSpans Spans(params double[] times) =>
        Spans([.. times.Select(time => (0L, time, double.NaN))]);

    [Theory]
    [InlineData(2.0, true)]
    [InlineData(2.040, true)]
    [InlineData(2.041, false)]
    [InlineData(1.936, false)]
    public void Matches_ComparesEnd(double end, bool matches) =>
        Spans(0.0, 0.5, 1.0, 2.0).Matches(Spans(0.0, 0.7, end), Tolerance).Should().Be(matches);

    // The first file starts at 0.1 seconds and the second at zero
    [Theory]
    [InlineData(0.2, 1.9, true)]
    [InlineData(0.241, 1.9, false)]
    [InlineData(0.3, 2.0, false)]
    public void Matches_ComparesFromStartOfFile(double start, double end, bool matches) =>
        Spans((0, 0.1, 0.04), (0, 2.1, 0.04), (1, 0.3, 0.04), (1, 2.0, 0.04))
            .Matches(
                Spans((0, 0.0, 0.04), (0, 2.0, 0.04), (1, start, 0.04), (1, end, 0.04)),
                Tolerance
            )
            .Should()
            .Be(matches);

    [Fact]
    public void Matches_ShorterPacketsWithSameEnd_True() =>
        Spans((1, 0.0, 0.085), (1, 1.915, 0.085))
            .Matches(Spans((1, 0.0, 0.032), (1, 1.984, 0.032)), Tolerance)
            .Should()
            .BeTrue();

    [Fact]
    public void Matches_PresentationOrderNotPacketOrder() =>
        Spans(0.0, 0.16, 0.04).Matches(Spans(0.0, 0.04, 0.16), Tolerance).Should().BeTrue();

    [Fact]
    public void Matches_TrackMissing_False()
    {
        TrackSpans both = Spans((0, 0.0, 0.04), (1, 0.0, 0.04));
        TrackSpans one = Spans((0, 0.0, 0.04));

        _ = both.Matches(one, Tolerance).Should().BeFalse();
        _ = one.Matches(both, Tolerance).Should().BeFalse();
    }

    [Fact]
    public void Matches_NoTimedPackets_False()
    {
        _ = Spans(double.NaN).Matches(Spans(double.NaN), Tolerance).Should().BeFalse();
        _ = Spans(0.0).Matches(Spans(double.NaN), Tolerance).Should().BeFalse();
    }
}
