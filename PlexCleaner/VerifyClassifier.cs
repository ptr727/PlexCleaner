using System.Globalization;
using System.Text.RegularExpressions;

namespace PlexCleaner;

internal static partial class VerifyClassifier
{
    // Non-monotonic-DTS muxer warnings emitted by the -f null muxer at error loglevel
    private static readonly List<string> s_timestampSignatures =
    [
        "non monotonically increasing dts to muxer",
    ];

    // FfMpeg names the decoder that logs a line, and probing decodes subtitles in every run
    [GeneratedRegex(
        @"^\[(ass|cc_dec|dvbsub|dvdsub|jacosub|libaribb24|libaribcaption|libzvbi_teletextdec|microdvd|mov_text|mpl2|pgssub|pjs|realtext|sami|srt|ssa|stl|subrip|subviewer1?|text|vplayer|webvtt|xsub) @ "
    )]
    private static partial Regex SubtitleDecoderRegex();

    // The text decodes in full when av_parse_color() in FFmpeg does not know a font color, and only the color is lost
    // These are its three messages in FFmpeg 8.1.2, all logged at error level
    [GeneratedRegex(
        @"^\[[^\]]+\] (Cannot find color '|Invalid 0xRRGGBB\[AA\] color string: '|Invalid alpha value specifier ')"
    )]
    private static partial Regex SubtitleColorRegex();

    [GeneratedRegex(@"^\[(?<name>[^ \]]+) @ ")]
    private static partial Regex LoggerNameRegex();

    // FfMpeg writes the level after the context names when the log level asks for it
    [GeneratedRegex(
        @"^(?<context>(?:\[[^\]]+ @ [^\]]+\] )*)\[(?<level>quiet|panic|fatal|error|warning|info|verbose|debug|trace)\] ?"
    )]
    private static partial Regex LevelTagRegex();

    // A decoder can hide damage this way, log it below error level, and exit clean.
    // Changed FFmpeg behavior or wording is checked against these facts, measured or read from source on FFmpeg 8.1.2.
    // With frame threading, output_frame() in h264dec.c copies decode_error_flags from a shared atomic.
    // It does not wait for the thread that decodes the frame.
    // Its comment says the frame has already finished decoding, which is not always true.
    // So the "corrupt decoded frame" message is lost at random, and so is exit code 183 with -xerror.
    // - The single-track command on three damaged files found it in 0 of 18 runs with several threads.
    // - The same command found it in 9 of 9 runs with -threads 1.
    // - The whole-file command also missed it once in 27 runs.
    // FFmpeg fixed an earlier form of this in 2023: https://ffmpeg.org/pipermail/ffmpeg-devel/2023-September/314350.html
    // Reported upstream: https://code.ffmpeg.org/FFmpeg/FFmpeg/issues/27433
    // FFmpeg 8.1.2 built with a wait before that copy found the damage in 18 of 18 runs.
    // Once FFmpeg ships such a fix, the exit code alone is enough for H.264.
    // FFmpeg master had the same code in December 2026.
    // In error_resilience.c, ff_er_frame_end() logs the "concealing" line at info level from the decoding thread.
    // So the line does not depend on the flag, and it appeared in 36 of 36 runs.
    // Alternatives:
    // - -err_detect explode does not work, since ff_er_frame_end() returns no error.
    // - -thread_type slice does not work, since it turns concealment off and missed one of the three files.
    // - -threads 1 works, but it takes about seven times as long.
    // Limits:
    // - HEVC has no concealment step, and 5 of 48 damaged HEVC clips were reported in every mode, -threads 1 included.
    // - The missed HEVC damage is reported upstream: https://code.ffmpeg.org/FFmpeg/FFmpeg/issues/27434
    // - FFmpeg skips concealment for field-coded H.264.
    [GeneratedRegex(
        @"^\[(?<name>[^ \]]+) @ [^\]]+\] concealing [0-9]+ DC, [0-9]+ AC, [0-9]+ MV errors"
    )]
    private static partial Regex ConcealingRegex();

