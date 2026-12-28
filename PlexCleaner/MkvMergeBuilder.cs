using System.Diagnostics;
using CliWrap;
using CliWrap.Builders;

namespace PlexCleaner;

internal partial class MkvMerge
{
    internal class GlobalOptions(ArgumentsBuilder argumentsBuilder)
    {
        public GlobalOptions Default() =>
            Quiet()
                .UiLanguageEnglish()
                .DisableTrackStatisticsTags()
                .NormalizeLanguageIetfExtended();

        // Print only warnings and errors, since progress lines push them out of the output summary
        public GlobalOptions Quiet() => Add("--quiet");

        // The warnings are read as text, and MkvMerge prints them in the system language
        public GlobalOptions UiLanguageEnglish() => Add("--ui-language").Add("en_US");

        public GlobalOptions NormalizeLanguageIetf(string option) =>
            Add("--normalize-language-ietf").Add(option);

        // Normalize IETF tags to extended format, cmn-Hant -> zh-cmn-Hant
        public GlobalOptions NormalizeLanguageIetfExtended() => NormalizeLanguageIetf("extlang");

        public GlobalOptions DisableTrackStatisticsTags() => Add("--disable-track-statistics-tags");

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

    internal class InputOptions(ArgumentsBuilder argumentsBuilder)
    {
        // Drops tags and attachments whatever RemoveTags says, so a rewrite through MkvMerge never carries tool-added tags.
        public InputOptions Default() => NoGlobalTags().NoTrackTags().NoAttachments().NoButtons();

        public InputOptions Identify(string option) => Add("--identify").Add(option, true);

        public InputOptions NoGlobalTags() => Add("--no-global-tags");

        public InputOptions NoTrackTags() => Add("--no-track-tags");

        public InputOptions NoAttachments() => Add("--no-attachments");

        public InputOptions NoChapters() => Add("--no-chapters");

        public InputOptions NoButtons() => Add("--no-buttons");

        public InputOptions VideoTracks(string option) => Add("--video-tracks").Add(option);

        public InputOptions AudioTracks(string option) => Add("--audio-tracks").Add(option);

        public InputOptions SubtitleTracks(string option) => Add("--subtitle-tracks").Add(option);

        public InputOptions SubCharset(long id, string charSet) =>
            Add("--sub-charset").Add($"{id}:{charSet}");

        public InputOptions NoVideo() => Add("--no-video");

        public InputOptions NoAudio() => Add("--no-audio");

        public InputOptions NoSubtitles() => Add("--no-subtitles");

        public InputOptions SelectTracks(MediaProps mediaProps)
        {
            // Verify correct media type
            Debug.Assert(mediaProps.Parser == MediaTool.ToolType.MkvMerge);

            // Create the track number filters
            // The track numbers are reported by MkvMerge --identify, use the track.id values
            _ =
                mediaProps.Video.Count > 0
                    ? VideoTracks(string.Join(",", mediaProps.Video.Select(item => $"{item.Id}")))
                    : NoVideo();
            _ =
                mediaProps.Audio.Count > 0
                    ? AudioTracks(string.Join(",", mediaProps.Audio.Select(item => $"{item.Id}")))
                    : NoAudio();
            _ =
                mediaProps.Subtitle.Count > 0
                    ? SubtitleTracks(
                        string.Join(",", mediaProps.Subtitle.Select(item => $"{item.Id}"))
                    )
                    : NoSubtitles();
            return this;
        }

        public InputOptions SetDefaultAndOriginalFlags(MediaProps mediaProps)
        {
            foreach (TrackProps item in mediaProps.GetTrackList())
            {
                if (item.Flags.HasFlag(TrackProps.FlagsType.Default))
                {
                    _ = Add("--default-track-flag").Add($"{item.Id}:1");
                }
                if (item.Flags.HasFlag(TrackProps.FlagsType.Original))
                {
                    _ = Add("--original-flag").Add($"{item.Id}:1");
                }
            }
            return this;
        }

        // Without the = MkvMerge appends the numbered VOB files that follow this one
        public InputOptions InputFile(string option) => Add($"={option}", true);

        public InputOptions Add(string option) => Add(option, false);

        public InputOptions Add(string option, bool escape)
        {
            if (string.IsNullOrWhiteSpace(option))
            {
                return this;
            }
            _ = argumentsBuilder.Add(option, escape);
            return this;
        }
    }

    internal class OutputOptions(ArgumentsBuilder argumentsBuilder)
    {
        public OutputOptions IdentificationFormat(string option) =>
            Add("--identification-format").Add(option);

        public OutputOptions IdentificationFormatJson() => IdentificationFormat("json");

        public OutputOptions OutputFile(string option) => Add("--output").Add(option, true);

        public OutputOptions Add(string option) => Add(option, false);

        public OutputOptions Add(string option, bool escape)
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
        IInputOptions GlobalOptions(Action<GlobalOptions> globalOptions);
    }

    internal interface IInputOptions
    {
        IOutputOptions InputOptions(Action<InputOptions> inputOptions);
    }

    internal interface IOutputOptions
    {
        IBuilder OutputOptions(Action<OutputOptions> outputOptions);
    }

    internal interface IBuilder
    {
        Command Build();
    }

    internal class Builder(string targetFilePath)
        : Command(targetFilePath),
            IGlobalOptions,
            IInputOptions,
            IOutputOptions,
            IBuilder
    {
        private readonly ArgumentsBuilder _argumentsBuilder = new();

        public Command Build() => WithArguments(_argumentsBuilder.Build());

        public IInputOptions GlobalOptions(Action<GlobalOptions> globalOptions)
        {
            globalOptions(new(_argumentsBuilder));
            return this;
        }

        public IOutputOptions InputOptions(Action<InputOptions> inputOptions)
        {
            inputOptions(new(_argumentsBuilder));
            return this;
        }

        public IBuilder OutputOptions(Action<OutputOptions> outputOptions)
        {
            outputOptions(new(_argumentsBuilder));
            return this;
        }

        public static IGlobalOptions Create(string targetFilePath) => new Builder(targetFilePath);

        public static Command Version(string targetFilePath) =>
            new Builder(targetFilePath).WithArguments(args => args.Add("--version").Build());
    }
}
