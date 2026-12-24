namespace PlexCleaner;

// Keeps no packets, since a TrueHD track has millions
internal sealed class TrackSpans
{
    // Matroska times are whole milliseconds, which a double does not subtract exactly
    private const double RoundingSeconds = 0.000001;

    // In stream order, since an encode drops a stream it does not map and renumbers the rest
    private readonly SortedDictionary<long, TrackSpan> _tracks = [];

    public void Add(FfMpegToolJsonSchema.Packet packet)
    {
        // Matroska gives cover art neither a PTS nor a DTS
        if (double.IsNaN(packet.PtsTime) && double.IsNaN(packet.DtsTime))
        {
            return;
        }

        if (!_tracks.TryGetValue(packet.StreamIndex, out TrackSpan? track))
        {
            track = new();
            _tracks.Add(packet.StreamIndex, track);
        }
        track.Add(packet);
    }

    // FFmpeg moves the whole file to start at zero, so the times are relative to the start of the file
    // No timed packets proves nothing, so it does not match
    public bool Matches(TrackSpans other, double toleranceSeconds)
    {
        if (_tracks.Count == 0 || _tracks.Count != other._tracks.Count)
        {
            return false;
        }

        List<(Span First, Span Second)> spans =
        [
            .. _tracks.Values.Zip(other._tracks.Values, TrackSpan.OnSharedClock),
        ];
        double shift = spans.Min(pair => pair.Second.Start) - spans.Min(pair => pair.First.Start);
        return spans.All(pair =>
            IsWithin(pair.First.Start, pair.Second.Start)
            && (
                // A track can have no packet duration, such as TrueHD
                double.IsNaN(pair.First.End) || double.IsNaN(pair.Second.End)
                    ? IsWithin(pair.First.LastStart, pair.Second.LastStart)
                    : IsWithin(pair.First.End, pair.Second.End)
            )
        );

        // NaN is never within tolerance
        bool IsWithin(double time, double otherTime) =>
            Math.Abs(otherTime - time - shift) <= toleranceSeconds + RoundingSeconds;
    }

    private sealed class TrackSpan
    {
        private Span _pts = Span.Empty;
        private Span _dts = Span.Empty;
        private bool _missingPts;

        public void Add(FfMpegToolJsonSchema.Packet packet)
        {
            _missingPts |= double.IsNaN(packet.PtsTime);
            _pts = _pts.Extend(packet.PtsTime, packet.DurationTime);
            _dts = _dts.Extend(packet.DtsTime, packet.DurationTime);
        }

        // A VfW track has no PTS on its reference frames until a rewrite adds one
        public static (Span First, Span Second) OnSharedClock(TrackSpan first, TrackSpan second) =>
            first._missingPts || second._missingPts
                ? (first._dts, second._dts)
                : (first._pts, second._pts);
    }

    private readonly record struct Span(double Start, double LastStart, double End)
    {
        public static Span Empty =>
            new(double.PositiveInfinity, double.NegativeInfinity, double.NaN);

        public Span Extend(double time, double duration) =>
            double.IsNaN(time)
                ? this
                : new(
                    Math.Min(Start, time),
                    Math.Max(LastStart, time),
                    time >= LastStart ? time + duration : End
                );
    }
}
