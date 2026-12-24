namespace PlexCleaner;

public sealed class PacketTimes
{
    private readonly Dictionary<long, List<double>> _timesByStream = [];

    public void Add(FfMpegToolJsonSchema.Packet packet)
    {
        // Matroska gives a VfW track only a DTS, and cover art neither a PTS nor a DTS
        double time = double.IsNaN(packet.PtsTime) ? packet.DtsTime : packet.PtsTime;
        if (double.IsNaN(time))
        {
            return;
        }

        if (!_timesByStream.TryGetValue(packet.StreamIndex, out List<double>? times))
        {
            times = [];
            _timesByStream.Add(packet.StreamIndex, times);
        }
        times.Add(time);
    }

    // No timed packets proves nothing, so it does not match
    public bool Matches(PacketTimes other, double toleranceSeconds) =>
        _timesByStream.Count > 0
        && _timesByStream.Count == other._timesByStream.Count
        && _timesByStream.All(item =>
            other._timesByStream.TryGetValue(item.Key, out List<double>? otherTimes)
            && item.Value.Count == otherTimes.Count
            // Matroska times are whole milliseconds, which a double does not subtract exactly
            && item.Value.Zip(otherTimes)
                .All(pair => Math.Round(Math.Abs(pair.First - pair.Second), 3) <= toleranceSeconds)
        );
}
