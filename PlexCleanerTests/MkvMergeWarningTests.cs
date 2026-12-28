using System.Globalization;
using AwesomeAssertions;
using CliWrap.Buffered;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

// Sequential because it swaps the global Serilog Log.Logger
[Collection("Sequential")]
public sealed class MkvMergeWarningTests
{
    private const string Output =
        "Warning: file.mkv: Error in the Matroska file structure at position 100.\n"
        + "Warning: Resync failed: no valid Matroska level 1 element found.\n";

    private static (bool Written, IReadOnlyList<LogEvent> Events) IsOutputWritten(
        int exitCode,
        string output
    )
    {
        BufferedCommandResult result = new(
            exitCode,
            DateTimeOffset.MinValue,
            DateTimeOffset.MinValue,
            output,
            string.Empty
        );
        bool written = false;
        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            written = new MkvMerge.Tool().IsOutputWritten(
                result,
                "file.mkv",
                CancellationToken.None,
                "ReMuxToMkvAsync"
            )
        );
        return (written, events);
    }

    [Fact]
    public void GlobalOptions_Default_PrintsOnlyWarningsAndErrorsInEnglish()
    {
        string arguments = MkvMerge
            .Builder.Create("mkvmerge")
            .GlobalOptions(options => options.Default())
            .InputOptions(options => options.Default().InputFile("in.mkv"))
            .OutputOptions(options => options.OutputFile("out.mkv"))
            .Build()
            .Arguments;

        _ = arguments.Should().StartWith("--quiet --ui-language en_US ");
    }

    [Fact]
    public void IsOutputWritten_ExitOne_AcceptsAndLogsTheWarnings()
    {
        (bool written, IReadOnlyList<LogEvent> events) = IsOutputWritten(1, Output);

        _ = written.Should().BeTrue();
        LogEvent logEvent = events.Should().ContainSingle().Which;
        _ = logEvent.Level.Should().Be(LogEventLevel.Warning);
        _ = logEvent
            .RenderMessage(CultureInfo.InvariantCulture)
            .Should()
            .Contain("ReMuxToMkv : ")
            .And.Contain("structure at position 100. | Warning: Resync failed")
            .And.EndWith("\"file.mkv\"");
    }

    [Fact]
    public void IsOutputWritten_InputCutOff_FailsAndLogsTheError()
    {
        (bool written, IReadOnlyList<LogEvent> events) = IsOutputWritten(
            1,
            "Warning: Quicktime/MP4 reader: Could not read chunk number 80/144 with size 1433 from position 153633. Aborting.\n"
        );

        _ = written.Should().BeFalse();
        _ = events.Should().ContainSingle().Which.Level.Should().Be(LogEventLevel.Error);
    }

    [Fact]
    public void IsOutputWritten_TextReplaced_FailsAndLogsTheError()
    {
        (bool written, IReadOnlyList<LogEvent> events) = IsOutputWritten(
            1,
            "Warning: 'file.mkv' track 2: This text subtitle track contains invalid 8-bit characters outside valid multi-byte UTF-8 sequences.\n"
        );

        _ = written.Should().BeFalse();
        _ = events.Should().ContainSingle().Which.Level.Should().Be(LogEventLevel.Error);
    }

    [Fact]
    public void IsOutputWritten_LongOutput_LogsTheLineCountAndASummary()
    {
        string output = string.Join('\n', Enumerable.Range(1, 20).Select(n => $"Warning: {n}."));

        (_, IReadOnlyList<LogEvent> events) = IsOutputWritten(1, output);

        _ = events
            .Should()
            .ContainSingle()
            .Which.RenderMessage(CultureInfo.InvariantCulture)
            .Should()
            .Contain("Lines: 20 : ")
            .And.Contain("Warning: 2. | Warning: 13.")
            .And.Contain("Warning: 20.\" : ");
    }

    [Fact]
    public void IsOutputWritten_ExitZero_LogsNothing()
    {
        (bool written, IReadOnlyList<LogEvent> events) = IsOutputWritten(0, string.Empty);

        _ = written.Should().BeTrue();
        _ = events.Should().BeEmpty();
    }

    [Fact]
    public void IsOutputWritten_ExitTwo_RejectsAndLogsAnError()
    {
        (bool written, IReadOnlyList<LogEvent> events) = IsOutputWritten(2, "Error: open failed.");

        _ = written.Should().BeFalse();
        _ = events.Should().ContainSingle().Which.Level.Should().Be(LogEventLevel.Error);
    }
}
