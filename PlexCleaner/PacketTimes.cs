namespace PlexCleaner;

public sealed class PacketTimes
{
    // Matroska times are whole milliseconds, which a double does not subtract exactly
    private const double RoundingSeconds = 0.000001;

    private readonly Dictionary<long, List<PacketTime>> _timesByStream = [];

    public void Add(FfMpegToolJsonSchema.Packet packet)
    {
        // Matroska gives cover art neither a PTS nor a DTS
        if (double.IsNaN(packet.PtsTime) && double.IsNaN(packet.DtsTime))
        {
            return;
        }

        if (!_timesByStream.TryGetValue(packet.StreamIndex, out List<PacketTime>? times))
        {
            times = [];
            _timesByStream.Add(packet.StreamIndex, times);
        }
        times.Add(new PacketTime(packet.PtsTime, packet.DtsTime, packet.DurationTime));
    }

    public bool Matches(PacketTimes other, double toleranceSeconds) =>
        AllTracksMatch(other, (times, otherTimes) =>
            times.Count == otherTimes.Count
            && times
                .Zip(otherTimes)
                .All(pair => IsWithin(GetShift(pair.First, pair.Second), toleranceSeconds))
        );

    // An encoder changes the packets of a track, so only its start and end can be compared
    // FFmpeg moves the whole file to start at zero, so the times are relative to the start of the file
    public bool SpansMatch(PacketTimes other, double toleranceSeconds)
    {
        double fileStart = GetFileStart();
        double otherFileStart = other.GetFileStart();
        return AllTracksMatch(other, (times, otherTimes) =>
        {
            TrackSpan span = GetSpan(times, fileStart);
            TrackSpan otherSpan = GetSpan(otherTimes, otherFileStart);
            // Packet lengths differ by codec, and a track can have no packet duration
            return IsWithin(span.Start - otherSpan.Start, toleranceSeconds)
                && (
                    IsWithin(span.End - otherSpan.End, toleranceSeconds)
                    || IsWithin(span.LastStart - otherSpan.LastStart, toleranceSeconds)
                );
        });
    }

    // No timed packets proves nothing, so it does not match
    private bool AllTracksMatch(
        PacketTimes other,
        Func<List<PacketTime>, List<PacketTime>, bool> isMatch
    ) =>
        _timesByStream.Count > 0
        && _timesByStream.Count == other._timesByStream.Count
        && _timesByStream.All(item =>
            other._timesByStream.TryGetValue(item.Key, out List<PacketTime>? otherTimes)
            && isMatch(item.Value, otherTimes)
        );

    private double GetFileStart() =>
        _timesByStream.Values.SelectMany(times => times).Min(time => time.Start);

    private static TrackSpan GetSpan(List<PacketTime> times, double fileStart) =>
        new(
            times.Min(time => time.Start) - fileStart,
            times.Max(time => time.Start) - fileStart,
            times.Max(time => time.End) - fileStart
        );

    // NaN is never within tolerance
    private static bool IsWithin(double shift, double toleranceSeconds) =>
        Math.Abs(shift) <= toleranceSeconds + RoundingSeconds;

    // A VfW track has no PTS on its reference frames until a rewrite adds one, so compare the clock both have
    // NaN where they share none
    private static double GetShift(PacketTime first, PacketTime second)
    {
        double shift = first.Pts - second.Pts;
        return double.IsNaN(shift) ? first.Dts - second.Dts : shift;
    }

    private readonly record struct PacketTime(double Pts, double Dts, double Duration)
    {
        public double Start => double.IsNaN(Pts) ? Dts : Pts;
        public double End => Start + (double.IsNaN(Duration) ? 0 : Duration);
    }

    private readonly record struct TrackSpan(double Start, double LastStart, double End);
}
