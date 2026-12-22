using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

public sealed class ToolFileNameTests
{
    private const string Name = "/m/A \"B C\" D.mkv";
    private const string Escaped = "\"/m/A \\\"B C\\\" D.mkv\"";

    [Fact]
    public void InputAndOutputFile_NameHoldsQuotes_EscapesThem()
    {
        _ = FfMpeg
            .Builder.Create("tool")
            .GlobalOptions(_ => { })
            .InputOptions(options => options.InputFile(Name))
            .OutputOptions(options => options.OutputFile(Name))
            .Build()
            .Arguments.Should()
            .Be($"-i {Escaped} {Escaped}");
        _ = FfProbe
            .Builder.Create("tool")
            .GlobalOptions(_ => { })
            .FfProbeOptions(options => options.InputFile(Name))
            .Build()
            .Arguments.Should()
            .Be(Escaped);
        _ = HandBrake
            .Builder.Create("tool")
            .GlobalOptions(_ => { })
            .InputOptions(options => options.InputFile(Name))
            .OutputOptions(options => options.OutputFile(Name))
            .Build()
            .Arguments.Should()
            .Be($"--input {Escaped} --output {Escaped}");
        _ = MediaInfo
            .Builder.Create("tool")
            .GlobalOptions(_ => { })
            .MediaInfoOptions(options => options.InputFile(Name))
            .Build()
            .Arguments.Should()
            .Be(Escaped);
        _ = MkvPropEdit
            .Builder.Create("tool")
            .GlobalOptions(_ => { })
            .InputOptions(options => options.InputFile(Name))
            .Build()
            .Arguments.Should()
            .Be(Escaped);
        _ = MkvMerge
            .Builder.Create("tool")
            .GlobalOptions(_ => { })
            .InputOptions(options => options.Identify(Name))
            .OutputOptions(options => options.OutputFile(Name))
            .Build()
            .Arguments.Should()
            .Be($"--identify {Escaped} --output {Escaped}");
        _ = SevenZip
            .Builder.Create("tool")
            .GlobalOptions(_ => { })
            .InputOptions(options => options.InputFile(Name))
            .OutputOptions(options => options.OutputFolder("/m/A B"))
            .Build()
            .Arguments.Should()
            .Be($"{Escaped} \"-o/m/A B\"");
    }

    [Fact]
    public void MkvMergeInputFile_TurnsOffAppendingVobParts() =>
        _ = MkvMerge
            .Builder.Create("tool")
            .GlobalOptions(_ => { })
            .InputOptions(options => options.InputFile("/m/VTS_01_1.VOB"))
            .OutputOptions(_ => { })
            .Build()
            .Arguments.Should()
            .Be("=/m/VTS_01_1.VOB");
}
