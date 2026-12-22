using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class CommandSettingsTests : IDisposable
{
    private readonly string _settingsFile = Program.Options.SettingsFile;

    public void Dispose() => Program.Options.SettingsFile = _settingsFile;

    [Theory]
    [InlineData("GetToolInfo")]
    [InlineData("GetMediaInfo")]
    [InlineData("TestMediaInfo")]
    public async Task Command_MissingSettingsFile_ExitsOne(string command)
    {
        Program.Options.SettingsFile = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Func<CancellationToken, CancellationToken, Task<int>> run = command switch
        {
            "GetToolInfo" => Program.GetToolInfoCommandAsync,
            "GetMediaInfo" => Program.GetMediaInfoCommandAsync,
            _ => Program.TestMediaInfoCommandAsync,
        };
        int exitCode = 0;

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            exitCode = await run(CancellationToken.None, TestContext.Current.CancellationToken)
        );

        _ = exitCode.Should().Be(1);
        _ = LogCapture
            .Messages(events, LogEventLevel.Error)
            .Should()
            .ContainSingle(message =>
                message.StartsWith("Settings file not found", StringComparison.Ordinal)
            );
    }
}
