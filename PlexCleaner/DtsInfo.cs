namespace PlexCleaner;

internal sealed class DtsInfo
{
    // Matroska stores whole milliseconds, so any step below this one is a single millisecond
    private const double DenseStepSeconds = 0.0015;

    // MkvMerge can close a 1 ms gap when it writes the repaired track, and a 3 ms gap stayed open when measured
    private const int RepairStepMilliseconds = 3;

    // Packets spaced 2.5 ms apart are stored as steps of 2 and 3 ms
    private const double ShortStepSeconds = 0.0035;

    private readonly Dictionary<long, StreamDts> _streams = [];

    // True when audio but no video carries a non-monotonic DTS, so the audio-only setts filter can repair it
    // Subtitle lines that start together repeat a DTS, and verify decodes no subtitles
    public bool NonMonotonicIsAudioOnly =>
        AudioRepairSteps.Count > 0
        && !_streams.Values.Any(stream => stream.IsNonMonotonic && stream.IsCodecType("video"));

    // Smallest step in milliseconds between two packets of each audio stream that needs a repair
    // A track denser than the container repeats a millisecond, and a forced step would stretch it
    public IReadOnlyDictionary<long, int> AudioRepairSteps =>
        _streams
            .Where(item => item.Value.IsNonMonotonic && item.Value.IsCodecType("audio"))
            .ToDictionary(item => item.Key, item => item.Value.RepairStep);

    // Verify decodes no subtitles, so only an audio or video DTS can be the source of its timestamp failure
    public bool HasNonMonotonicAudioVideoDts =>
        _streams.Values.Any(stream =>
            stream.IsNonMonotonic && (stream.IsCodecType("audio") || stream.IsCodecType("video"))
        );

    // A clean demux analysis means a verify DTS failure arises after decode, where a re-encode passes only by dropping frames
    public static bool IsPostDecodeOnly(DtsInfo? dtsInfo) =>
        dtsInfo is { HasNonMonotonicAudioVideoDts: false };

    public void Add(FfMpegToolJsonSchema.Packet packet)
    {
        // Assess only packets that carry a real DTS. A missing DTS (e.g. Matroska video, which stores no
        // DTS) is reconstructed by the muxer from PTS, whose display order is legitimately non-monotonic
        // for B-frames, so it cannot be judged from packet data and must not be flagged
        if (double.IsNaN(packet.DtsTime))
        {
            return;
        }

        if (!_streams.TryGetValue(packet.StreamIndex, out StreamDts? stream))
        {
            stream = new StreamDts(packet.CodecType, packet.DtsTime);
            _streams.Add(packet.StreamIndex, stream);
            return;
        }
        stream.Add(packet.DtsTime);
    }

    private sealed class StreamDts(string codecType, double firstDts)
    {
        private double _lastDts = firstDts;
        private int _stepCount;
        private int _denseStepCount;
        private int _shortStepCount;
        private bool _hasRepeat;
        private bool _hasBackward;

        // TrueHD has 1200 packets per second, so a healthy track repeats a millisecond
        // Most steps decide it, since a gap raises the average step
        public bool IsDenserThanContainer => _denseStepCount * 2 > _stepCount;

        // A step longer than the packet spacing would stretch the track
        public int RepairStep =>
            IsDenserThanContainer ? 0
            : _shortStepCount * 2 > _stepCount ? 1
            : RepairStepMilliseconds;

        public bool IsNonMonotonic => _hasBackward || (_hasRepeat && !IsDenserThanContainer);

        public bool IsCodecType(string type) =>
            codecType.Equals(type, StringComparison.OrdinalIgnoreCase);

        public void Add(double dts)
        {
            _stepCount++;
            if (dts > _lastDts && dts - _lastDts < DenseStepSeconds)
            {
                _denseStepCount++;
            }
            if (dts > _lastDts && dts - _lastDts < ShortStepSeconds)
            {
                _shortStepCount++;
            }
            _hasBackward |= dts < _lastDts;
            _hasRepeat |= dts == _lastDts;
            _lastDts = dts;
        }
    }
}
