using System.Text.Json.Nodes;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;
using ConfigFileJsonSchema = PlexCleaner.ConfigFileJsonSchema4;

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

    [Theory]
    [InlineData(false, "Error opening settings file")]
    [InlineData(true, "Settings file contains incorrect or missing values")]
    public async Task Command_UnusableSettingsFile_ExitsOne(bool parsable, string expected)
    {
        Program.Options.SettingsFile = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            ConfigFileJsonSchema.WriteDefaultsToFile(Program.Options.SettingsFile);
            JsonNode settings = JsonNode.Parse(
                await File.ReadAllTextAsync(
                    Program.Options.SettingsFile,
                    TestContext.Current.CancellationToken
                )
            )!;
            settings["ProcessOptions"]!["DefaultLanguage"] = string.Empty;
            await File.WriteAllTextAsync(
                Program.Options.SettingsFile,
                parsable ? settings.ToJsonString() : "{ not json",
                TestContext.Current.CancellationToken
            );
            int exitCode = 0;

            IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
                exitCode = await Program.GetToolInfoCommandAsync(
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                )
            );

            _ = exitCode.Should().Be(1);
            _ = LogCapture
                .Messages(events, LogEventLevel.Error)
                .Should()
                .ContainSingle(message => message.StartsWith(expected, StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(Program.Options.SettingsFile);
        }
    }
}
