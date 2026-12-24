using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class MediaReplacedTests : IDisposable
{
    private const string Replaced = "replaced\n";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly bool _verify = Program.Config.ProcessOptions.Verify;
    private readonly bool _reMux = Program.Config.ProcessOptions.ReMux;
    private readonly bool _useSidecarFiles = Program.Config.ProcessOptions.UseSidecarFiles;
    private readonly bool _restoreFileTimestamp = Program
        .Config
        .ProcessOptions
        .RestoreFileTimestamp;
    private readonly HashSet<string> _reMuxExtensions = Program
        .Config
        .ProcessOptions
        .ReMuxExtensions;
    private readonly bool _autoRepair = Program.Config.VerifyOptions.AutoRepair;
    private readonly bool _deleteInvalidFiles = Program.Config.VerifyOptions.DeleteInvalidFiles;
    private readonly bool _registerInvalidFiles = Program.Config.VerifyOptions.RegisterInvalidFiles;
    private readonly int _maximumBitrate = Program.Config.VerifyOptions.MaximumBitrate;
    private readonly MediaToolInfo _ffProbeInfo = Tools.FfProbe.Info;
    private readonly MediaToolInfo _mkvMergeInfo = Tools.MkvMerge.Info;
    private readonly MediaToolInfo _mediaInfoInfo = Tools.MediaInfo.Info;

    public MediaReplacedTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.ProcessOptions.Verify = true;
        Program.Config.ProcessOptions.ReMux = true;
        Program.Config.ProcessOptions.RestoreFileTimestamp = true;
        Program.Config.ProcessOptions.ReMuxExtensions = [".avi"];
        Program.Config.VerifyOptions.AutoRepair = false;
        Program.Config.VerifyOptions.DeleteInvalidFiles = true;
        Program.Config.VerifyOptions.RegisterInvalidFiles = false;
        Program.Config.VerifyOptions.MaximumBitrate = 0;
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
        Program.Config.ProcessOptions.Verify = _verify;
        Program.Config.ProcessOptions.ReMux = _reMux;
        Program.Config.ProcessOptions.UseSidecarFiles = _useSidecarFiles;
        Program.Config.ProcessOptions.RestoreFileTimestamp = _restoreFileTimestamp;
        Program.Config.ProcessOptions.ReMuxExtensions = _reMuxExtensions;
        Program.Config.VerifyOptions.AutoRepair = _autoRepair;
        Program.Config.VerifyOptions.DeleteInvalidFiles = _deleteInvalidFiles;
        Program.Config.VerifyOptions.RegisterInvalidFiles = _registerInvalidFiles;
        Program.Config.VerifyOptions.MaximumBitrate = _maximumBitrate;
        Directory.Delete(_directory, true);
    }

    private async Task<(string MediaFile, ProcessFile ProcessFile)> OpenSampleAsync(
        bool useSidecarFiles
    )
    {
        Program.Config.ProcessOptions.UseSidecarFiles = useSidecarFiles;
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        FakeTools.WriteSampleToolData(_directory);
        ProcessFile processFile = new(mediaFile);
        await ReadAsync(processFile);
        return (mediaFile, processFile);
    }

    private static async Task ReadAsync(ProcessFile processFile) =>
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

    // The remux writes its output, then another program replaces the media before the step moves it
    private static void WriteReplacingMkvMerge(string mediaFile, int exitCode = 0) =>
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            $"for a; do case $a in *.tmp*) echo mkvmerge > \"$a\" ;; esac; done\necho replaced > \"{mediaFile}\"\nexit {exitCode}\n"
        );

    private static async Task HandleFailedFileAsync(ProcessFile processFile, bool deleted) =>
        _ = (
            await processFile.HandleFailedFileAsync(
                "Step",
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .Be(deleted);

    private async Task AssertReplacementKeptAsync(string mediaFile)
    {
        _ = (await File.ReadAllTextAsync(mediaFile, TestContext.Current.CancellationToken))
            .Should()
            .Be(Replaced);
        _ = Directory.GetFiles(_directory, "*.tmp*").Should().BeEmpty();
    }

    [Theory]
    [InlineData("container", true)]
    [InlineData("container", false)]
    [InlineData("tracks", true)]
    [InlineData("tracks", false)]
    [InlineData("encode", true)]
    [InlineData("encode", false)]
    [InlineData("remux", true)]
    [InlineData("remux", false)]
    public async Task Convert_InputReplaced_KeepsNewFile(string step, bool replaced)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        (string mediaFile, ProcessFile processFile) = await OpenSampleAsync(true);
        byte[] original = await File.ReadAllBytesAsync(
            mediaFile,
            TestContext.Current.CancellationToken
        );
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            "for a; do case $a in *.tmp*) echo ffmpeg > \"$a\" ;; esac; done\n"
        );
        FakeTools.WriteScript(Tools.MkvPropEdit.GetToolPath(), "exit 0\n");
        CancellationToken killToken = CancellationToken.None;
        CancellationToken stopToken = TestContext.Current.CancellationToken;

        bool success = step switch
        {
            "container" => (
                await PlexCleaner.Convert.ReMuxToMkvAsync(
                    mediaFile,
                    processFile.MkvMergeProps,
                    () => replaced,
                    killToken,
                    stopToken
                )
            ).Success,
            "tracks" => (
                await PlexCleaner.Convert.ReMuxToMkvAsync(
                    mediaFile,
                    new SelectMediaProps(processFile.MkvMergeProps, true),
                    () => replaced,
                    killToken,
                    stopToken
                )
            ).Success,
            "encode" => (
                await PlexCleaner.Convert.ConvertToMkvAsync(
                    mediaFile,
                    new SelectMediaProps(processFile.FfProbeProps, true),
                    processFile.MkvMergeProps,
                    () => replaced,
                    killToken,
                    stopToken
                )
            ).Success,
            "remux" => await PlexCleaner.Convert.ReMuxAsync(
                mediaFile,
                () => replaced,
                killToken,
                stopToken
            ),
            _ => throw new NotImplementedException(),
        };

        _ = success.Should().Be(!replaced);
        byte[] current = await File.ReadAllBytesAsync(mediaFile, stopToken);
        _ = current.SequenceEqual(original).Should().Be(replaced);
        _ = Directory.GetFiles(_directory, "*.tmp*").Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemuxNonMkvContainer_MediaReplaced_KeepsNewFile(bool useSidecarFiles)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        (string mediaFile, ProcessFile processFile) = await OpenSampleAsync(useSidecarFiles);
        processFile.MkvMergeProps.Container = "AVI";
        WriteReplacingMkvMerge(mediaFile);
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await processFile.RemuxNonMkvContainerAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        await HandleFailedFileAsync(processFile, false);

        await AssertReplacementKeptAsync(mediaFile);
        _ = processFile.Modified.Should().BeFalse();
    }

    // The first read of a file remuxed by its extension is the remux itself
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task RemuxByExtension_MediaReplaced_KeepsNewFile(int exitCode)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string mediaFile = Path.Combine(_directory, "name.avi");
        await File.WriteAllTextAsync(mediaFile, "old", TestContext.Current.CancellationToken);
        WriteReplacingMkvMerge(mediaFile, exitCode);
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "exit 1\n");
        FakeTools.WriteScript(Tools.FfProbe.GetToolPath(), "exit 0\n");
        ProcessFile processFile = new(mediaFile);
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await processFile.RemuxByExtensionAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        await HandleFailedFileAsync(processFile, false);

        await AssertReplacementKeptAsync(mediaFile);
        _ = File.Exists(Path.ChangeExtension(mediaFile, ".mkv")).Should().BeFalse();
    }

    [Fact]
    public async Task RemuxByExtension_MediaReplacedDuringContainerCheck_KeepsNewFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string mediaFile = Path.Combine(_directory, "name.avi");
        await File.WriteAllTextAsync(mediaFile, "old", TestContext.Current.CancellationToken);
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            $"echo replaced > \"{mediaFile}\"\necho '[matroska,webm @ 0x1] [error] File ended prematurely' >&2\n"
        );
        ProcessFile processFile = new(mediaFile);
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await processFile.RemuxByExtensionAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = processFile.InvalidReason.Should().NotBeNull();
        await HandleFailedFileAsync(processFile, false);

        await AssertReplacementKeptAsync(mediaFile);
    }

    // Only the file that failed the verify is deleted
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifyAndRepair_WithoutSidecar_DeletesOnlyTheVerifiedFile(bool replaced)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        (string mediaFile, ProcessFile processFile) = await OpenSampleAsync(false);
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            (replaced ? $"echo replaced > \"{mediaFile}\"\n" : "") + "exit 183\n"
        );
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        await HandleFailedFileAsync(processFile, !replaced);

        _ = File.Exists(mediaFile).Should().Be(replaced);
        if (replaced)
        {
            await AssertReplacementKeptAsync(mediaFile);
        }
    }

    [Fact]
    public async Task VerifyAndRepair_MediaRemovedDuringVerify_IsNotSaved()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        (string mediaFile, ProcessFile processFile) = await OpenSampleAsync(true);
        string sidecarFile = SidecarFile.GetSidecarName(mediaFile);
        byte[] sidecar = await File.ReadAllBytesAsync(
            sidecarFile,
            TestContext.Current.CancellationToken
        );
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), $"rm \"{mediaFile}\"\n");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        await HandleFailedFileAsync(processFile, false);

        _ = (await File.ReadAllBytesAsync(sidecarFile, TestContext.Current.CancellationToken))
            .Should()
            .Equal(sidecar);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task SetLastWriteTimeUtc_WritesOnlyTheMediaLastRead(
        bool useSidecarFiles,
        bool replaced
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        (string mediaFile, ProcessFile processFile) = await OpenSampleAsync(useSidecarFiles);
        string sidecarFile = SidecarFile.GetSidecarName(mediaFile);
        byte[] sidecar = await File.ReadAllBytesAsync(
            sidecarFile,
            TestContext.Current.CancellationToken
        );
        if (replaced)
        {
            await File.WriteAllTextAsync(
                mediaFile,
                Replaced,
                TestContext.Current.CancellationToken
            );
        }
        DateTime oldTime = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await processFile.SetLastWriteTimeUtcAsync(
                oldTime,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .Be(!replaced);

        _ = (File.GetLastWriteTimeUtc(mediaFile) == oldTime).Should().Be(!replaced);
        if (replaced)
        {
            _ = (await File.ReadAllBytesAsync(sidecarFile, TestContext.Current.CancellationToken))
                .Should()
                .Equal(sidecar);
        }
    }

    // The sidecar describes the media the tools read, so the next run finds the new file
    [Fact]
    public async Task GetMediaProps_MediaReplacedDuringRead_IsDetected()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.ProcessOptions.UseSidecarFiles = true;
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        File.Delete(SidecarFile.GetSidecarName(mediaFile));
        FakeTools.WriteSampleToolData(_directory);
        string ffProbe = Tools.FfProbe.GetToolPath();
        string script = await File.ReadAllTextAsync(ffProbe, TestContext.Current.CancellationToken);
        await File.AppendAllTextAsync(
            ffProbe,
            $"echo replaced > \"{mediaFile}\"\n",
            TestContext.Current.CancellationToken
        );
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = new(mediaFile);

        await ReadAsync(processFile);
        await HandleFailedFileAsync(processFile, false);
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);

        await File.WriteAllTextAsync(ffProbe, script, TestContext.Current.CancellationToken);
        ProcessFile nextRun = new(mediaFile);
        await ReadAsync(nextRun);
        _ = nextRun.State.Should().Be(SidecarFile.StatesType.FileModified);
    }
}