    // FFmpeg logs this error for valid TrueHD audio, so alone it is not damage.
    // These facts are read from source and measured on FFmpeg 8.1.2.
    // A TrueHD track can hold a stereo, a 5.1, and a 7.1 layer.
    // Where the last layer codes all the sound, FFmpeg plays only that one.
    // Its read_decoding_params() in mlpdec.c rejects a block whose quant_step_size is above its huff_lsbs.
    // It reads the first block of the layers it does not play too, and Blu-ray tracks hold such blocks in the 5.1 layer.
    // - One film had 13 of them, and every checksum around the first one was correct.
    // - FFmpeg built without the check decoded the same 11,122,311 frames, bit for bit.
    // In a layer that is played, the block's samples are lost.
    // The lossless check at the next restart header then fails, which FFmpeg logs only as a warning.
    // - Of 3,000 damaged copies of a clip, 40 logged this error, and the sound changed in 36 of them.
    // - All 36 failed the lossless check, and in one of them that warning was the only other sign of damage.
    // - The other 4 passed the lossless check.
    // Limits:
    // - The lossless check has 8 bits, so about 1 in 256 lost blocks passes it by chance.
    // - A block after the last restart header is not checked, which is about the last 0.1 seconds.
    // RegressionTests/synthetic/truehd.py writes both cases, and synthesize.py fails when FFmpeg logs them differently.
    [GeneratedRegex(
        @"^\[(?<decoder>(mlp|truehd) @ [^\]]+)\] quant_step_size larger than huff_lsbs$"
    )]
    private static partial Regex TrueHdRejectedBlockRegex();

    [GeneratedRegex(@"^\[(?<decoder>(mlp|truehd) @ [^\]]+)\] Lossless check failed")]
    private static partial Regex TrueHdLosslessRegex();

    // Only an input stream context carries the index that the track list uses
    [GeneratedRegex(@"^\[[va]ist#0:(?<index>[0-9]+)/")]
    private static partial Regex InputStreamRegex();

    // The demuxer lines that mean lost packets, most others only name metadata they ignore
    // No packet starts in the first 100 bytes of the file, so stray bytes there lose nothing
    // Position 0 is the start of a block's own data, never of the file
    // FfMpeg puts its input index before the demuxer name, FfProbe does not
    [GeneratedRegex(
        @"^\[(?:in#0/)?matroska,webm @ [^\]]*\] \[error\] (?!Duplicate element|.* at pos [1-9][0-9]? ).*([Ee]lement|EBML|File ended prematurely|Read error|Invalid track number|Error parsing frame sizes|File is broken)"
    )]
    private static partial Regex MatroskaDamageRegex();

    // A sample cut short is only a warning
    [GeneratedRegex(
        @"^\[mov,mp4,m4a,3gp,3g2,mj2 @ [^\]]*\] (\[warning\] Packet corrupt|\[error\] .*(partial file|moov atom not found|error reading header|broken header|STSC and STCO|not at top-level|wrong sample count|unaligned chunk|wrong chunk count|is too large))"
    )]
    private static partial Regex Mp4DamageRegex();

    // Mask pointer addresses and standalone numbers so lines differing only by those collapse to one
    // key; word boundaries keep digits inside identifiers like h264 or mpeg2 so distinct codecs stay apart
    [GeneratedRegex(@"0x[0-9a-fA-F]+|\b[0-9]+\b")]
    private static partial Regex VariableDataRegex();

    private static string NormalizeKey(string line) => VariableDataRegex().Replace(line, "*");

    public static VerifyResult Classify(string stderr)
    {
        Accumulator accumulator = new();
        if (!string.IsNullOrEmpty(stderr))
        {
            foreach (string line in stderr.Split('\n'))
            {
                accumulator.Add(line);
            }
        }
        return accumulator.Result;
    }

