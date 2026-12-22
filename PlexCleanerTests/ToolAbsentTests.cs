using System.Runtime.InteropServices;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class ToolAbsentTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly int _threadCount = Program.Options.ThreadCount;

    public ToolAbsentTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Options.ThreadCount = 1;
        Program.Config.ToolsOptions = new ToolsOptions1
        {
            UseSystem = false,
            RootRelative = false,
            RootPath = Path.Combine(_directory, "tools"),
        };
    }

    public void Dispose()
    {
        Program.Options.ThreadCount = _threadCount;
        Program.Config.ToolsOptions = _toolsOptions;
        Directory.Delete(_directory, true);
    }

    private string CreateFile(string name)
    {
        string fileName = Path.Combine(_directory, name);
        File.WriteAllText(fileName, string.Empty);
        return fileName;
    }

    private static List<string> FailedFiles(IReadOnlyList<LogEvent> events, string taskName) =>
        [
            .. events
                .Where(e =>
                    e.Level == LogEventLevel.Error
                    && e.MessageTemplate.Text == "{TaskName} Error : {FileName}"
                    && e.Properties["TaskName"] is ScalarValue { Value: string task }
                    && task == taskName
                )
                .Select(e => (string)((ScalarValue)e.Properties["FileName"]).Value!),
        ];

    [Fact]
    public async Task GetToolInfo_ToolsAbsent_ReportsMkvFileFailed()
    {
        string media = CreateFile("movie.mkv");
        string other = CreateFile("notes.txt");

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            _ = await ProcessDriver.GetToolInfoAsync(
                [media, other],
                TestContext.Current.CancellationToken,
                CancellationToken.None
            )
        );

        _ = FailedFiles(events, "GetToolInfo").Should().Equal(media);
    }

    [Fact]
    public async Task GetMediaInfo_ToolsAbsent_ReportsMkvFileFailedAndWritesNoSidecar()
    {
        string media = CreateFile("movie.mkv");
        string other = CreateFile("notes.txt");

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            _ = await ProcessDriver.GetMediaInfoAsync(
                [media, other],
                TestContext.Current.CancellationToken,
                CancellationToken.None
            )
        );

        _ = FailedFiles(events, "GetMediaInfo").Should().Equal(media);
        _ = Directory.GetFiles(_directory).Should().BeEquivalentTo([media, other]);
    }

    [Fact]
    public async Task TestMediaInfo_ToolsAbsent_FailsOnlyMkvAndReMuxFiles()
    {
        string media = CreateFile("movie.mkv");
        string reMux = CreateFile("clip.avi");
        string other = CreateFile("notes.txt");

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            _ = await ProcessDriver.TestMediaInfoAsync(
                [media, reMux, other],
                TestContext.Current.CancellationToken,
                CancellationToken.None
            )
        );

        _ = FailedFiles(events, "TestMediaInfo").Should().BeEquivalentTo([media, reMux]);
    }

    [Fact]
    public async Task Update_NoSevenZip_FailsAndLeavesEmptyToolFolder()
    {
        string toolFolder = Path.Combine(
            Program.Config.ToolsOptions.RootPath,
            nameof(MediaTool.ToolFamily.MkvToolNix)
        );
        _ = Directory.CreateDirectory(toolFolder);
        await File.WriteAllTextAsync(
            Path.Combine(toolFolder, "previous"),
            string.Empty,
            TestContext.Current.CancellationToken
        );
        string updateFile = CreateFile("update.7z");

        bool updated = await new MkvMerge.Tool().UpdateAsync(
            updateFile,
            TestContext.Current.CancellationToken,
            CancellationToken.None
        );

        _ = updated.Should().BeFalse();
        _ = Directory.Exists(toolFolder).Should().BeTrue();
        _ = Directory.EnumerateFileSystemEntries(toolFolder).Should().BeEmpty();
    }

    [Fact]
    public async Task SevenZipUpdate_NoSevenZip_FailsAndKeepsPreviousToolFolder()
    {
        string toolFolder = Path.Combine(
            Program.Config.ToolsOptions.RootPath,
            nameof(MediaTool.ToolFamily.SevenZip)
        );
        _ = Directory.CreateDirectory(toolFolder);
        string previous = Path.Combine(toolFolder, "previous");
        await File.WriteAllTextAsync(previous, string.Empty, TestContext.Current.CancellationToken);
        string updateFile = CreateFile("update.7z");

        bool updated = await new SevenZip.Tool().UpdateAsync(
            updateFile,
            TestContext.Current.CancellationToken,
            CancellationToken.None
        );

        _ = updated.Should().BeFalse();
        _ = File.Exists(previous).Should().BeTrue();
    }

    [Theory]
    [InlineData(MediaTool.ToolFamily.FfMpeg)]
    [InlineData(MediaTool.ToolFamily.HandBrake)]
    [InlineData(MediaTool.ToolFamily.MediaInfo)]
    [InlineData(MediaTool.ToolFamily.MkvToolNix)]
    [InlineData(MediaTool.ToolFamily.SevenZip)]
    public void GetLatestVersion_NotWindows_Throws(MediaTool.ToolFamily family)
    {
        Assert.SkipWhen(
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            "Windows queries the network for the latest version"
        );
        MediaTool tool = Tools.GetToolFamilyList().Single(item => item.GetToolFamily() == family);

        Action action = () => _ = tool.GetLatestVersionAsync(TestContext.Current.CancellationToken);

        _ = action.Should().Throw<NotImplementedException>();
    }
}
