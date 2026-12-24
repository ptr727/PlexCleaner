using CliWrap;
using CliWrap.Builders;

namespace PlexCleaner;

internal partial class HandBrake
{
    internal class GlobalOptions(ArgumentsBuilder argumentsBuilder)
    {
        // TODO: Consolidate
        public GlobalOptions Default() => this;

        public GlobalOptions Json() => Add("--json");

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
        public InputOptions Input() => Add("--input");

        public InputOptions InputFile(string option) => Input().Add(option, true);

        public InputOptions SeekStop(TimeSpan timeSpan) =>
            timeSpan == TimeSpan.Zero
                ? this
                : Add("--stop-at").Add($"seconds:{(int)timeSpan.TotalSeconds}");

        public InputOptions TestSnippets() =>
            Program.Options.TestSnippets ? SeekStop(Program.SnippetTimeSpan) : this;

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
        public OutputOptions Output() => Add("--output");

        public OutputOptions OutputFile(string option) => Output().Add(option, true);

        public OutputOptions Format() => Add("--format");

        public OutputOptions FormatMatroska() => Format().Add("av_mkv");

        public OutputOptions VideoEncoder() => Add("--encoder");

        public OutputOptions VideoEncoder(string option) => VideoEncoder().Add(option);

        public OutputOptions CombDetect() => Add("--comb-detect");

        public OutputOptions Decomb() => Add("--decomb");

        public OutputOptions AllAudio() => Add("--all-audio");

        public OutputOptions AudioEncoder() => Add("--aencoder");

        public OutputOptions AudioEncoder(string option) => AudioEncoder().Add(option);

        public OutputOptions Subtitle() => Add("--subtitle");

        public OutputOptions Subtitle(string option) => Subtitle().Add(option);

        public OutputOptions NoSubtitles() => Subtitle("none");

        public OutputOptions Add(bool enable, Func<OutputOptions, OutputOptions> func) =>
            enable ? func(this) : this;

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
