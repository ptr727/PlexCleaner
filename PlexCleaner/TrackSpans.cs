namespace PlexCleaner;

// Keeps no packets, since a TrueHD track has millions
public sealed class TrackSpans
{
    // Matroska times are whole milliseconds, which a double does not subtract exactly
    private const double RoundingSeconds = 0.000001;

    private readonly Dictionary<long, Span> _spans = [];

    public void Add(FfMpegToolJsonSchema.Packet packet)
    {
        double start = double.IsNaN(packet.PtsTime) ? packet.DtsTime : packet.PtsTime;
        // Matroska gives cover art neither a PTS nor a DTS
        if (double.IsNaN(start))
        {
            return;
        }

        double end = start + (double.IsNaN(packet.DurationTime) ? 0 : packet.DurationTime);
        _spans[packet.StreamIndex] = _spans.TryGetValue(packet.StreamIndex, out Span span)
            ? new(
                Math.Min(span.Start, start),
                Math.Max(span.LastStart, start),
                Math.Max(span.End, end)
            )
            : new(start, start, end);
    }

    // FFmpeg moves the whole file to start at zero, so the times are relative to the start of the file
    // No timed packets proves nothing, so it does not match
    public bool Matches(TrackSpans other, double toleranceSeconds)
    {
        if (_spans.Count == 0 || _spans.Count != other._spans.Count)
        {
            return false;
        }

        double shift =
            other._spans.Values.Min(span => span.Start) - _spans.Values.Min(span => span.Start);
        return _spans.All(item =>
            other._spans.TryGetValue(item.Key, out Span otherSpan)
            && IsWithin(item.Value.Start, otherSpan.Start)
            // Packet lengths differ by codec, and a track can have no packet duration
            && (
                IsWithin(item.Value.End, otherSpan.End)
                || IsWithin(item.Value.LastStart, otherSpan.LastStart)
            )
        );

        bool IsWithin(double time, double otherTime) =>
            Math.Abs(otherTime - time - shift) <= toleranceSeconds + RoundingSeconds;
    }

    private readonly record struct Span(double Start, double LastStart, double End);
}