    // Judges only the lines that belong to the failure it looks for
    // The ignored decoders belong to tracks that the run probes but does not check
    internal sealed class Accumulator(
        VerifyResult failure = VerifyResult.DecodeError,
        IReadOnlySet<string>? ignoredDecoders = null,
        bool beforeRemux = false
    )
    {
        // Backstop against a pathological file with many distinct error types
        private const int MaxErrorLines = 50;

        private bool _timestamp;

        // A line with no level tag continues the line before it
        private bool _errorLevel = true;

        // The rejected block line of each TrueHD decoder, since a file can hold several tracks
        private readonly Dictionary<string, string> _rejectedBlocks = [];

        private readonly HashSet<long> _damagedStreams = [];
        private readonly HashSet<string> _concealingDecoders = [];

        public VerifyResult Failure => failure;

        public VerifyDamage Damage => new(_damagedStreams, _concealingDecoders);

        // Unique decode-error lines kept for the failure log, deduped by normalized key, insertion ordered
        private readonly HashSet<string> _errorKeys = [];
        private readonly List<string> _errors = [];

        public bool HasErrors => _errors.Count > 0;

        public IReadOnlyList<string> Errors => _errors;

        // A tool can fail with no judged line, the last ignored one then says why
        public string Summary => HasErrors ? string.Join(" | ", _errors) : LastIgnored;

        private string LastIgnored { get; set; } = "";

        // FfProbe reads no container it knows, so there is no container or subtitle damage to judge
        public bool IsUnknownContainer =>
            (failure == VerifyResult.ContainerError || beforeRemux)
            && !HasErrors
            && LastIgnored.EndsWith(
                "Invalid data found when processing input",
                StringComparison.Ordinal
            );

        public VerifyResult Result =>
            HasErrors ? failure
            : _timestamp ? VerifyResult.TimestampOnly
            : VerifyResult.Clean;

        private bool IsJudged(string line) =>
            failure == VerifyResult.ContainerError
                ? MatroskaDamageRegex().IsMatch(line) || Mp4DamageRegex().IsMatch(line)
                : SubtitleDecoderRegex().IsMatch(line) == (failure == VerifyResult.SubtitleError)
                    && !SubtitleColorRegex().IsMatch(line)
                    && ignoredDecoders?.Contains(LoggerNameRegex().Match(line).Groups["name"].Value)
                        != true;

        public void Add(string line)
        {
            line = line.Trim();
            if (line.Length == 0)
            {
                return;
            }

            // Only the decode run logs below error level and needs the level read
            if (failure == VerifyResult.DecodeError && !IsDamageLevel(ref line))
            {
                return;
            }

            if (!IsJudged(line))
            {
                LastIgnored = line;
                return;
            }

            // ffmpeg collapses consecutive identical messages into this marker, it repeats the previous
            // line's classification which is already recorded, so ignore it
            if (line.StartsWith("Last message repeated", StringComparison.Ordinal))
            {
                return;
            }

            // A muxer timestamp warning classifies as TimestampOnly, distinct from a decode error
            if (
                s_timestampSignatures.Any(sig =>
                    line.Contains(sig, StringComparison.OrdinalIgnoreCase)
                )
            )
            {
                _timestamp = true;
                return;
            }

            Match rejected = TrueHdRejectedBlockRegex().Match(line);
            if (rejected.Success)
            {
                _ = _rejectedBlocks.TryAdd(rejected.Groups["decoder"].Value, line);
                LastIgnored = line;
                return;
            }

            // The warning alone is not judged, and it comes after the block that caused it
            Match lossless = TrueHdLosslessRegex().Match(line);
            if (lossless.Success)
            {
                if (
                    _rejectedBlocks.TryGetValue(
                        lossless.Groups["decoder"].Value,
                        out string? rejectedLine
                    )
                )
                {
                    AddError(rejectedLine);
                }
                return;
            }

            AddDamageSource(line);
            AddError(line);
        }

        private void AddError(string line)
        {
            // Any other line at error loglevel is a decode error, fail closed; keep the unique lines for
            // the log, deduped by normalized key and capped as a backstop
            if (_errors.Count < MaxErrorLines && _errorKeys.Add(NormalizeKey(line)))
            {
                _errors.Add(line);
            }
        }

        // Strips the level tag, so the line reads as it does in a run at error level
        private bool IsDamageLevel(ref string line)
        {
            Match match = LevelTagRegex().Match(line);
            if (match.Success)
            {
                _errorLevel = match.Groups["level"].Value is "panic" or "fatal" or "error";
                line = string.Concat(match.Groups["context"].ValueSpan, line.AsSpan(match.Length))
                    .Trim();
            }
            return _errorLevel
                || ConcealingRegex().IsMatch(line)
                || TrueHdLosslessRegex().IsMatch(line);
        }

        private void AddDamageSource(string line)
        {
            Match stream = InputStreamRegex().Match(line);
            if (stream.Success)
            {
                _ = _damagedStreams.Add(
                    long.Parse(stream.Groups["index"].ValueSpan, CultureInfo.InvariantCulture)
                );
            }
            Match concealing = ConcealingRegex().Match(line);
            if (concealing.Success)
            {
                _ = _concealingDecoders.Add(concealing.Groups["name"].Value);
            }
        }
    }
}
