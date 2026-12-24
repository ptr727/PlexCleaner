using System.Text.Json.Nodes;
using AwesomeAssertions;
using PlexCleaner;
using ptr727.Utilities;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class SidecarFileFailureTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly MediaToolInfo _ffProbeInfo = Tools.FfProbe.Info;
    private readonly MediaToolInfo _mkvMergeInfo = Tools.MkvMerge.Info;
    private readonly MediaToolInfo _mediaInfoInfo = Tools.MediaInfo.Info;

    public SidecarFileFailureTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.ToolsOptions = new ToolsOptions1
        {
            UseSystem = false,
            RootRelative = false,
            RootPath = _directory,
        };
    }

    public void Dispose()
    {
        Program.Config.ToolsOptions = _toolsOptions;
        Tools.FfProbe.Info = _ffProbeInfo;
        Tools.MkvMerge.Info = _mkvMergeInfo;
        Tools.MediaInfo.Info = _mediaInfoInfo;
        Directory.Delete(_directory, true);
    }

    private static string SidecarPath(string mediaFile) =>
        Path.ChangeExtension(mediaFile, ".PlexCleaner");

    [Fact]
    public void Read_Unparsable_Sidecar_Fails()
    {
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        File.WriteAllText(SidecarPath(mediaFile), "{ not json");
        SidecarFile sidecarFile = new(mediaFile);
        bool read = true;

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() => read = sidecarFile.Read());

        _ = read.Should().BeFalse();
        _ = LogCapture
            .Messages(events, LogEventLevel.Error)
            .Should()
            .Contain(message => message.Contains("Failed to read JSON from file"));
    }

    [Theory]
    [InlineData("MediaInfoData")]
    [InlineData("MkvMergeInfoData")]
    [InlineData("FfProbeInfoData")]
    public void Read_Sidecar_Missing_Tool_Data_Fails(string field)
    {
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        JsonNode sidecar = JsonNode.Parse(File.ReadAllText(SidecarPath(mediaFile)))!;
        sidecar[field] = string.Empty;
        File.WriteAllText(SidecarPath(mediaFile), sidecar.ToJsonString());
        SidecarFile sidecarFile = new(mediaFile);
        bool read = true;

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() => read = sidecarFile.Read());

        _ = read.Should().BeFalse();
        _ = LogCapture
            .Messages(events, LogEventLevel.Error)
            .Should()
            .ContainSingle(message => message.Contains("Media info tool data is missing"));
    }

    [Fact]
    public async Task Open_Sidecar_That_Cannot_Be_Written_Fails()
    {
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        SidecarFile sidecarFile = new(mediaFile);
        _ = sidecarFile.Read().Should().BeTrue();
        File.Delete(SidecarPath(mediaFile));
        _ = Directory.CreateDirectory(SidecarPath(mediaFile));
        sidecarFile.State = SidecarFile.StatesType.Verified;
        bool opened = true;

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            opened = await sidecarFile.OpenAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        );

        _ = opened.Should().BeFalse();
        _ = LogCapture
            .Messages(events, LogEventLevel.Error)
            .Should()
            .Contain(message => message.Contains("Failed to write JSON to file"));
    }

    [Fact]
    public async Task Create_AfterFailedToolRead_ClearsToolInfoFailed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        FakeTools.WriteScript(Tools.MediaInfo.GetToolPath(), "exit 1\n");
        SidecarFile sidecarFile = new(mediaFile);

        _ = (
            await sidecarFile.CreateAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = sidecarFile.ToolInfoFailed.Should().BeTrue();

        FakeTools.WriteSampleToolData(_directory);

        _ = (
            await sidecarFile.CreateAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = sidecarFile.ToolInfoFailed.Should().BeFalse();
    }

    [Fact]
    public async Task Open_AfterFailedToolRead_WithCurrentSidecar_ClearsToolInfoFailed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        FakeTools.WriteScript(Tools.MediaInfo.GetToolPath(), "exit 1\n");
        SidecarFile sidecarFile = new(mediaFile);
        _ = (
            await sidecarFile.CreateAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = sidecarFile.ToolInfoFailed.Should().BeTrue();

        _ = (
            await sidecarFile.OpenAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = sidecarFile.ToolInfoFailed.Should().BeFalse();
    }

    [Theory]
    [InlineData("MediaInfoData")]
    [InlineData("MkvMergeInfoData")]
    [InlineData("FfProbeInfoData")]
    public void Read_Sidecar_Unparsable_Tool_Data_Fails(string field)
    {
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        JsonNode sidecar = JsonNode.Parse(File.ReadAllText(SidecarPath(mediaFile)))!;
        sidecar[field] = StringCompression.Compress("{ not json");
        File.WriteAllText(SidecarPath(mediaFile), sidecar.ToJsonString());
        SidecarFile sidecarFile = new(mediaFile);
        bool read = true;

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() => read = sidecarFile.Read());

        _ = read.Should().BeFalse();
        _ = LogCapture
            .Messages(events, LogEventLevel.Error)
            .Should()
            .ContainSingle(message => message.Contains("Failed to de-serialize tool data"));
    }

    [Fact]
    public void Read_Sidecar_Unsupported_Schema_Version_Fails()
    {
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        JsonNode sidecar = JsonNode.Parse(File.ReadAllText(SidecarPath(mediaFile)))!;
        sidecar["SchemaVersion"] = 99;
        File.WriteAllText(SidecarPath(mediaFile), sidecar.ToJsonString());

        _ = new SidecarFile(mediaFile).Read().Should().BeFalse();
    }
}
