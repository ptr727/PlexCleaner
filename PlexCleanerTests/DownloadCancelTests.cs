using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class DownloadCancelTests
{
    private sealed class ExposedMkvMergeTool : MkvMerge.Tool
    {
        public Task<MediaToolInfo?> LatestAsync(CancellationToken stopToken) =>
            GetLatestVersionWindowsAsync(stopToken);
    }

    private static CancellationToken Cancelled()
    {
        using CancellationTokenSource source = new();
        source.Cancel();
        return source.Token;
    }

    private static void AssertStopLogged(IReadOnlyList<LogEvent> events)
    {
        _ = LogCapture.Messages(events, LogEventLevel.Error).Should().BeEmpty();
        _ = LogCapture.Messages(events, LogEventLevel.Warning).Should().ContainSingle();
    }

    [Fact]
    public async Task GetLatestReleaseAsync_Cancelled_LogsStopNotError()
    {
        string? version = null;
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            version = await GitHubRelease.GetLatestReleaseAsync("owner/repo", Cancelled())
        );

        _ = version.Should().BeNull();
        AssertStopLogged(events);
    }

    [Fact]
    public async Task GetUrlInfoAsync_Cancelled_LogsStopNotError()
    {
        bool result = true;
        MediaToolInfo info = new() { Url = "https://example.invalid/tool.7z" };
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            result = await Tools.GetUrlInfoAsync(info, Cancelled())
        );

        _ = result.Should().BeFalse();
        AssertStopLogged(events);
    }

    [Fact]
    public async Task DownloadFileAsync_Cancelled_LogsStopNotError()
    {
        bool result = true;
        string fileName = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            result = await Tools.DownloadFileAsync(
                new Uri("https://example.invalid/tool.7z"),
                fileName,
                Cancelled()
            )
        );

        _ = result.Should().BeFalse();
        AssertStopLogged(events);
        _ = File.Exists(fileName).Should().BeFalse();
    }

    [Fact]
    public async Task MkvMergeLatestVersion_Cancelled_LogsStopNotError()
    {
        MediaToolInfo? info = new();
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            info = await new ExposedMkvMergeTool().LatestAsync(Cancelled())
        );

        _ = info.Should().BeNull();
        AssertStopLogged(events);
    }
}
