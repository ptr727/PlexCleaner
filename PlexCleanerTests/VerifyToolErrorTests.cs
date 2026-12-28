using System.Globalization;
using System.Runtime.Versioning;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class VerifyToolErrorTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly bool _verify = Program.Config.ProcessOptions.Verify;
    private readonly bool _useSidecarFiles = Program.Config.ProcessOptions.UseSidecarFiles;
    private readonly bool _autoRepair = Program.Config.VerifyOptions.AutoRepair;
    private readonly bool _deleteInvalidFiles = Program.Config.VerifyOptions.DeleteInvalidFiles;
    private readonly bool _registerInvalidFiles = Program.Config.VerifyOptions.RegisterInvalidFiles;
    private readonly int _maximumBitrate = Program.Config.VerifyOptions.MaximumBitrate;
    private readonly MediaToolInfo _ffProbeInfo = Tools.FfProbe.Info;
    private readonly MediaToolInfo _mkvMergeInfo = Tools.MkvMerge.Info;
    private readonly MediaToolInfo _mediaInfoInfo = Tools.MediaInfo.Info;

    public VerifyToolErrorTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.ProcessOptions.Verify = true;
        Program.Config.ProcessOptions.UseSidecarFiles = true;
        Program.Config.VerifyOptions.AutoRepair = true;
        Program.Config.VerifyOptions.DeleteInvalidFiles = true;
        Program.Config.VerifyOptions.MaximumBitrate = 0;

        // An empty tools folder makes every tool fail to launch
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
        Program.Config.ProcessOptions.UseSidecarFiles = _useSidecarFiles;
        Program.Config.VerifyOptions.AutoRepair = _autoRepair;
        Program.Config.VerifyOptions.DeleteInvalidFiles = _deleteInvalidFiles;
        Program.Config.VerifyOptions.RegisterInvalidFiles = _registerInvalidFiles;
        Program.Config.VerifyOptions.MaximumBitrate = _maximumBitrate;
        Directory.Delete(_directory, true);
    }

    private string CreateFile(string name)
    {
        string fileName = Path.Combine(_directory, name);
        File.WriteAllText(fileName, "");
        return fileName;
    }

    [Fact]
    public async Task VerifyMedia_ToolDoesNotRun_IsToolError() =>
        _ = (
            await Tools.FfMpeg.VerifyMediaAsync(
                CreateFile("name.mkv"),
                1,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Result.Should()
            .Be(VerifyResult.ToolError);

    [Theory]
    [InlineData("KILL")]
    [InlineData("TERM")]
    [InlineData("PROF")]
    public async Task VerifyMedia_SignalExit_IsDecodeErrorAndRecordsSignal(string signal)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake FfMpeg is a shell script");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), $"kill -{signal} $$\n", true);

        _ = (
            await Tools.FfMpeg.VerifyMediaAsync(
                CreateFile("name.mkv"),
                1,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Result.Should()
            .Be(VerifyResult.DecodeError);
        _ = ToolErrorScope.SignalCount.Should().Be(1);
        _ = ToolErrorScope.Count.Should().Be(0);
    }

    [Fact]
    public async Task VerifyMedia_ToolWritesStdOut_IsClean()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake FfMpeg is a shell script");
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            "sleep 0.2\necho output || exit 1\n",
            true
        );

        _ = (
            await Tools.FfMpeg.VerifyMediaAsync(
                CreateFile("name.mkv"),
                1,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Result.Should()
            .Be(VerifyResult.Clean);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(183)]
    [InlineData(234)]
    public async Task VerifyMedia_ErrorExit_RecordsNoSignal(int exitCode)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake FfMpeg is a shell script");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), $"exit {exitCode}\n", true);

        _ = (
            await Tools.FfMpeg.VerifyMediaAsync(
                CreateFile("name.mkv"),
                1,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Result.Should()
            .Be(VerifyResult.DecodeError);
        _ = ToolErrorScope.SignalCount.Should().Be(0);
    }

    // HandBrake names a full disk in the middle of its output, which a summary drops
    [Theory]
    [InlineData("av_interleaved_write_frame failed with error 'No space left on device'", 4, 1)]
    [InlineData("Error: The drive may be full. Exception details: No space left to write to", 2, 1)]
    [InlineData("No space left on device", 0, 0)]
    [InlineData("Encode failed", 4, 0)]
    public async Task Execute_FullDisk_RecordsToolErrorOnFailure(
        string line,
        int exitCode,
        int count
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake HandBrake is a shell script");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        FakeTools.WriteScript(
            Tools.HandBrake.GetToolPath(),
            $"for i in 1 2 3; do echo start; done\ncat <<'END'\n{line}\nEND\nfor i in 1 2 3 4 5 6 7 8 9; do echo end; done\nexit {exitCode}\n"
        );

        _ = (
            await Tools.HandBrake.ConvertToMkvAsync(
                CreateFile("name.mkv"),
                Path.Combine(_directory, "name.tmp"),
                false,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .Be(exitCode == 0);
        _ = ToolErrorScope.Count.Should().Be(count);
    }

    [Theory]
    [InlineData("exit 0", SidecarFile.StatesType.None, true, SidecarFile.StatesType.None, 1)]
    [InlineData(
        "echo '[matroska,webm @ 0x1] [error] File ended prematurely' >&2",
        SidecarFile.StatesType.None,
        false,
        SidecarFile.StatesType.VerifyFailed,
        2
    )]
    [InlineData(
        "[ $(wc -l < \"$0.runs\") -gt 1 ] || echo '[matroska,webm @ 0x1] [error] Read error' >&2",
        SidecarFile.StatesType.None,
        true,
        SidecarFile.StatesType.None,
        2
    )]
    [InlineData("kill -9 $$", SidecarFile.StatesType.None, false, SidecarFile.StatesType.None, 2)]
    [InlineData(
        "echo 'name.avi: Invalid data found when processing input' >&2; kill -9 $$",
        SidecarFile.StatesType.None,
        false,
        SidecarFile.StatesType.None,
        2
    )]
    [InlineData("exit 1", SidecarFile.StatesType.None, false, SidecarFile.StatesType.None, 2)]
    [InlineData(
        "echo 'name.avi: Invalid data found when processing input' >&2; exit 1",
        SidecarFile.StatesType.None,
        true,
        SidecarFile.StatesType.None,
        1
    )]
    [InlineData(
        "exit 1",
        SidecarFile.StatesType.Verified,
        true,
        SidecarFile.StatesType.Verified,
        0
    )]
    public async Task VerifyContainer_FailsADamagedFileOnce(
        string script,
        SidecarFile.StatesType state,
        bool passes,
        SidecarFile.StatesType expected,
        int runs
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory, state);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        string ffProbe = Tools.FfProbe.GetToolPath();
        FakeTools.WriteScript(ffProbe, $"echo run >> \"$0.runs\"\n{script}\n");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        // A clean container is scanned once, and an unjudged one again
        bool first = await VerifyContainerAsync(processFile);
        if (expected != SidecarFile.StatesType.VerifyFailed)
        {
            _ = await VerifyContainerAsync(processFile);
        }

        _ = first.Should().Be(passes);
        _ = processFile.State.Should().Be(expected);
        _ = FakeTools
            .ReadSidecarState(SidecarFile.GetSidecarName(mediaFile))
            .Should()
            .Be((int)expected);
        string runFile = $"{ffProbe}.runs";
        string[] lines = File.Exists(runFile)
            ? await File.ReadAllLinesAsync(runFile, TestContext.Current.CancellationToken)
            : [];
        _ = lines.Should().HaveCount(runs);
    }

    private static Task<bool> VerifyContainerAsync(ProcessFile processFile) =>
        processFile.VerifyContainerAsync(
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

    // Only a verdict of this run can delete a file
    [Theory]
    [InlineData(SidecarFile.StatesType.None, true)]
    [InlineData(SidecarFile.StatesType.VerifyFailed, false)]
    public async Task VerifyContainer_CarriedVerifyFailed_GivesNoVerdict(
        SidecarFile.StatesType state,
        bool verdict
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = new(FakeTools.CopyUnverifiedSample(_directory, state));
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            "echo '[matroska,webm @ 0x1] [error] File ended prematurely' >&2\n"
        );

        _ = (await VerifyContainerAsync(processFile)).Should().BeFalse();

        _ = processFile.State.Should().Be(SidecarFile.StatesType.VerifyFailed);
        _ = (processFile.InvalidReason != null).Should().Be(verdict);
    }

    // Reading this process memory from its start fails, as a bad disk sector does
    [Fact]
    public async Task VerifyContainer_MediaCannotBeRead_IsToolError()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The unreadable file is in /proc");
        string mediaFile = Path.Combine(_directory, "name.mp4");
        _ = File.CreateSymbolicLink(mediaFile, "/proc/self/mem");
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            "echo '[mov,mp4,m4a,3gp,3g2,mj2 @ 0x1] [error] stream 0, offset 0x150: partial file' >&2\n"
        );
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = new(mediaFile);

        _ = (await VerifyContainerAsync(processFile)).Should().BeFalse();

        _ = processFile.InvalidReason.Should().BeNull();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = ToolErrorScope.Count.Should().Be(1);
    }

    // Both tools reject a file on a failing disk, which says nothing about the media
    [Fact]
    public async Task RemuxByExtension_RejectedMediaCannotBeRead_IsKept()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The unreadable file is in /proc");
        Program.Config.VerifyOptions.DeleteInvalidFiles = true;
        Program.Config.VerifyOptions.RegisterInvalidFiles = false;
        List<string> reMuxExtensions = [.. Program.Config.ProcessOptions.ReMuxExtensions];
        string mediaFile = Path.Combine(_directory, "name.avi");
        _ = File.CreateSymbolicLink(mediaFile, "/proc/self/mem");
        FakeTools.WriteScript(Tools.FfProbe.GetToolPath(), "exit 0\n");
        FakeTools.WriteScript(Tools.MkvMerge.GetToolPath(), "exit 2\n");
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            "[ -e \"$0.ran\" ] && touch \"$0.again\"\ntouch \"$0.ran\"\nexit 1\n"
        );
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = new(mediaFile);
        try
        {
            _ = Program.Config.ProcessOptions.ReMuxExtensions.Add(".avi");
            _ = (
                await processFile.RemuxByExtensionAsync(
                    false,
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                )
            )
                .Should()
                .BeFalse();
        }
        finally
        {
            Program.Config.ProcessOptions.ReMuxExtensions.Clear();
            Program.Config.ProcessOptions.ReMuxExtensions.UnionWith(reMuxExtensions);
        }
        _ = processFile.InvalidReason.Should().BeNull();
        _ = ToolErrorScope.Count.Should().BePositive();
        _ = File.Exists(Tools.FfMpeg.GetToolPath() + ".again").Should().BeFalse();
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.RemuxByExtensionAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.InvalidReason.Should().BeNull();
        _ = File.Exists(mediaFile).Should().BeTrue();
    }

    // FfMpeg would write the shorter file with no error, so it does not run
    [Fact]
    public async Task RemuxByExtension_CutOffBetweenSamples_KeepsTheOriginal()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string mediaFile = Path.Combine(_directory, "name.mp4");
        await File.WriteAllTextAsync(mediaFile, "media", TestContext.Current.CancellationToken);
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            "echo run >> \"$0.runs\"\nfor a; do case $a in *.tmp*) echo short > \"$a\" ;; esac; done\n"
                + "echo 'Warning: Quicktime/MP4 reader: Could not read chunk number 80/144 with size 1433 from position 153633. Aborting.'\nexit 1\n"
        );
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "touch \"$0.ran\"\nexit 1\n");
        List<string> reMuxExtensions = [.. Program.Config.ProcessOptions.ReMuxExtensions];
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = new(mediaFile);
        try
        {
            _ = Program.Config.ProcessOptions.ReMuxExtensions.Add(".mp4");
            _ = (
                await processFile.RemuxByExtensionAsync(
                    false,
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                )
            )
                .Should()
                .BeFalse();
        }
        finally
        {
            Program.Config.ProcessOptions.ReMuxExtensions.Clear();
            Program.Config.ProcessOptions.ReMuxExtensions.UnionWith(reMuxExtensions);
        }

        _ = processFile.InvalidReason.Should().Be("Remux failed");
        string[] runs = await File.ReadAllLinesAsync(
            Tools.MkvMerge.GetToolPath() + ".runs",
            TestContext.Current.CancellationToken
        );
        _ = runs.Should().HaveCount(2);
        _ = File.Exists(Tools.FfMpeg.GetToolPath() + ".ran").Should().BeFalse();
        _ = Directory.EnumerateFiles(_directory, "name.*").Should().Equal(mediaFile);
    }

    // Replaced text does not judge the media, so the file is never deleted for it
    [Fact]
    public async Task RemuxByExtension_TextReplaced_KeepsTheOriginalWithoutAVerdict()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string mediaFile = Path.Combine(_directory, "name.mp4");
        await File.WriteAllTextAsync(mediaFile, "media", TestContext.Current.CancellationToken);
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            "echo run >> \"$0.runs\"\nfor a; do case $a in *.tmp*) echo short > \"$a\" ;; esac; done\n"
                + "echo 'Warning: This text subtitle track contains invalid 8-bit characters.'\nexit 1\n"
        );
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "touch \"$0.ran\"\nexit 1\n");
        List<string> reMuxExtensions = [.. Program.Config.ProcessOptions.ReMuxExtensions];
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = new(mediaFile);
        try
        {
            _ = Program.Config.ProcessOptions.ReMuxExtensions.Add(".mp4");
            _ = (
                await processFile.RemuxByExtensionAsync(
                    false,
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                )
            )
                .Should()
                .BeFalse();
        }
        finally
        {
            Program.Config.ProcessOptions.ReMuxExtensions.Clear();
            Program.Config.ProcessOptions.ReMuxExtensions.UnionWith(reMuxExtensions);
        }

        _ = processFile.InvalidReason.Should().BeNull();
        string[] runs = await File.ReadAllLinesAsync(
            Tools.MkvMerge.GetToolPath() + ".runs",
            TestContext.Current.CancellationToken
        );
        _ = runs.Should().ContainSingle();
        _ = File.Exists(Tools.FfMpeg.GetToolPath() + ".ran").Should().BeFalse();
        _ = Directory.EnumerateFiles(_directory, "name.*").Should().Equal(mediaFile);
    }

    [Fact]
    public async Task VerifySubtitleEncoding_UnreadableContainer_LeavesItToTheRemux()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string mediaFile = Path.Combine(_directory, "name.avi");
        await File.WriteAllTextAsync(mediaFile, "media", TestContext.Current.CancellationToken);
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            "echo 'name.avi: Invalid data found when processing input' >&2; exit 1\n"
        );
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await new ProcessFile(mediaFile).VerifySubtitleEncodingAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = ToolErrorScope.Count.Should().Be(0);
    }

    // A refused remux says nothing about the media, so the file is kept
    [Theory]
    [InlineData("[h264 @ 0x1] [error] error while decoding MB 0 0, bytestream 1")]
    [InlineData(
        "[null @ 0x1] [error] Application provided invalid, non monotonically increasing dts to muxer in stream 0: 1 >= 1"
    )]
    public async Task VerifyAndRepair_RefusedRemux_DoesNotJudgeTheMedia(string error)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory, SidecarFile.StatesType.None);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        FakeTools.WriteScript(Tools.FfProbe.GetToolPath(), "echo '{\"packets\":[]}'\n", true);
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), $"echo '{error}' >&2\nexit 0\n");
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            "echo run >> \"$0.runs\"\necho 'Warning: This text subtitle track contains invalid 8-bit characters.'\nexit 1\n"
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
        _ = (
            await processFile.HandleFailedFileAsync(
                "VerifyAndRepair",
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = processFile.InvalidReason.Should().BeNull();
        _ = processFile.State.Should().NotHaveFlag(SidecarFile.StatesType.RepairFailed);
        _ = processFile.State.Should().HaveFlag(SidecarFile.StatesType.ProcessFailed);
        string[] runs = await File.ReadAllLinesAsync(
            Tools.MkvMerge.GetToolPath() + ".runs",
            TestContext.Current.CancellationToken
        );
        _ = runs.Should().ContainSingle();
    }

    // A read error that clears fails a tool once
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task GetMediaProps_ToolFailsOnce_GivesNoVerdict(
        bool useSidecarFiles,
        bool outdatedSidecar
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.ProcessOptions.UseSidecarFiles = useSidecarFiles;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        if (outdatedSidecar)
        {
            await File.AppendAllTextAsync(
                mediaFile,
                "changed",
                TestContext.Current.CancellationToken
            );
        }
        else
        {
            File.Delete(SidecarFile.GetSidecarName(mediaFile));
        }
        FakeTools.WriteSampleToolData(_directory);
        FakeTools.WriteScript(
            Tools.MediaInfo.GetToolPath(),
            $"[ -e \"$0.ran\" ] || {{ touch \"$0.ran\"; exit 1; }}\ncat \"{Path.Combine(_directory, "MediaInfoData.json")}\"\n"
        );
        ProcessFile processFile = new(mediaFile);

        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = processFile.InvalidReason.Should().BeNull();
        _ = ToolErrorScope.Count.Should().Be(0);
        _ = processFile.MediaInfoProps.Video.Should().NotBeEmpty();
        _ = File.Exists(SidecarFile.GetSidecarName(mediaFile)).Should().Be(useSidecarFiles);
    }

    // A step that fails without a verdict saves no state for a file that does not read
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HandleFailedFile_NoVerdict_MarksOnlyAFileThatReads(bool reads)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The unreadable file is in /proc");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        // Only a failed in-place edit keeps an unreadable file from reading as replaced media
        processFile.MkvMergeProps.Video[0].Title = "title";
        processFile.MkvMergeProps.Video[0].HasTags = true;
        FakeTools.WriteScript(
            Tools.MkvPropEdit.GetToolPath(),
            (reads ? "" : $"ln -sf /proc/self/mem \"{mediaFile}\"\n") + "exit 2\n"
        );
        _ = (
            await processFile.RemoveTagsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken,
                ignoreConfig: true
            )
        )
            .Should()
            .BeFalse();

        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.RemoveTagsAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        SidecarFile.StatesType expected = reads
            ? SidecarFile.StatesType.ProcessFailed
            : SidecarFile.StatesType.None;
        _ = processFile.State.Should().Be(expected);
        _ = (ToolErrorScope.Count > 0).Should().Be(!reads);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void GetMediaIdentity_HashReadFails_IsToolError()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess,
            "A privileged process or Windows reads a locked file"
        );
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        SidecarFile sidecarFile = new(mediaFile);
        _ = sidecarFile.GetMediaIdentity().Hash.Should().NotBeEmpty();
        _ = ToolErrorScope.Count.Should().Be(0);

        File.SetUnixFileMode(mediaFile, UnixFileMode.None);

        _ = sidecarFile.GetMediaIdentity().Hash.Should().BeEmpty();
        _ = ToolErrorScope.Count.Should().Be(1);
    }

    // The edit leaves a file large enough that the read is still running when the test replaces it
    [Fact]
    public async Task HandleFailedFile_ReplacedDuringTheRead_SavesNoFailure()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The fake edit makes a sparse file");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string replacement = Path.Combine(_directory, "replacement");
        File.Copy(mediaFile, replacement);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        processFile.MkvMergeProps.Video[0].Title = "title";
        processFile.MkvMergeProps.Video[0].HasTags = true;
        FakeTools.WriteScript(
            Tools.MkvPropEdit.GetToolPath(),
            $"truncate -s 2G \"{mediaFile}\"\nexit 2\n"
        );
        _ = (
            await processFile.RemoveTagsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken,
                ignoreConfig: true
            )
        )
            .Should()
            .BeFalse();

        Task<bool> handled = processFile.HandleFailedFileAsync(
            MediaTool.OperationName(nameof(ProcessFile.RemoveTagsAsync)),
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );
        _ = handled.IsCompleted.Should().BeFalse();
        File.Move(replacement, mediaFile, true);

        _ = (await handled).Should().BeFalse();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
    }

    // The first remux fails in both tools, and the second decides
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemuxByExtension_Rejected_IsJudgedOnTheSecondTry(bool clears)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        List<string> reMuxExtensions = [.. Program.Config.ProcessOptions.ReMuxExtensions];
        string mediaFile = Path.ChangeExtension(FakeTools.CopyUnverifiedSample(_directory), ".avi");
        File.Move(Path.ChangeExtension(mediaFile, ".mkv"), mediaFile);
        File.Delete(SidecarFile.GetSidecarName(mediaFile));
        FakeTools.WriteSampleToolData(
            _directory,
            $"[ {(clears ? "-e \"$0.ran\"" : "1 = 0")} ] || {{ touch \"$0.ran\"; exit 2; }}\n"
        );
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "echo run >> \"$0.runs\"\nexit 1\n");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = new(mediaFile);
        bool remuxed;
        try
        {
            _ = Program.Config.ProcessOptions.ReMuxExtensions.Add(".avi");
            remuxed = await processFile.RemuxByExtensionAsync(
                false,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            );
        }
        finally
        {
            Program.Config.ProcessOptions.ReMuxExtensions.Clear();
            Program.Config.ProcessOptions.ReMuxExtensions.UnionWith(reMuxExtensions);
        }

        _ = remuxed.Should().Be(clears);
        _ = processFile.InvalidReason.Should().Be(clears ? null : "Remux failed");
        string[] runs = await File.ReadAllLinesAsync(
            Tools.FfMpeg.GetToolPath() + ".runs",
            TestContext.Current.CancellationToken
        );
        _ = runs.Should().HaveCount(clears ? 1 : 2);
        _ = File.Exists(mediaFile).Should().Be(!clears);
    }

    // The last repair tool leaves a file that does not read, as a disk that fails during the repair does
    [Theory]
    [InlineData("exit 183", 2)]
    [InlineData("echo \"non monotonically increasing dts to muxer\" >&2; exit 0", 1)]
    public async Task VerifyAndRepair_MediaCannotBeReadAfterRepair_SavesNoFailure(
        string verify,
        int verifyRuns
    )
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The unreadable file is in /proc");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        FakeTools.WriteScript(Tools.FfProbe.GetToolPath(), "echo {}\nexit 1\n");
        FakeTools.WriteScript(Tools.MkvMerge.GetToolPath(), "exit 2\n");
        FakeTools.WriteScript(
            Tools.HandBrake.GetToolPath(),
            $"ln -sf /proc/self/mem \"{mediaFile}\"\ntouch \"$0.ran\"\nexit 1\n"
        );
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            FakeTools.EveryTrackDamaged
                + $$"""
                step=$(($(cat "$0.step" 2>/dev/null || echo 0) + 1))
                echo $step > "$0.step"
                [ $step -le {{verifyRuns}} ] && { {{verify}}; }
                exit 1

                """
        );

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = File.Exists(Tools.HandBrake.GetToolPath() + ".ran").Should().BeTrue();
        _ = processFile.InvalidReason.Should().BeNull();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = FakeTools
            .ReadSidecarState(SidecarFile.GetSidecarName(mediaFile))
            .Should()
            .Be((int)SidecarFile.StatesType.None);
        _ = ToolErrorScope.Count.Should().Be(1);
    }

    // A seek index that cannot be read says nothing about the media, and one that does not parse does
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepairMatroskaStructure_ParseError_IsJudgedOnlyWhenTheFileReads(bool reads)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The unreadable file is in /proc");
        Program.Config.VerifyOptions.AutoRepair = !reads;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        FakeTools.WriteScript(Tools.MkvMerge.GetToolPath(), "touch \"$0.ran\"\nexit 2\n");
        File.Delete(mediaFile);
        if (reads)
        {
            await File.WriteAllBytesAsync(
                mediaFile,
                new byte[64],
                TestContext.Current.CancellationToken
            );
        }
        else
        {
            _ = File.CreateSymbolicLink(mediaFile, "/proc/self/mem");
        }
        _ = MatroskaStructure
            .GetSeekIndexIssue(mediaFile)
            .Should()
            .Be(MatroskaStructure.SeekIndexIssue.ParseError);

        _ = (
            await processFile.RepairMatroskaStructureAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.InvalidReason.Should().Be(reads ? "Verify failed" : null);
        _ = File.Exists(Tools.MkvMerge.GetToolPath() + ".ran").Should().BeFalse();
    }

    // A remux can drop the end of a file that is cut off and exit clean
    [Fact]
    public async Task ProcessFile_DamagedContainer_IsNotRemuxed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        bool reMux = Program.Config.ProcessOptions.ReMux;
        Program.Config.ProcessOptions.ReMux = true;
        Program.Config.VerifyOptions.DeleteInvalidFiles = false;
        try
        {
            string mediaFile = CreateFile("name.mp4");
            string mkvMerge = Tools.MkvMerge.GetToolPath();
            FakeTools.WriteScript(mkvMerge, "echo run > \"$0.run\"\n");
            FakeTools.WriteScript(
                Tools.FfProbe.GetToolPath(),
                "echo '[mov,mp4,m4a,3gp,3g2,mj2 @ 0x1] [error] stream 0, offset 0x150: partial file' >&2\n"
            );

            ProcessFileResult fileResult = await Process.ProcessFileAsync(
                mediaFile,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            );

            _ = fileResult.Result.Should().BeFalse();
            _ = fileResult.State.Should().HaveFlag(SidecarFile.StatesType.VerifyFailed);
            _ = File.Exists($"{mkvMerge}.run").Should().BeFalse();
            _ = Directory.GetFiles(_directory, "name.*").Should().Equal(mediaFile);
        }
        finally
        {
            Program.Config.ProcessOptions.ReMux = reMux;
        }
    }

    // The verify reads the old file while another program replaces it
    [Fact]
    public async Task VerifyAndRepair_MediaReplacedDuringVerify_IsNotSavedAsVerified()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        string sidecarFile = SidecarFile.GetSidecarName(mediaFile);
        byte[] sidecar = await File.ReadAllBytesAsync(
            sidecarFile,
            TestContext.Current.CancellationToken
        );
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            $"echo replaced > \"{mediaFile}.new\"; mv \"{mediaFile}.new\" \"{mediaFile}\"\n"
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
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        // The next run finds the old sidecar out of sync, and starts over on the new file
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.FileModified);
        _ = (await File.ReadAllBytesAsync(sidecarFile, TestContext.Current.CancellationToken))
            .Should()
            .Equal(sidecar);
    }

    // A failed in-place edit changes the file, and an unsaved failure would repeat the edit on every run
    [Fact]
    public async Task HandleFailedFile_EditFailedAndChangedMedia_SavesProcessFailed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        (string mediaFile, ProcessFile processFile) = await OpenSampleAsync();
        processFile.MkvMergeProps.Attachments = 1;
        FakeTools.WriteSampleToolData(_directory);
        FakeTools.WriteScript(
            Tools.MkvPropEdit.GetToolPath(),
            $"echo edit >> \"{mediaFile}\"\nexit 2\n"
        );
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await processFile.RemoveAttachmentsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        await HandleFailedFileAsync(processFile);

        _ = ToolErrorScope.Count.Should().Be(0);
        _ = FakeTools
            .ReadSidecarState(SidecarFile.GetSidecarName(mediaFile))
            .Should()
            .Be((int)SidecarFile.StatesType.ProcessFailed);

        ProcessFile nextRun = new(mediaFile);
        _ = (
            await nextRun.GetMediaPropsAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = nextRun.State.Should().Be(SidecarFile.StatesType.ProcessFailed);
    }

    // No check read the new file, so the failure says nothing about it
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HandleFailedFile_MediaReplaced_KeepsSidecar(bool exists)
    {
        (string mediaFile, ProcessFile processFile) = await OpenSampleAsync();
        string sidecarFile = SidecarFile.GetSidecarName(mediaFile);
        byte[] sidecar = await File.ReadAllBytesAsync(
            sidecarFile,
            TestContext.Current.CancellationToken
        );
        File.Delete(mediaFile);
        if (exists)
        {
            _ = CreateFile("name.mkv");
        }
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(() =>
            HandleFailedFileAsync(processFile)
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith("Keeping failed file : Media changed : ");
        _ = File.Exists(mediaFile).Should().Be(exists);
        _ = (await File.ReadAllBytesAsync(sidecarFile, TestContext.Current.CancellationToken))
            .Should()
            .Equal(sidecar);
    }

    // The edit names tracks of the old file
    [Fact]
    public async Task RemoveAttachments_MediaReplaced_DoesNotEdit()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        (string mediaFile, ProcessFile processFile) = await OpenSampleAsync();
        processFile.MkvMergeProps.Attachments = 1;
        string mkvPropEdit = Tools.MkvPropEdit.GetToolPath();
        FakeTools.WriteScript(mkvPropEdit, "echo run > \"$0.run\"\n");
        await File.AppendAllTextAsync(mediaFile, "replaced", TestContext.Current.CancellationToken);
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await processFile.RemoveAttachmentsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        await HandleFailedFileAsync(processFile);

        _ = File.Exists(mkvPropEdit + ".run").Should().BeFalse();
        _ = FakeTools
            .ReadSidecarState(SidecarFile.GetSidecarName(mediaFile))
            .Should()
            .Be((int)SidecarFile.StatesType.None);
    }

    // A clean remux of the old file must not overwrite the new one, or start a re-encode of it
    [Fact]
    public async Task VerifyAndRepair_MediaReplacedDuringRepair_KeepsNewFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        (string mediaFile, ProcessFile processFile) = await OpenSampleAsync();
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            $"for a; do case $a in *.tmp*) echo remux > \"$a\" ;; esac; done\necho replaced > \"{mediaFile}\"\n"
        );
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(
            ffMpeg,
            FakeTools.RepeatFailedVerify()
                + """
                step=$(($(cat "$0.step" 2>/dev/null || echo 0) + 1))
                echo $step > "$0.step"
                [ $step -eq 1 ] && exit 183
                exit 0

                """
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
        await HandleFailedFileAsync(processFile);

        _ = (await File.ReadAllTextAsync(mediaFile, TestContext.Current.CancellationToken))
            .Should()
            .Be("replaced\n");
        _ = (await File.ReadAllTextAsync(ffMpeg + ".step", TestContext.Current.CancellationToken))
            .Trim()
            .Should()
            .Be("2");
        _ = Directory.GetFiles(_directory, "*.tmp*").Should().BeEmpty();
        _ = processFile.Modified.Should().BeFalse();
    }

    private async Task<(string MediaFile, ProcessFile ProcessFile)> OpenSampleAsync()
    {
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        return (mediaFile, processFile);
    }

    private static async Task HandleFailedFileAsync(ProcessFile processFile) =>
        _ = (
            await processFile.HandleFailedFileAsync(
                "Edit",
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

    // A failed state an earlier run saved says nothing about a file that replaced the media
    [Fact]
    public async Task DeInterlace_FailedMediaReplacedDuringScan_IsNotSaved()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string mediaFile = FakeTools.CopyUnverifiedSample(
            _directory,
            SidecarFile.StatesType.ProcessFailed
        );
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        string sidecarFile = SidecarFile.GetSidecarName(mediaFile);
        byte[] sidecar = await File.ReadAllBytesAsync(
            sidecarFile,
            TestContext.Current.CancellationToken
        );
        FakeTools.WriteSampleToolData(_directory);
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            $$"""
            echo replaced >> "{{mediaFile}}"
            echo '[Parsed_idet_0 @ 0] Repeated Fields: Neither: 1000 Top: 0 Bottom: 0' >&2
            echo '[Parsed_idet_0 @ 0] Single frame detection: TFF: 0 BFF: 0 Progressive: 1000 Undetermined: 0' >&2
            echo '[Parsed_idet_0 @ 0] Multi frame detection: TFF: 0 BFF: 0 Progressive: 1000 Undetermined: 0' >&2

            """
        );
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await processFile.DeInterlaceAsync(
                false,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = ToolErrorScope.Count.Should().Be(1);
        _ = (await File.ReadAllBytesAsync(sidecarFile, TestContext.Current.CancellationToken))
            .Should()
            .Equal(sidecar);
    }

    [Fact]
    public async Task VerifyAndRepair_SidecarWriteFails_RecordsToolError()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake FfMpeg is a shell script");
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "exit 0\n");
        string sidecarFile = SidecarFile.GetSidecarName(mediaFile);
        File.Delete(sidecarFile);
        _ = Directory.CreateDirectory(sidecarFile);
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = ToolErrorScope.Count.Should().Be(1);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(128, false)]
    [InlineData(129, true)]
    [InlineData(137, true)]
    [InlineData(143, true)]
    [InlineData(153, true)]
    [InlineData(159, true)]
    [InlineData(160, false)]
    [InlineData(166, false)]
    [InlineData(183, false)]
    [InlineData(244, false)]
    [InlineData(255, true)]
    public void EndedBySignal_FfMpeg_MatchesSignalExitCodes(int exitCode, bool isSignal)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Signal exit codes are not read on Windows");
        _ = Tools.FfMpeg.EndedBySignal(exitCode).Should().Be(isSignal);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(128, false)]
    [InlineData(129, true)]
    [InlineData(137, true)]
    [InlineData(159, true)]
    [InlineData(160, false)]
    [InlineData(255, false)]
    public void EndedBySignal_OtherTool_MatchesSignalExitCodes(int exitCode, bool isSignal)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Signal exit codes are not read on Windows");
        _ = Tools.MkvMerge.EndedBySignal(exitCode).Should().Be(isSignal);
    }

    [Theory]
    [InlineData("kill -9 $$", true, SidecarFile.StatesType.None, false)]
    [InlineData("kill -9 $$", false, SidecarFile.StatesType.None, false)]
    [InlineData(
        "exit 183",
        true,
        SidecarFile.StatesType.VerifyFailed | SidecarFile.StatesType.RepairFailed,
        true
    )]
    [InlineData("exit 183", false, SidecarFile.StatesType.VerifyFailed, true)]
    public async Task VerifyAndRepair_VerifyFails_SetsStateAndDeletesOnlyWithoutSignalAsync(
        string firstVerify,
        bool autoRepair,
        SidecarFile.StatesType state,
        bool deleted
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.VerifyOptions.AutoRepair = autoRepair;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string sidecarFile = Path.ChangeExtension(mediaFile, ".PlexCleaner");
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        FakeTools.WriteScript(Tools.MkvMerge.GetToolPath(), "exit 2\n", true);
        FakeTools.WriteScript(Tools.HandBrake.GetToolPath(), "exit 1\n", true);
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(
            ffMpeg,
            FakeTools.EveryTrackDamaged
                + $$"""
                step=$(($(cat "$0.step" 2>/dev/null || echo 0) + 1))
                echo $step > "$0.step"
                [ $step -eq 1 ] && {{firstVerify}}
                exit 1

                """,
            true
        );

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = ToolErrorScope.SignalCount.Should().Be(deleted ? 0 : 1);
        _ = ToolErrorScope.Count.Should().Be(0);
        _ = processFile.State.Should().Be(state);
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .Be(deleted);
        _ = (await File.ReadAllTextAsync(ffMpeg + ".step", TestContext.Current.CancellationToken))
            .Trim()
            .Should()
            .Be(
                (1 + (deleted ? 1 : 0) + (autoRepair ? 1 : 0)).ToString(
                    CultureInfo.InvariantCulture
                )
            );

        _ = processFile.Modified.Should().BeFalse();
        _ = File.Exists(mediaFile).Should().Be(!deleted);
        _ = File.Exists(sidecarFile).Should().Be(!deleted);
    }

    [Theory]
    [InlineData("kill -9 $$\n", "exit 1", "exit 1\n")]
    [InlineData("exit 2\n", "kill -9 $$", "exit 1\n")]
    [InlineData("exit 2\n", "exit 255", "exit 1\n")]
    [InlineData("exit 2\n", "exit 1", "kill -9 $$\n")]
    public async Task VerifyAndRepair_RepairSignalExit_KeepsStateAndFiles(
        string mkvMerge,
        string reEncode,
        string handBrake
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string sidecarFile = Path.ChangeExtension(mediaFile, ".PlexCleaner");
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        FakeTools.WriteScript(Tools.MkvMerge.GetToolPath(), mkvMerge, true);
        FakeTools.WriteScript(Tools.HandBrake.GetToolPath(), handBrake, true);
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(
            ffMpeg,
            FakeTools.EveryTrackDamaged
                + FakeTools.RepeatFailedVerify()
                + $$"""
                step=$(($(cat "$0.step" 2>/dev/null || echo 0) + 1))
                echo $step > "$0.step"
                [ $step -eq 1 ] && exit 183
                {{reEncode}}

                """,
            true
        );

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = ToolErrorScope.Count.Should().Be(1);
        _ = ToolErrorScope.SignalCount.Should().Be(0);
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = (await File.ReadAllTextAsync(ffMpeg + ".step", TestContext.Current.CancellationToken))
            .Trim()
            .Should()
            .Be("2");

        _ = processFile.Modified.Should().BeFalse();
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }

    [Fact]
    public async Task VerifyAndRepair_TrackDecodeSignalExit_StillReEncodesAndKeepsState()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = new(FakeTools.CopyUnverifiedSample(_directory));
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        FakeTools.WriteScript(Tools.MkvMerge.GetToolPath(), "exit 2\n");
        FakeTools.WriteScript(Tools.HandBrake.GetToolPath(), "exit 1\n");
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(
            ffMpeg,
            "echo >> \"$0.step\"\ncase \"$*\" in *\"-map 0:\"[0-9]*) kill -9 $$ ;; esac\nexit 183\n"
        );

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = ToolErrorScope.SignalCount.Should().Be(2);
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = processFile.Modified.Should().BeFalse();
        // The two verify runs, the decode of each track, and the full re-encode
        _ = (await File.ReadAllLinesAsync(ffMpeg + ".step", TestContext.Current.CancellationToken))
            .Should()
            .HaveCount(5);
    }

    // A read error can clear before the second run
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifyAndRepair_FailureThatClears_PassesWithoutARepair(bool subtitle)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateFailingVerifyAsync(
            subtitle,
            "[ -e \"$0.ran\" ] && exit 0\ntouch \"$0.ran\"\n"
        );

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = processFile.State.Should().Be(SidecarFile.StatesType.Verified);
        _ = processFile.InvalidReason.Should().BeNull();
        _ = processFile.Modified.Should().BeFalse();
        _ = ToolErrorScope.Count.Should().Be(0);
        _ = File.Exists(Tools.MkvMerge.GetToolPath() + ".ran").Should().BeFalse();
    }

    // Reading this process memory from its start fails, as a bad disk sector does
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifyAndRepair_MediaCannotBeRead_KeepsStateWithoutARepair(bool subtitle)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The unreadable file is in /proc");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateFailingVerifyAsync(subtitle, "");
        string mediaFile = Path.Combine(_directory, "name.mkv");
        File.Delete(mediaFile);
        _ = File.CreateSymbolicLink(mediaFile, "/proc/self/mem");

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = processFile.InvalidReason.Should().BeNull();
        _ = ToolErrorScope.Count.Should().Be(1);
        _ = File.Exists(Tools.MkvMerge.GetToolPath() + ".ran").Should().BeFalse();
    }

    private async Task<ProcessFile> CreateFailingVerifyAsync(bool subtitle, string guard)
    {
        ProcessFile processFile = new(FakeTools.CopyUnverifiedSample(_directory));
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        if (subtitle)
        {
            processFile.FfProbeProps.Subtitle.Add(new SubtitleProps(processFile.FfProbeProps));
        }
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            guard + "echo '[pgssub @ 0x1] Unknown subtitle segment type 0x78, length 9' >&2\n"
        );
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            subtitle ? "exit 0\n" : guard + "exit 183\n"
        );
        FakeTools.WriteScript(Tools.MkvMerge.GetToolPath(), "touch \"$0.ran\"\n");
        return processFile;
    }

    [Theory]
    [InlineData(
        "echo '[pgssub @ 0x1] Unknown subtitle segment type 0x78, length 9' >&2",
        true,
        SidecarFile.StatesType.VerifyFailed,
        true
    )]
    [InlineData(
        "echo '[pgssub @ 0x1] Unknown subtitle segment type 0x78, length 9' >&2; exit 1",
        true,
        SidecarFile.StatesType.VerifyFailed,
        true
    )]
    [InlineData("exit 1", true, SidecarFile.StatesType.None, false)]
    [InlineData("kill -9 $$", true, SidecarFile.StatesType.None, false)]
    [InlineData("exit 0", false, SidecarFile.StatesType.None, false)]
    public async Task VerifyAndRepair_SubtitleVerifyFails_FailsWithoutARepair(
        string ffProbe,
        bool executable,
        SidecarFile.StatesType state,
        bool deleted
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        processFile.FfProbeProps.Subtitle.Add(new SubtitleProps(processFile.FfProbeProps));
        FakeTools.WriteScript(Tools.FfProbe.GetToolPath(), ffProbe + "\n", executable);
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(ffMpeg, "touch \"$0.ran\"\n");
        string mkvMerge = Tools.MkvMerge.GetToolPath();
        FakeTools.WriteScript(mkvMerge, "touch \"$0.ran\"\n");

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.State.Should().Be(state);
        _ = ToolErrorScope.SignalCount.Should().Be(ffProbe is "kill -9 $$" ? 1 : 0);
        _ = ToolErrorScope.Count.Should().Be(ffProbe is "exit 0" or "exit 1" ? 1 : 0);
        _ = File.Exists(ffMpeg + ".ran").Should().BeFalse();
        _ = File.Exists(mkvMerge + ".ran").Should().BeFalse();
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .Be(deleted);
    }

    [Fact]
    public async Task VerifyAndRepair_TimestampReVerifySignalExit_KeepsStateAndFiles()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string sidecarFile = Path.ChangeExtension(mediaFile, ".PlexCleaner");
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        FakeTools.WriteScript(Tools.FfProbe.GetToolPath(), "echo {}\nexit 1\n", true);
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            "for a; do out=$a; done\n: > \"$out\"\n",
            true
        );
        FakeTools.WriteScript(Tools.HandBrake.GetToolPath(), "exit 1\n", true);
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(
            ffMpeg,
            """
            step=$(($(cat "$0.step" 2>/dev/null || echo 0) + 1))
            echo $step > "$0.step"
            case $step in
            1) echo "non monotonically increasing dts to muxer" >&2 && exit 0 ;;
            2) kill -9 $$ ;;
            esac
            exit 1

            """,
            true
        );

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = ToolErrorScope.SignalCount.Should().Be(1);
        _ = ToolErrorScope.Count.Should().Be(0);
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.Modified.Should().BeFalse();
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }

    [Fact]
    public async Task VerifyAndRepair_PacketAnalysisSignalExit_KeepsStateAndFiles()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string sidecarFile = Path.ChangeExtension(mediaFile, ".PlexCleaner");
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        FakeTools.WriteScript(Tools.FfProbe.GetToolPath(), "kill -9 $$\n", true);
        FakeTools.WriteScript(Tools.MkvMerge.GetToolPath(), "exit 2\n", true);
        FakeTools.WriteScript(Tools.HandBrake.GetToolPath(), "exit 1\n", true);
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            """
            step=$(($(cat "$0.step" 2>/dev/null || echo 0) + 1))
            echo $step > "$0.step"
            [ $step -gt 1 ] && exit 1
            echo "non monotonically increasing dts to muxer" >&2
            exit 0

            """,
            true
        );

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = ToolErrorScope.Count.Should().BeGreaterThan(0);
        _ = ToolErrorScope.SignalCount.Should().Be(0);
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.Modified.Should().BeFalse();
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }

    [Fact]
    public async Task VerifyAndRepair_PostDecodeTimestampRepairFails_MarksProcessFailedAndSkipsNextRun()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string sidecarFile = Path.ChangeExtension(mediaFile, ".PlexCleaner");
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        FakeTools.WriteScript(Tools.FfProbe.GetToolPath(), "echo '{\"packets\":[]}'\n", true);
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            "for a; do out=$a; done\n: > \"$out\"\n",
            true
        );
        FakeTools.WriteScript(Tools.HandBrake.GetToolPath(), "exit 1\n", true);
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(
            ffMpeg,
            """
            step=$(($(cat "$0.step" 2>/dev/null || echo 0) + 1))
            echo $step > "$0.step"
            echo "non monotonically increasing dts to muxer" >&2
            exit 0

            """,
            true
        );

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = ToolErrorScope.Count.Should().Be(0);
        _ = ToolErrorScope.SignalCount.Should().Be(0);
        _ = processFile
            .State.Should()
            .Be(
                SidecarFile.StatesType.VerifyFailed
                    | SidecarFile.StatesType.RepairFailed
                    | SidecarFile.StatesType.PostDecodeTimestamps
            );
        bool deleted = true;
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            deleted = await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        );
        _ = deleted.Should().BeFalse();
        _ = processFile.InvalidReason.Should().BeNull();
        _ = LogCapture
            .Messages(events, LogEventLevel.Warning)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith("Keeping failed file, marking as ProcessFailed : VerifyAndRepair : ");
        _ = (await File.ReadAllTextAsync(ffMpeg + ".step", TestContext.Current.CancellationToken))
            .Trim()
            .Should()
            .Be("2");

        ProcessFile nextRun = new(mediaFile);
        _ = (
            await nextRun.GetMediaPropsAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = nextRun.State.Should().HaveFlag(SidecarFile.StatesType.ProcessFailed);
        _ = (
            await nextRun.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.GetMediaPropsAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = (await File.ReadAllTextAsync(ffMpeg + ".step", TestContext.Current.CancellationToken))
            .Trim()
            .Should()
            .Be("2");

        _ = processFile.Modified.Should().BeFalse();
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }

    [Fact]
    public async Task RepairTimestamps_CleanVerify_ClearsPostDecode()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(
            _directory,
            SidecarFile.StatesType.VerifyFailed
                | SidecarFile.StatesType.RepairFailed
                | SidecarFile.StatesType.PostDecodeTimestamps
        );
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "exit 0\n", true);

        _ = (
            await processFile.RepairTimestampsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.Verified);

        ProcessFile nextRun = new(mediaFile);
        _ = (
            await nextRun.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = nextRun.State.Should().Be(SidecarFile.StatesType.Verified);
    }

    [Theory]
    [InlineData(true, SidecarFile.StatesType.Verified)]
    [InlineData(false, SidecarFile.StatesType.PostDecodeTimestamps)]
    public async Task VerifyAndRepair_VerifyPasses_ClearsPostDecodeOnlyWhenVerifyRuns(
        bool verify,
        SidecarFile.StatesType state
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.ProcessOptions.Verify = verify;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(
            _directory,
            SidecarFile.StatesType.PostDecodeTimestamps
        );
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "exit 0\n", true);

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.State.Should().Be(state);
        _ = processFile.Modified.Should().BeFalse();
    }

    [Fact]
    public async Task VerifyAndRepair_VerifyFails_RegisterWinsOverDelete()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.VerifyOptions.AutoRepair = false;
        Program.Config.VerifyOptions.RegisterInvalidFiles = true;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "exit 183\n", true);

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        bool deleted = true;
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            deleted = await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        );

        _ = deleted.Should().BeFalse();
        _ = processFile.InvalidReason.Should().Be("Verify failed");
        _ = processFile.State.Should().Be(SidecarFile.StatesType.VerifyFailed);
        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith("Registering invalid file : Verify failed, VerifyAndRepair : ");
        _ = File.Exists(mediaFile).Should().BeTrue();
    }

    [Fact]
    public async Task HandleFailedFile_ToolErrorAfterVerdict_ClearsInvalidReason()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.VerifyOptions.AutoRepair = false;
        Program.Config.VerifyOptions.RegisterInvalidFiles = true;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "exit 183\n", true);

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = processFile.InvalidReason.Should().Be("Verify failed");
        ToolErrorScope.Record();
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.InvalidReason.Should().BeNull();
        _ = processFile.State.Should().NotHaveFlag(SidecarFile.StatesType.ProcessFailed);
        _ = File.Exists(mediaFile).Should().BeTrue();
    }

    [Fact]
    public async Task HandleFailedFile_MediaToolsRejectTwice_KeepsFileWithoutProbingAgain()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.VerifyOptions.DeleteInvalidFiles = false;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = Path.Combine(_directory, "name.mkv");
        await File.WriteAllTextAsync(mediaFile, "", TestContext.Current.CancellationToken);
        string mediaInfo = Tools.MediaInfo.GetToolPath();
        FakeTools.WriteScript(
            mediaInfo,
            "echo $(($(cat \"$0.runs\" 2>/dev/null || echo 0) + 1)) > \"$0.runs\"\nexit 1\n"
        );

        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = processFile.InvalidReason.Should().Be("Media tools rejected the file");
        bool deleted = true;
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            deleted = await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.GetMediaPropsAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        );

        _ = deleted.Should().BeFalse();
        _ = LogCapture.Messages(events, LogEventLevel.Error).Should().BeEmpty();
        _ = (
            await File.ReadAllTextAsync(mediaInfo + ".runs", TestContext.Current.CancellationToken)
        )
            .Trim()
            .Should()
            .Be("2");
        _ = File.Exists(mediaFile).Should().BeTrue();
    }

    [Fact]
    public async Task RepairTimestamps_Clean_ClearsProcessFailed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(
            _directory,
            SidecarFile.StatesType.VerifyFailed
                | SidecarFile.StatesType.RepairFailed
                | SidecarFile.StatesType.ProcessFailed
        );
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "exit 0\n", true);

        _ = (
            await processFile.RepairTimestampsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = processFile.State.Should().Be(SidecarFile.StatesType.Verified);
        _ = (
            await new ProcessFile(mediaFile).GetMediaPropsAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
    }

    [Fact]
    public async Task VerifyAndRepair_CarriedVerifyFailed_KeepsFileAndMarksProcessFailed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(
            _directory,
            SidecarFile.StatesType.VerifyFailed
        );
        string sidecarFile = Path.ChangeExtension(mediaFile, ".PlexCleaner");
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(ffMpeg, "touch \"$0.ran\"\nexit 1\n");

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = processFile.InvalidReason.Should().BeNull();
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        SidecarFile.StatesType expected =
            SidecarFile.StatesType.VerifyFailed | SidecarFile.StatesType.ProcessFailed;
        _ = processFile.State.Should().Be(expected);
        _ = FakeTools.ReadSidecarState(sidecarFile).Should().Be((int)expected);
        _ = File.Exists(ffMpeg + ".ran").Should().BeFalse();
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = (
            await new ProcessFile(mediaFile).GetMediaPropsAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = (
            await new ProcessFile(mediaFile).GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
    }

    [Fact]
    public async Task VerifyAndRepair_VerifyOff_LeavesVerifyFailedAndRunsNoTool()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.ProcessOptions.Verify = false;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(
            _directory,
            SidecarFile.StatesType.VerifyFailed
        );
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(ffMpeg, "touch \"$0.ran\"\nexit 1\n");

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.VerifyFailed);
        _ = File.Exists(ffMpeg + ".ran").Should().BeFalse();
        _ = processFile.Modified.Should().BeFalse();

        ProcessFile nextRun = new(mediaFile);
        _ = (
            await nextRun.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = nextRun.State.Should().Be(SidecarFile.StatesType.VerifyFailed);
    }

    [Fact]
    public async Task RepairTimestamps_PacketAnalysisFailsRepairFails_KeepsPostDecodeAndFiles()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(
            _directory,
            SidecarFile.StatesType.VerifyFailed
                | SidecarFile.StatesType.RepairFailed
                | SidecarFile.StatesType.PostDecodeTimestamps
        );
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        FakeTools.WriteScript(Tools.FfProbe.GetToolPath(), "echo {}\nexit 1\n", true);
        _ = (
            await processFile.GetPacketAnalysisAsync(
                false,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeNull();
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            "for a; do out=$a; done\n: > \"$out\"\n",
            true
        );
        FakeTools.WriteScript(Tools.HandBrake.GetToolPath(), "exit 1\n", true);
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(
            ffMpeg,
            FakeTools.EveryTrackDamaged
                + """
                step=$(($(cat "$0.step" 2>/dev/null || echo 0) + 1))
                echo $step > "$0.step"
                [ $step -gt 2 ] && exit 1
                echo "non monotonically increasing dts to muxer" >&2
                exit 0

                """,
            true
        );

        _ = (
            await processFile.RepairTimestampsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = ToolErrorScope.Count.Should().Be(0);
        _ = ToolErrorScope.SignalCount.Should().Be(0);
        _ = processFile
            .State.Should()
            .Be(
                SidecarFile.StatesType.VerifyFailed
                    | SidecarFile.StatesType.RepairFailed
                    | SidecarFile.StatesType.PostDecodeTimestamps
            );
        _ = (await File.ReadAllTextAsync(ffMpeg + ".step", TestContext.Current.CancellationToken))
            .Trim()
            .Should()
            .Be("3");
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.Modified.Should().BeFalse();
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = File.Exists(Path.ChangeExtension(mediaFile, ".PlexCleaner")).Should().BeTrue();
    }

    [Fact]
    public async Task VerifyAndRepair_ToolError_KeepsStateAndFiles()
    {
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string sidecarFile = Path.ChangeExtension(mediaFile, ".PlexCleaner");
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.Modified.Should().BeFalse();
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }

    [Fact]
    public async Task RepairTimestamps_ToolError_KeepsFiles()
    {
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string sidecarFile = Path.ChangeExtension(mediaFile, ".PlexCleaner");
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = (
            await processFile.RepairTimestampsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }

    [Fact]
    public async Task ProcessFile_MediaPropsToolError_KeepsFiles()
    {
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = CreateFile("name.mkv");

        ProcessFileResult fileResult = await Process.ProcessFileAsync(
            mediaFile,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = fileResult.Result.Should().BeFalse();

        _ = fileResult
            .FailedOperation.Should()
            .Be(MediaTool.OperationName(nameof(ProcessFile.GetMediaPropsAsync)));
        _ = File.Exists(mediaFile).Should().BeTrue();
    }

    [Fact]
    public async Task VerifyAndRepair_RepairToolError_KeepsStateAndFiles()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake FfMpeg is a shell script");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        string sidecarFile = Path.ChangeExtension(mediaFile, ".PlexCleaner");
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        // The first verify reads a decode error, then every repair tool fails to launch
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(ffMpeg, "rm -f \"$0\"\nexit 1\n", true);

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = File.Exists(ffMpeg).Should().BeFalse();
        _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        _ = (
            await processFile.HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.Modified.Should().BeFalse();
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }

    [Fact]
    public async Task VerifyAndRepair_RepairAfterToolError_SetsRepaired()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        ProcessFile processFile = new(mediaFile);
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        // The remux tier's MkvMerge fails to launch, then the re-encode tier makes it executable
        string mkvMerge = Tools.MkvMerge.GetToolPath();
        FakeTools.WriteScript(
            mkvMerge,
            FakeTools.SampleIdentifyCase(_directory) + "for a; do out=$a; done\n: > \"$out\"\n",
            false
        );
        FakeTools.WriteScript(Tools.MkvPropEdit.GetToolPath(), "exit 0\n");
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(
            ffMpeg,
            FakeTools.EveryTrackDamaged
                + FakeTools.RepeatFailedVerify()
                + $$"""
                step=$(($(cat "$0.step" 2>/dev/null || echo 0) + 1))
                echo $step > "$0.step"
                for a; do out=$a; done
                case $step in
                1) exit 1 ;;
                2) chmod u+x "{{mkvMerge}}" && : > "$out" ;;
                esac

                """,
            true
        );

        _ = await processFile.VerifyAndRepairAsync(
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );
        _ = (await File.ReadAllTextAsync(ffMpeg + ".step", TestContext.Current.CancellationToken))
            .Trim()
            .Should()
            .Be("3");
        // The remux tier's MkvMerge, then the post-repair refresh's MediaInfo, fail to launch
        _ = ToolErrorScope.Count.Should().Be(2);
        _ = processFile
            .State.Should()
            .HaveFlag(SidecarFile.StatesType.Verified)
            .And.HaveFlag(SidecarFile.StatesType.Repaired);
        _ = processFile.Modified.Should().BeTrue();
    }
}
