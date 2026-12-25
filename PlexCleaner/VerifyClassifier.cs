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

    [GeneratedRegex(@"^\[(?<name>[^ \]]+) @ ")]
    private static partial Regex LoggerNameRegex();

    // The demuxer lines that mean lost packets, most others only name metadata they ignore
    // No packet starts in the first 100 bytes of the file, so stray bytes there lose nothing
    // Position 0 is the start of a block's own data, never of the file
    [GeneratedRegex(
        @"^\[matroska,webm @ [^\]]*\] \[error\] (?!Duplicate element|.* at pos [1-9][0-9]? ).*([Ee]lement|EBML|File ended prematurely|Read error|Invalid track number|Error parsing frame sizes|File is broken)"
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
        IReadOnlySet<string>? ignoredDecoders = null
    )
    {
        // Backstop against a pathological file with many distinct error types
        private const int MaxErrorLines = 50;

        private bool _timestamp;

        // Unique decode-error lines kept for the failure log, deduped by normalized key, insertion ordered
        private readonly HashSet<string> _errorKeys = [];
        private readonly List<string> _errors = [];

        public bool HasErrors => _errors.Count > 0;

        public IReadOnlyList<string> Errors => _errors;

        // A tool can fail with no judged line, the last ignored one then says why
        public string Summary => HasErrors ? string.Join(" | ", _errors) : LastIgnored;

        private string LastIgnored { get; set; } = "";

        // FfProbe reads no container it knows, so there is no container damage to judge
        public bool IsUnknownContainer =>
            failure == VerifyResult.ContainerError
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
                    && ignoredDecoders?.Contains(LoggerNameRegex().Match(line).Groups["name"].Value)
                        != true;

        public void Add(string line)
        {
            line = line.Trim();
            if (line.Length == 0)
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

            // Any other line at error loglevel is a decode error, fail closed; keep the unique lines for
            // the log, deduped by normalized key and capped as a backstop
            if (_errors.Count < MaxErrorLines && _errorKeys.Add(NormalizeKey(line)))
            {
                _errors.Add(line);
            }
        }
    }
}
