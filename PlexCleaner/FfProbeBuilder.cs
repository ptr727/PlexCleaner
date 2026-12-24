using CliWrap;
using CliWrap.Builders;

namespace PlexCleaner;

// https://github.com/FFmpeg/FFmpeg/blob/master/doc/fftools-common-opts.texi
// https://github.com/FFmpeg/FFmpeg/blob/master/doc/ffprobe.texi

internal partial class FfProbe
{
    internal class GlobalOptions(ArgumentsBuilder argumentsBuilder)
    {
        public GlobalOptions Default() => AnalyzeDuration("2G").ProbeSize("2G");

        public GlobalOptions LogLevel() => Add("-loglevel");

        public GlobalOptions LogLevel(string option) => LogLevel().Add(option);

        public GlobalOptions LogLevelError() => LogLevel("error");

        public GlobalOptions HideBanner() => Add("-hide_banner");

        public GlobalOptions AnalyzeDuration() => Add("-analyzeduration");

        public GlobalOptions AnalyzeDuration(string option) => AnalyzeDuration().Add(option);

        public GlobalOptions ProbeSize() => Add("-probesize");

        public GlobalOptions ProbeSize(string option) => ProbeSize().Add(option);

        public GlobalOptions Add(string option) => Add(option, false);

        public GlobalOptions Add(string option, bool escape)
        {
            if (string.IsNullOrWhiteSpace(option))
            {
                return this;
            }
            _ = argumentsBuilder.Add(option, escape);
            return this;
        }
    }

    // TODO: Rename to input or output options
    internal class FfProbeOptions(ArgumentsBuilder argumentsBuilder)
    {
        public FfProbeOptions OutputFormat() => Add("-output_format");

        public FfProbeOptions OutputFormat(string option) => OutputFormat().Add(option);

        public FfProbeOptions OutputFormatJson() => OutputFormat("json");

        public FfProbeOptions ShowStreams() => Add("-show_streams");

        public FfProbeOptions ShowPackets() => Add("-show_packets");

        public FfProbeOptions ShowFormat() => Add("-show_format");

        public FfProbeOptions CountFrames() => Add("-count_frames");

        public FfProbeOptions CountPackets() => Add("-count_packets");

        public FfProbeOptions AnalyzeFrames() => Add("-analyze_frames");

        public FfProbeOptions SelectStreams() => Add("-select_streams");

        public FfProbeOptions SelectStreams(string option) => SelectStreams().Add(option);

        public FfProbeOptions ShowEntries() => Add("-show_entries");

        public FfProbeOptions ShowEntries(string option) => ShowEntries().Add(option);

        public FfProbeOptions SeekStop(TimeSpan timeSpan) =>
            timeSpan == TimeSpan.Zero
                ? this
                : Add("-read_intervals").Add($"%{(int)timeSpan.TotalSeconds}");

        public FfProbeOptions ReadIntervalFrames(int frames) =>
            frames <= 0 ? this : Add("-read_intervals").Add($"%+#{frames}");

        public FfProbeOptions InputFile(string option) => Add(option, true);

        public FfProbeOptions Add(string option) => Add(option, false);

        public FfProbeOptions Add(string option, bool escape)
        {
            if (string.IsNullOrWhiteSpace(option))
            {
                return this;
            }
            _ = argumentsBuilder.Add(option, escape);
            return this;
        }
    }

    internal interface IGlobalOptions
    {
        IFfProbeOptions GlobalOptions(Action<GlobalOptions> globalOptions);
    }

    internal interface IFfProbeOptions
    {
        IBuilder FfProbeOptions(Action<FfProbeOptions> ffprobeOptions);
    }

    internal interface IBuilder
    {
        Command Build();
    }

    internal class Builder(string targetFilePath)
        : Command(targetFilePath),
            IGlobalOptions,
            IFfProbeOptions,
            IBuilder
    {
        private readonly ArgumentsBuilder _argumentsBuilder = new();

        public Command Build() => WithArguments(_argumentsBuilder.Build());

        public IBuilder FfProbeOptions(Action<FfProbeOptions> ffprobeOptions)
        {
            ffprobeOptions(new(_argumentsBuilder));
            return this;
        }

        public IFfProbeOptions GlobalOptions(Action<GlobalOptions> globalOptions)
        {
            globalOptions(new(_argumentsBuilder));
            return this;
        }

        public static IGlobalOptions Create(string targetFilePath) => new Builder(targetFilePath);

        public static Command Version(string targetFilePath) =>
            new Builder(targetFilePath).WithArguments(args => args.Add("-version").Build());
    }
}
