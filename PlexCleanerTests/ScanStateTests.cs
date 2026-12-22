using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class ScanStateTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly bool _useSidecarFiles = Program.Config.ProcessOptions.UseSidecarFiles;
    private readonly bool _deInterlace = Program.Config.ProcessOptions.DeInterlace;
    private readonly bool _removeClosedCaptions = Program
        .Config
        .ProcessOptions
        .RemoveClosedCaptions;
    private readonly bool _sidecarUpdateOnToolChange = Program
        .Config
        .ProcessOptions
        .SidecarUpdateOnToolChange;
    private readonly bool _quickScan = Program.Options.QuickScan;
    private readonly MediaToolInfo _ffProbeInfo = Tools.FfProbe.Info;
    private readonly MediaToolInfo _mkvMergeInfo = Tools.MkvMerge.Info;
    private readonly MediaToolInfo _mediaInfoInfo = Tools.MediaInfo.Info;

    public ScanStateTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.ProcessOptions.UseSidecarFiles = true;
        Program.Config.ProcessOptions.DeInterlace = true;
        Program.Config.ProcessOptions.RemoveClosedCaptions = true;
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
        Program.Config.ProcessOptions.UseSidecarFiles = _useSidecarFiles;
        Program.Config.ProcessOptions.DeInterlace = _deInterlace;
        Program.Config.ProcessOptions.RemoveClosedCaptions = _removeClosedCaptions;
        Program.Config.ProcessOptions.SidecarUpdateOnToolChange = _sidecarUpdateOnToolChange;
        Program.Options.QuickScan = _quickScan;
        Directory.Delete(_directory, true);
    }

    private static async Task<ProcessFile> OpenProcessFileAsync(string mediaFile)
    {
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        return processFile;
    }

    private static string WriteFailingTool(string toolPath)
    {
        FakeTools.WriteScript(toolPath, "touch \"$0.ran\"\nexit 1\n");
        return toolPath + ".ran";
    }

    [Fact]
    public async Task RemoveClosedCaptions_CleanScan_SetsScannedCaptionsAndSkipsNextRun()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string ffProbe = Tools.FfProbe.GetToolPath();
        FakeTools.WriteScript(ffProbe, "echo '{ \"streams\": [ { \"closed_captions\": 0 } ] }'\n");

        ProcessFile processFile = await OpenProcessFileAsync(mediaFile);
        _ = (
            await processFile.RemoveClosedCaptionsAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.ScannedCaptions);

        string marker = WriteFailingTool(ffProbe);
        ProcessFile nextRun = await OpenProcessFileAsync(mediaFile);
        _ = nextRun.State.Should().Be(SidecarFile.StatesType.ScannedCaptions);
        _ = (
            await nextRun.RemoveClosedCaptionsAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = File.Exists(marker).Should().BeFalse();
        _ = processFile.Modified.Should().BeFalse();
        _ = nextRun.Modified.Should().BeFalse();
    }

    [Fact]
    public async Task DeInterlace_CleanScan_SetsScannedInterlaceAndSkipsNextRun()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(
            ffMpeg,
            """
            echo '[Parsed_idet_0 @ 0] Repeated Fields: Neither: 1000 Top: 0 Bottom: 0' >&2
            echo '[Parsed_idet_0 @ 0] Single frame detection: TFF: 0 BFF: 0 Progressive: 1000 Undetermined: 0' >&2
            echo '[Parsed_idet_0 @ 0] Multi frame detection: TFF: 0 BFF: 0 Progressive: 1000 Undetermined: 0' >&2

            """
        );

        ProcessFile processFile = await OpenProcessFileAsync(mediaFile);
        _ = (
            await processFile.DeInterlaceAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.ScannedInterlace);

        string marker = WriteFailingTool(ffMpeg);
        ProcessFile nextRun = await OpenProcessFileAsync(mediaFile);
        _ = nextRun.State.Should().Be(SidecarFile.StatesType.ScannedInterlace);
        _ = (
            await nextRun.DeInterlaceAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = File.Exists(marker).Should().BeFalse();
        _ = processFile.Modified.Should().BeFalse();
        _ = nextRun.Modified.Should().BeFalse();
    }

    // FFmpeg reports the counts of each segment when the video changes midway
    [Fact]
    public async Task GetIdetText_WarningsBetweenSegments_KeepsEveryCountAndTheFirstAndLastWarnings()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            """
            for s in 1 2 3; do
                for i in 1 2 3 4 5 6 7 8 9; do echo "warning $s.$i" >&2; done
                echo "[Parsed_idet_0 @ 0] segment $s" >&2
            done

            """
        );

        (bool success, string text, _) = await Tools.FfMpeg.GetIdetTextAsync(
            "name.mkv",
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = success.Should().BeTrue();
        _ = text.Split('\n')
            .Should()
            .Equal([
                .. Enumerable.Range(1, 3).Select(s => $"[Parsed_idet_0 @ 0] segment {s}"),
                .. Enumerable.Range(1, 2).Select(i => $"warning 1.{i}"),
                .. Enumerable.Range(2, 8).Select(i => $"warning 3.{i}"),
            ]);
    }

    [Fact]
    public async Task GetIdetText_KilledExternally_RecordsToolError()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "kill -9 $$\n");

        (bool success, _, _) = await Tools.FfMpeg.GetIdetTextAsync(
            "name.mkv",
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = success.Should().BeFalse();
        _ = ToolErrorScope.Count.Should().Be(1);
    }

    [Fact]
    public async Task DeInterlace_DecodeErrorRateExceeded_SkipsDetectionWithoutScanState()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            """
            echo '[Parsed_idet_0 @ 0] Repeated Fields: Neither: 318 Top: 0 Bottom: 0' >&2
            echo '[Parsed_idet_0 @ 0] Single frame detection: TFF: 300 BFF: 0 Progressive: 10 Undetermined: 8' >&2
            echo '[Parsed_idet_0 @ 0] Multi frame detection: TFF: 300 BFF: 0 Progressive: 10 Undetermined: 8' >&2
            echo 'Decode error rate 0.9 exceeds maximum 0.666667' >&2
            exit 69

            """
        );
        string handBrakeMarker = WriteFailingTool(Tools.HandBrake.GetToolPath());

        ProcessFile processFile = await OpenProcessFileAsync(mediaFile);
        _ = (
            await processFile.DeInterlaceAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = File.Exists(handBrakeMarker).Should().BeFalse();
        _ = processFile.Modified.Should().BeFalse();
    }

    [Fact]
    public async Task DeInterlace_CleanScanWithoutSidecars_ProbesNoMediaProps()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            """
            echo '[Parsed_idet_0 @ 0] Repeated Fields: Neither: 1000 Top: 0 Bottom: 0' >&2
            echo '[Parsed_idet_0 @ 0] Single frame detection: TFF: 0 BFF: 0 Progressive: 1000 Undetermined: 0' >&2
            echo '[Parsed_idet_0 @ 0] Multi frame detection: TFF: 0 BFF: 0 Progressive: 1000 Undetermined: 0' >&2

            """
        );
        string marker = WriteFailingTool(Tools.FfProbe.GetToolPath());
        ProcessFile processFile = await OpenProcessFileAsync(mediaFile);
        Program.Config.ProcessOptions.UseSidecarFiles = false;

        _ = (
            await processFile.DeInterlaceAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.ScannedInterlace);
        _ = File.Exists(marker).Should().BeFalse();
    }

    [Fact]
    public async Task RemoveClosedCaptions_ScanFails_LeavesStateUnchanged()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        _ = WriteFailingTool(Tools.FfProbe.GetToolPath());

        ProcessFile processFile = await OpenProcessFileAsync(mediaFile);
        _ = (
            await processFile.RemoveClosedCaptionsAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = (await OpenProcessFileAsync(mediaFile)).State.Should().Be(SidecarFile.StatesType.None);
    }

    [Fact]
    public async Task RemoveClosedCaptions_QuickScan_DoesNotSetScannedCaptions()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        Program.Options.QuickScan = true;
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            "echo '{ \"streams\": [ { \"closed_captions\": 0 } ] }'\n"
        );

        ProcessFile processFile = await OpenProcessFileAsync(mediaFile);
        _ = (
            await processFile.RemoveClosedCaptionsAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = (await OpenProcessFileAsync(mediaFile)).State.Should().Be(SidecarFile.StatesType.None);
    }

    [Fact]
    public void Read_ToolChange_KeepsVerifiedAndScannedFlags()
    {
        Program.Config.ProcessOptions.SidecarUpdateOnToolChange = true;
        const SidecarFile.StatesType stored =
            SidecarFile.StatesType.SetLanguage
            | SidecarFile.StatesType.Verified
            | SidecarFile.StatesType.ScannedInterlace
            | SidecarFile.StatesType.ScannedCaptions;
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory, stored);
        Tools.FfProbe.Info = new MediaToolInfo(Tools.FfProbe) { Version = "99.0" };

        SidecarFile sidecarFileState = new(mediaFile);
        (bool read, bool current) = sidecarFileState.Read(true);
        _ = read.Should().BeTrue();
        _ = current.Should().BeFalse();
        _ = sidecarFileState.State.Should().Be(stored);
    }
}
