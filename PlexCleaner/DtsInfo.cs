namespace PlexCleaner;

public sealed class DtsInfo
{
    // Matroska stores whole milliseconds
    private const double ContainerStepSeconds = 0.001;

    private readonly Dictionary<long, StreamDts> _streams = [];

    // Stream indexes carrying a non-monotonic DTS, with the per-stream count
    public IReadOnlyDictionary<long, int> NonMonotonicByStream =>
        _streams
            .Where(item => item.Value.NonMonotonicCount > 0)
            .ToDictionary(item => item.Key, item => item.Value.NonMonotonicCount);

    // True if any stream carries a non-monotonic DTS
    public bool HasNonMonotonicDts => _streams.Values.Any(stream => stream.NonMonotonicCount > 0);

    // True when audio but no video carries a non-monotonic DTS, so the audio-only setts filter can repair it
    // Subtitle lines that start together repeat a DTS, and verify decodes no subtitles
    public bool NonMonotonicIsAudioOnly =>
        AudioRepairSteps.Count > 0
        && !_streams.Values.Any(stream =>
            stream.NonMonotonicCount > 0 && stream.IsCodecType("video")
        );

    // Smallest step in milliseconds between two packets of each audio stream that needs a repair
    // A track denser than the container repeats a millisecond, and a forced step would stretch it
    public IReadOnlyDictionary<long, int> AudioRepairSteps =>
        _streams
            .Where(item => item.Value.NonMonotonicCount > 0 && item.Value.IsCodecType("audio"))
            .ToDictionary(item => item.Key, item => item.Value.IsDenserThanContainer ? 0 : 1);

    // Verify decodes no subtitles, so only an audio or video DTS can be the source of its timestamp failure
    public bool HasNonMonotonicAudioVideoDts =>
        _streams.Values.Any(stream =>
            stream.NonMonotonicCount > 0
            && (stream.IsCodecType("audio") || stream.IsCodecType("video"))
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
        private readonly double _firstDts = firstDts;
        private double _lastDts = firstDts;
        private int _stepCount;
        private int _repeatCount;
        private int _backwardCount;

        // TrueHD has 1200 packets per second, so a healthy track repeats a millisecond
        public bool IsDenserThanContainer =>
            _lastDts > _firstDts && (_lastDts - _firstDts) / _stepCount < ContainerStepSeconds;

        public int NonMonotonicCount => _backwardCount + (IsDenserThanContainer ? 0 : _repeatCount);

        public bool IsCodecType(string type) =>
            codecType.Equals(type, StringComparison.OrdinalIgnoreCase);

        public void Add(double dts)
        {
            _stepCount++;
            if (dts < _lastDts)
            {
                _backwardCount++;
            }
            else if (dts == _lastDts)
            {
                _repeatCount++;
            }
            _lastDts = dts;
        }
    }
}
