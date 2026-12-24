namespace PlexCleaner;

public sealed class PacketTimes
{
    // Matroska times are whole milliseconds, which a double does not subtract exactly
    private const double RoundingSeconds = 0.000001;

    private readonly Dictionary<long, List<(double Pts, double Dts)>> _timesByStream = [];

    public void Add(FfMpegToolJsonSchema.Packet packet)
    {
        // Matroska gives cover art neither a PTS nor a DTS
        if (double.IsNaN(packet.PtsTime) && double.IsNaN(packet.DtsTime))
        {
            return;
        }

        if (
            !_timesByStream.TryGetValue(
                packet.StreamIndex,
                out List<(double Pts, double Dts)>? times
            )
        )
        {
            times = [];
            _timesByStream.Add(packet.StreamIndex, times);
        }
        times.Add((packet.PtsTime, packet.DtsTime));
    }

    public bool Matches(PacketTimes other, double toleranceSeconds) =>
        AllTracksMatch(other, (times, otherTimes) =>
            times.Count == otherTimes.Count
            && times
                .Zip(otherTimes)
                .All(pair =>
                    GetShift(pair.First, pair.Second) <= toleranceSeconds + RoundingSeconds
                )
        );

    // An encoder changes the packets of a track, so only its start and end can be compared
    public bool SpansMatch(PacketTimes other, double toleranceSeconds) =>
        AllTracksMatch(other, (times, otherTimes) =>
        {
            (double start, double end) = GetSpan(times);
            (double otherStart, double otherEnd) = GetSpan(otherTimes);
            return Math.Abs(start - otherStart) <= toleranceSeconds + RoundingSeconds
                && Math.Abs(end - otherEnd) <= toleranceSeconds + RoundingSeconds;
        });

    // No timed packets proves nothing, so it does not match
    private bool AllTracksMatch(
        PacketTimes other,
        Func<List<(double Pts, double Dts)>, List<(double Pts, double Dts)>, bool> isMatch
    ) =>
        _timesByStream.Count > 0
        && _timesByStream.Count == other._timesByStream.Count
        && _timesByStream.All(item =>
            other._timesByStream.TryGetValue(
                item.Key,
                out List<(double Pts, double Dts)>? otherTimes
            ) && isMatch(item.Value, otherTimes)
        );

    private static (double Start, double End) GetSpan(List<(double Pts, double Dts)> times)
    {
        List<double> starts =
        [
            .. times.Select(time => double.IsNaN(time.Pts) ? time.Dts : time.Pts),
        ];
        return (starts.Min(), starts.Max());
    }

    // A VfW track has no PTS on its reference frames until a rewrite adds one, so compare the clock both have
    // NaN where they share none, which is never within tolerance
    private static double GetShift((double Pts, double Dts) first, (double Pts, double Dts) second)
    {
        double shift = Math.Abs(first.Pts - second.Pts);
        return double.IsNaN(shift) ? Math.Abs(first.Dts - second.Dts) : shift;
    }
}
