using System.Text.Json.Nodes;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class ReplaceOriginalTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly bool _useSidecarFiles = Program.Config.ProcessOptions.UseSidecarFiles;
    private readonly HashSet<string> _reEncodeAudioFormats = Program
        .Config
        .ProcessOptions
        .ReEncodeAudioFormats;
    private readonly HashSet<string> _reMuxExtensions = Program
        .Config
        .ProcessOptions
        .ReMuxExtensions;
    private readonly MediaToolInfo _ffProbeInfo = Tools.FfProbe.Info;
    private readonly MediaToolInfo _mkvMergeInfo = Tools.MkvMerge.Info;
    private readonly MediaToolInfo _mediaInfoInfo = Tools.MediaInfo.Info;
    private readonly bool _autoRepair = Program.Config.VerifyOptions.AutoRepair;

    public ReplaceOriginalTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.ProcessOptions.UseSidecarFiles = true;
        Program.Config.ToolsOptions = new ToolsOptions1
        {
            UseSystem = false,
            RootRelative = false,
            RootPath = _directory,
        };
    }

    public void Dispose()
    {
        Program.Options.TestSnippets = false;
        Program.Config.ToolsOptions = _toolsOptions;
        Tools.FfProbe.Info = _ffProbeInfo;
        Tools.MkvMerge.Info = _mkvMergeInfo;
        Tools.MediaInfo.Info = _mediaInfoInfo;
        Program.Config.ProcessOptions.UseSidecarFiles = _useSidecarFiles;
        Program.Config.ProcessOptions.ReEncodeAudioFormats = _reEncodeAudioFormats;
        Program.Config.ProcessOptions.ReMuxExtensions = _reMuxExtensions;
        Program.Config.VerifyOptions.AutoRepair = _autoRepair;
        Directory.Delete(_directory, true);
    }

    private static JsonNode FirstTrack(JsonNode identify, string type) =>
        identify["tracks"]!.AsArray().First(track => track!["type"]!.GetValue<string>() == type)!;

    private static void SetUndefined(JsonNode identify, string type) =>
        FirstTrack(identify, type)["properties"]!["language"] = "und";

    private static void Drop(JsonNode identify, string type) =>
        _ = identify["tracks"]!.AsArray().Remove(FirstTrack(identify, type));

    // Only the rewrite output answers with the changed tracks, every other identify with the sample
    private void WriteRewriteIdentify(string output, Action<JsonNode> change)
    {
        string json = FakeTools.WriteChangedIdentify(
            _directory,
            "identify-" + output + ".json",
            change
        );
        FakeTools.WriteSampleToolData(
            _directory,
            $"case \"$*\" in *--identify*{output}*) cat \"{json}\"; exit 0 ;; esac\n"
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeInterlace_HandBrakeOutput_RestoresUndefinedVideoRefusesDroppedAudio(
        bool undefinedVideo
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateProcessFileAsync(VerifiedState);
        string mediaFile = processFile.FileInfo.FullName;
        byte[] original = await File.ReadAllBytesAsync(
            mediaFile,
            TestContext.Current.CancellationToken
        );
        VideoProps video = processFile.MkvMergeProps.Video[0];
        string propEditLog = WriteFakeTools("*.tmp8|*.tmp9", 0);
        WriteRewriteIdentify("name.tmp9", identify =>
        {
            if (undefinedVideo)
            {
                SetUndefined(identify, "video");
            }
            else
            {
                Drop(identify, "audio");
            }
        });
        processFile.MkvMergeProps.Audio[0].Flags = TrackProps.FlagsType.Commentary;
        processFile.MkvMergeProps.Audio[0].Title = "Forced";
        processFile.MkvMergeProps.Audio[0].SetFlagsFromTitle();
        processFile.FfProbeProps.Video[0].Interlaced = true;

        _ = (
            await processFile.DeInterlaceAsync(
                false,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .Be(undefinedVideo);

        _ = processFile.Modified.Should().Be(undefinedVideo);
        if (undefinedVideo)
        {
            _ = (await File.ReadAllTextAsync(propEditLog, TestContext.Current.CancellationToken))
                .Should()
                .Contain($" --edit track:@{video.Number} --set language={video.LanguageAny} ")
                .And.EndWith(
                    $"{FlagEdit("name.tmp9")} --edit track:@1 --set flag-default=1 --edit track:@2 --set flag-commentary=1 --set flag-default=0\n"
                );
            _ = (await File.ReadAllTextAsync(mediaFile, TestContext.Current.CancellationToken))
                .Should()
                .StartWith("mkvmerge");
        }
        else
        {
            _ = File.Exists(propEditLog).Should().BeFalse();
            _ = (await File.ReadAllBytesAsync(mediaFile, TestContext.Current.CancellationToken))
                .Should()
                .Equal(original);
            _ = processFile.State.Should().Be(VerifiedState);
        }
        _ = Directory.GetFiles(_directory, "name.tmp*").Should().BeEmpty();
    }

    [Fact]
    public async Task VerifyAndRepair_UndecodableAudio_HandBrakeDropsTrack_KeepsOriginal()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.VerifyOptions.AutoRepair = true;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateProcessFileAsync();
        string mediaFile = processFile.FileInfo.FullName;
        byte[] original = await File.ReadAllBytesAsync(
            mediaFile,
            TestContext.Current.CancellationToken
        );
        string propEditLog = WriteFakeTools("*.tmp8", 0);
        WriteRewriteIdentify("name.tmp12", identify => Drop(identify, "audio"));
        string handBrake = Tools.HandBrake.GetToolPath();
        FakeTools.WriteScript(
            handBrake,
            "for a; do case $a in *.tmp8) echo handbrake > \"$a\" ;; esac; done\necho ran > \"$0.log\"\n"
        );

        // Encrypted audio has no decoder, so only the HandBrake output without it verifies clean
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            "case \"$*\" in *-xerror*name.tmp12*) exit 0 ;; esac\n"
                + "echo '[aist#0:1/none @ 0x0] Decoding requested, but no decoder found for: none' >&2\nexit 234\n"
        );

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = processFile.Modified.Should().BeFalse();
        _ = processFile
            .State.Should()
            .Be(SidecarFile.StatesType.VerifyFailed | SidecarFile.StatesType.RepairFailed);
        _ = File.Exists(handBrake + ".log").Should().BeTrue();
        _ = File.Exists(propEditLog).Should().BeFalse();
        _ = (await File.ReadAllBytesAsync(mediaFile, TestContext.Current.CancellationToken))
            .Should()
            .Equal(original);
        _ = Directory.GetFiles(_directory, "name.tmp*").Should().BeEmpty();
    }

    [Theory]
    [InlineData(2.0, false, "name.tmp15")]
    [InlineData(1.9, false, "name.tmp15 name.tmp12")]
    [InlineData(1.9, true, "name.tmp15")]
    public async Task VerifyAndRepair_DamagedAudio_CopiesVideoUnlessTimingChanged(
        double repairedEnd,
        bool testSnippets,
        string encodes
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.VerifyOptions.AutoRepair = true;
        Program.Options.TestSnippets = testSnippets;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateProcessFileAsync();

        // Only a decode of the video track, or of an encoder output, verifies clean
        string[] log = await RepairDamagedTracksAsync(
            processFile,
            repairedEnd,
            $"""
            *-xerror*"-map 0:{processFile.FfProbeProps.Video[0].Id} "*) ;;
            *-xerror*) echo "[ac3 @ 0x0] expacc 125 is out-of-range" >&2; exit 183 ;;
            """
        );

        _ = string.Join(' ', log.Select(line => line.Split(' ')[0])).Should().Be(encodes);
        _ = log[0].Should().Contain("-c:v:0 copy").And.NotContain("-c:a:0 copy");
        await AssertFlagsRestoredAsync(log[^1].Split(' ')[0]);
    }

    // FfMpeg decodes the start of every track to identify the file, so the clean audio check logs the video damage
    [Theory]
    [InlineData("[h264 @ 0x0] mmco: unref short failure", "name.tmp15")]
    [InlineData("[NULL @ 0x0] Invalid NAL unit size (0 > 8772).", "name.tmp12")]
    public async Task VerifyAndRepair_DamagedVideo_CopiesAudioWhenOnlyVideoDecoderLogs(
        string line,
        string encodes
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.VerifyOptions.AutoRepair = true;
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateProcessFileAsync();
        processFile.FfProbeProps.Video[0].Format = "h264";
        processFile.FfProbeProps.Audio[0].Format = "ac3";

        string[] log = await RepairDamagedTracksAsync(
            processFile,
            2.0,
            $"""
            *-xerror*"-map 0:{processFile.FfProbeProps.Audio[0].Id} "*) echo "{line}" >&2 ;;
            *-xerror*) echo "{line}" >&2; exit 183 ;;
            """
        );

        _ = string.Join(' ', log.Select(line => line.Split(' ')[0])).Should().Be(encodes);
        _ = log[0]
            .Contains("-c:a:0 copy", StringComparison.Ordinal)
            .Should()
            .Be(encodes == "name.tmp15");
        _ = log[0].Should().NotContain("-c:v:0 copy");
        await AssertFlagsRestoredAsync(encodes);
    }

    // The verify cases decide which decodes fail, and the result has one line for each FfMpeg output
    private async Task<string[]> RepairDamagedTracksAsync(
        ProcessFile processFile,
        double repairedEnd,
        string verifyCases
    )
    {
        long audioId = processFile.FfProbeProps.Audio[0].Id;
        FakeTools.WriteSampleToolData(_directory);
        _ = WriteFakeTools("*.tmp4|*.tmp11", 0);
        string packets = FakeTools.WritePackets(
            _directory,
            "packets",
            [("audio", audioId, 0.0, 100), ("audio", audioId, 2.0, 100)]
        );
        string repaired = FakeTools.WritePackets(
            _directory,
            "repaired",
            [("audio", audioId, 0.0, 100), ("audio", audioId, repairedEnd, 100)]
        );
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            $$"""
            case "$*" in
            *-show_packets*.tmp15*) cat "{{repaired}}" ;;
            *-show_packets*) cat "{{packets}}" ;;
            *) cat "{{Path.Combine(_directory, "FfProbeInfoData.json")}}" ;;
            esac

            """
        );
        string ffMpeg = Tools.FfMpeg.GetToolPath();
        FakeTools.WriteScript(
            ffMpeg,
            $$"""
            case "$*" in
            *-xerror*name.tmp1[25]*) ;;
            {{verifyCases}}
            *) for a; do case $a in *.tmp*) echo ffmpeg > "$a"; echo "$(basename "$a") $*" >> "$0.log" ;; esac; done ;;
            esac

            """
        );

        _ = (
            await processFile.VerifyAndRepairAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = processFile
            .State.Should()
            .HaveFlag(SidecarFile.StatesType.Verified | SidecarFile.StatesType.Repaired);
        _ = Directory.GetFiles(_directory, "name.tmp*").Should().BeEmpty();
        return await File.ReadAllLinesAsync(ffMpeg + ".log", TestContext.Current.CancellationToken);
    }

    private string FlagEdit(string output) =>
        $"--normalize-language-ietf extlang {Path.Combine(_directory, output)} --delete-track-statistics-tags";

    // The last edit of the output restores the flags of the sample tracks
    private async Task AssertFlagsRestoredAsync(string output) =>
        _ = (
            await File.ReadAllLinesAsync(
                Tools.MkvPropEdit.GetToolPath() + ".log",
                TestContext.Current.CancellationToken
            )
        )
            .Where(line => line.Contains($"{output} ", StringComparison.Ordinal))
            .Should()
            .HaveCount(2)
            .And.EndWith(
                $"{FlagEdit(output)} --edit track:@1 --set flag-default=1 --edit track:@2 --set flag-default=1"
            );

    private const SidecarFile.StatesType VerifiedState =
        SidecarFile.StatesType.Verified
        | SidecarFile.StatesType.Repaired
        | SidecarFile.StatesType.BitrateExceeded;

    private async Task<ProcessFile> CreateProcessFileAsync(
        SidecarFile.StatesType state = SidecarFile.StatesType.None
    )
    {
        ProcessFile processFile = new(FakeTools.CopyUnverifiedSample(_directory, state));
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

    // Each fake writes its tool name into every argument matching the patterns, MkvPropEdit logs each edit
    private string WriteFakeTools(string tempOutputs, int propEditExit, int mkvMergeExit = 0)
    {
        string write =
            $"for a; do a=${{a#*=}}; case $a in {tempOutputs}) echo $(basename \"$0\") > \"$a\" ;; esac; done\n";
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), write);
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            FakeTools.SampleIdentifyCase(_directory) + write + $"exit {mkvMergeExit}\n"
        );
        FakeTools.WriteScript(Tools.HandBrake.GetToolPath(), write);
        string mkvPropEdit = Tools.MkvPropEdit.GetToolPath();
        FakeTools.WriteScript(mkvPropEdit, $"echo \"$@\" >> \"$0.log\"\nexit {propEditExit}\n");
        return mkvPropEdit + ".log";
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 2, false)]
    [InlineData(2, 0, false)]
    public async Task ConvertToMkv_ReplacesInputOnlyAfterEveryStep(
        int mkvMergeExit,
        int propEditExit,
        bool success
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        ProcessFile processFile = await CreateProcessFileAsync();
        string mediaFile = processFile.FileInfo.FullName;
        byte[] original = await File.ReadAllBytesAsync(
            mediaFile,
            TestContext.Current.CancellationToken
        );
        string propEditLog = WriteFakeTools("*.tmp1|*.tmp4", propEditExit, mkvMergeExit);

        (bool converted, string outputName) = await PlexCleaner.Convert.ConvertToMkvAsync(
            mediaFile,
            new SelectMediaProps(processFile.FfProbeProps, true),
            processFile.MkvMergeProps,
            () => false,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = converted.Should().Be(success);
        _ = outputName.Should().Be(mediaFile);
        if (mkvMergeExit == 0)
        {
            string[] propEditArgs = (
                await File.ReadAllTextAsync(propEditLog, TestContext.Current.CancellationToken)
            ).Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
            _ = propEditArgs.Should().Contain(arg => arg.EndsWith("name.tmp1"));
            List<TrackProps> tracks = processFile
                .MkvMergeProps.GetTrackList()
                .FindAll(track => !Language.IsUndefined(track.LanguageAny));
            _ = tracks.Should().NotBeEmpty();
            _ = propEditArgs
                .Count(arg => arg.StartsWith("language=", StringComparison.Ordinal))
                .Should()
                .Be(tracks.Count);
            string joined = $" {string.Join(' ', propEditArgs)} ";
            foreach (TrackProps track in tracks)
            {
                _ = joined
                    .Should()
                    .Contain($" --edit track:@{track.Number} --set language={track.LanguageAny} ");
            }
        }
        else
        {
            _ = File.Exists(propEditLog).Should().BeFalse();
        }
        if (success)
        {
            _ = (await File.ReadAllTextAsync(mediaFile, TestContext.Current.CancellationToken))
                .Should()
                .StartWith("mkvmerge");
            await AssertFlagsRestoredAsync("name.tmp1");
        }
        else
        {
            _ = (await File.ReadAllBytesAsync(mediaFile, TestContext.Current.CancellationToken))
                .Should()
                .Equal(original);
        }
        _ = Directory.GetFiles(_directory, "name.tmp*").Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, false)]
    public async Task DeInterlace_ReplacesOriginalOnlyAfterLanguageRestore(
        int propEditExit,
        bool success
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateProcessFileAsync(VerifiedState);
        string mediaFile = processFile.FileInfo.FullName;
        byte[] original = await File.ReadAllBytesAsync(
            mediaFile,
            TestContext.Current.CancellationToken
        );
        string propEditLog = WriteFakeTools("*.tmp8|*.tmp9", propEditExit);
        FakeTools.WriteSampleToolData(_directory);
        processFile.FfProbeProps.Video[0].Interlaced = true;

        bool deInterlaced = await processFile.DeInterlaceAsync(
            false,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = deInterlaced.Should().Be(success);
        _ = processFile.Modified.Should().Be(success);
        _ = (await File.ReadAllTextAsync(propEditLog, TestContext.Current.CancellationToken))
            .Should()
            .Contain("name.tmp9");
        if (success)
        {
            SidecarFile.StatesType expected =
                SidecarFile.StatesType.DeInterlaced
                | SidecarFile.StatesType.ReMuxed
                | SidecarFile.StatesType.Repaired;
            _ = (await File.ReadAllTextAsync(mediaFile, TestContext.Current.CancellationToken))
                .Should()
                .StartWith("mkvmerge");
            _ = processFile.State.Should().Be(expected);
            _ = FakeTools
                .ReadSidecarState(SidecarFile.GetSidecarName(processFile.FileInfo))
                .Should()
                .Be((int)expected);
        }
        else
        {
            _ = (await File.ReadAllBytesAsync(mediaFile, TestContext.Current.CancellationToken))
                .Should()
                .Equal(original);
            _ = processFile.State.Should().Be(VerifiedState);
        }
        _ = Directory.GetFiles(_directory, "name.tmp*").Should().BeEmpty();
    }

    [Theory]
    [InlineData("echo '{ \"streams\": [ { \"closed_captions\": 1 } ] }'", "HandBrake drops the")]
    [InlineData("echo '{ \"streams\": [ { \"closed_captions\": 0 } ] }'", null)]
    [InlineData("exit 1", "Unknown if HandBrake drops")]
    [InlineData("kill -9 $$", "Unknown if HandBrake drops")]
    public async Task DeInterlace_ClosedCaptions_WarnsWithoutRecordingScan(
        string captionProbe,
        string? warning
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateProcessFileAsync(VerifiedState);
        _ = WriteFakeTools("*.tmp8|*.tmp9", 0);
        FakeTools.WriteSampleToolData(_directory);
        string props = Path.Combine(_directory, "FfProbeInfoData.json");
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            $"case \"$*\" in\n*closed_captions*) {captionProbe} ;;\n*) cat \"{props}\" ;;\nesac\n"
        );
        processFile.FfProbeProps.Video[0].Interlaced = true;

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            (
                await processFile.DeInterlaceAsync(
                    false,
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                )
            )
                .Should()
                .BeTrue()
        );

        List<LogEvent> captionWarnings =
        [
            .. events.Where(item =>
                item.Level == LogEventLevel.Warning
                && item.MessageTemplate.Text.Contains(
                    "Closed Captions in the video stream",
                    StringComparison.Ordinal
                )
            ),
        ];
        if (warning == null)
        {
            _ = captionWarnings.Should().BeEmpty();
        }
        else
        {
            _ = captionWarnings
                .Should()
                .ContainSingle()
                .Which.MessageTemplate.Text.Should()
                .StartWith(warning);
        }
        _ = processFile.State.Should().NotHaveFlag(SidecarFile.StatesType.ScannedCaptions);
        _ = ToolErrorScope.Count.Should().Be(0);
    }

    [Theory]
    [InlineData(SidecarFile.StatesType.ScannedCaptions)]
    [InlineData(SidecarFile.StatesType.ClearedCaptions)]
    public async Task DeInterlace_CaptionsAlreadyScanned_SkipsScan(SidecarFile.StatesType scanned)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateProcessFileAsync(scanned);
        _ = WriteFakeTools("*.tmp8|*.tmp9", 0);
        FakeTools.WriteSampleToolData(_directory);
        string ffProbe = Tools.FfProbe.GetToolPath();
        string props = Path.Combine(_directory, "FfProbeInfoData.json");
        FakeTools.WriteScript(
            ffProbe,
            $"case \"$*\" in\n*closed_captions*) touch \"$0.ran\" ;;\n*) cat \"{props}\" ;;\nesac\n"
        );
        processFile.FfProbeProps.Video[0].Interlaced = true;

        _ = (
            await processFile.DeInterlaceAsync(
                false,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = File.Exists(ffProbe + ".ran").Should().BeFalse();
    }

    // The packets carry a non-monotonic DTS on the audio stream only, so the lossless tier runs
    private string WriteTimestampProbeData(long audioId, double originalTime)
    {
        string packetsFile = FakeTools.WritePackets(
            _directory,
            "packets",
            [("audio", audioId, 1.0, 100), ("audio", audioId, originalTime, 100)]
        );
        string repairedFile = FakeTools.WritePackets(
            _directory,
            "repaired",
            [("audio", audioId, 1.0, 100), ("audio", audioId, 1.001, 100)]
        );
        string props = Path.Combine(_directory, "FfProbeInfoData.json");
        return $$"""
            case "$*" in
            *-show_packets*.tmp14*) cat "{{repairedFile}}" ;;
            *-show_packets*) cat "{{packetsFile}}" ;;
            *) cat "{{props}}" ;;
            esac

            """;
    }

    [Theory]
    [InlineData(0, 0.99, true)]
    [InlineData(2, 0.99, false)]
    [InlineData(0, 0.5, false)]
    public async Task RepairTimestamps_LosslessRepair_ReplacesOriginalOnlyWhenSyncKeptAndLanguageRestored(
        int propEditExit,
        double originalTime,
        bool success
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateProcessFileAsync();
        string mediaFile = processFile.FileInfo.FullName;
        byte[] original = await File.ReadAllBytesAsync(
            mediaFile,
            TestContext.Current.CancellationToken
        );
        FakeTools.WriteSampleToolData(_directory);
        long audioId = processFile.FfProbeProps.Audio[0].Id;
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            WriteTimestampProbeData(audioId, originalTime)
        );
        // The remux fails when the setts output is missing, so a skipped rewrite cannot pass
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            FakeTools.SampleIdentifyCase(_directory)
                + "for a; do case $a in *.tmp14) [ -f \"${a#=}\" ] || exit 2 ;; esac; done\n"
                + "for a; do case $a in *.tmp4|*.tmp11) echo mkvmerge > \"$a\" ;; esac; done\n"
        );
        FakeTools.WriteScript(Tools.HandBrake.GetToolPath(), "exit 1\n");

        // Only the setts output verifies clean, so a later tier cannot replace the original
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            $$"""
            case "$*" in
            *-copyts*"-bsf:{{audioId}} "*setts*) for a; do case $a in *.tmp14) echo ffmpeg > "$a" ;; esac; done ;;
            *streamhash*) printf '0,video,MD5=00\n1,audio,MD5=11\n' ;;
            *-xerror*name.tmp14*) ;;
            *-xerror*) echo "non monotonically increasing dts to muxer" >&2 ;;
            *) exit 1 ;;
            esac

            """
        );

        // The edit logs the file it edits with its content, which is gone once the move ran
        string mkvPropEdit = Tools.MkvPropEdit.GetToolPath();
        FakeTools.WriteScript(
            mkvPropEdit,
            "for a; do case $a in *.tmp14) echo \"$(basename \"$a\") $(cat \"$a\")\" >> \"$0.log\" ;; esac; done\n"
                + $"exit {propEditExit}\n"
        );

        bool repaired = await processFile.RepairTimestampsAsync(
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = repaired.Should().Be(success);
        _ = processFile.Modified.Should().Be(success);
        _ = ToolErrorScope.Count.Should().Be(0);
        // A shift past the sync tolerance discards the rewrite before the language edit
        string[] edits = File.Exists(mkvPropEdit + ".log")
            ? await File.ReadAllLinesAsync(
                mkvPropEdit + ".log",
                TestContext.Current.CancellationToken
            )
            : [];
        // The flag edit runs only after the language edit succeeds
        _ = edits
            .Should()
            .Equal(
                Enumerable.Repeat(
                    "name.tmp14 mkvmerge",
                    originalTime <= 0.96 ? 0
                        : success ? 2
                        : 1
                )
            );
        SidecarFile.StatesType expected = success
            ? SidecarFile.StatesType.Verified | SidecarFile.StatesType.Repaired
            : SidecarFile.StatesType.VerifyFailed | SidecarFile.StatesType.RepairFailed;
        _ = processFile.State.Should().Be(expected);
        _ = FakeTools
            .ReadSidecarState(SidecarFile.GetSidecarName(processFile.FileInfo))
            .Should()
            .Be((int)expected);
        if (success)
        {
            _ = (await File.ReadAllTextAsync(mediaFile, TestContext.Current.CancellationToken))
                .Should()
                .StartWith("mkvmerge");
        }
        else
        {
            _ = (await File.ReadAllBytesAsync(mediaFile, TestContext.Current.CancellationToken))
                .Should()
                .Equal(original);
        }
        _ = Directory.GetFiles(_directory, "name.tmp*").Should().BeEmpty();
    }

    [Theory]
    [InlineData(VerifiedState)]
    [InlineData(
        SidecarFile.StatesType.VerifyFailed
            | SidecarFile.StatesType.RepairFailed
            | SidecarFile.StatesType.PostDecodeTimestamps
    )]
    public async Task ReEncode_ReplacesOriginal_ClearsVerifyStatesAsync(
        SidecarFile.StatesType state
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateProcessFileAsync(state);
        _ = WriteFakeTools("*.tmp1", 0);
        FakeTools.WriteSampleToolData(_directory);
        Program.Config.ProcessOptions.ReEncodeAudioFormats = new HashSet<string>(
            [processFile.FfProbeProps.Audio[0].Format],
            StringComparer.OrdinalIgnoreCase
        );

        _ = (
            await processFile.ReEncodeAsync(
                false,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        SidecarFile.StatesType expected =
            SidecarFile.StatesType.ReEncoded
            | SidecarFile.StatesType.ReMuxed
            | (state & SidecarFile.StatesType.Repaired);
        _ = processFile.Modified.Should().BeTrue();
        _ = processFile.State.Should().Be(expected);
        _ = FakeTools
            .ReadSidecarState(SidecarFile.GetSidecarName(processFile.FileInfo))
            .Should()
            .Be((int)expected);
    }

    [Theory]
    [InlineData("none", true)]
    [InlineData("number", false)]
    [InlineData("type", false)]
    [InlineData("language", false)]
    [InlineData("dropped", false)]
    [InlineData("undefinedvideo", true)]
    [InlineData("undefinedaudio", false)]
    internal async Task RestoreTagsAndFlags_EditsOnlyWhenTracksMatch(string change, bool success)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        ProcessFile processFile = await CreateProcessFileAsync();
        string propEditLog = WriteFakeTools("*.tmp1", 0);
        if (change.StartsWith("undefined", StringComparison.Ordinal))
        {
            _ = FakeTools.WriteChangedIdentify(_directory, "MkvMergeInfoData.json", identify =>
                SetUndefined(identify, change["undefined".Length..])
            );
        }
        string tempName = Path.ChangeExtension(processFile.FileInfo.FullName, ".tmp1");
        await File.WriteAllTextAsync(tempName, "ffmpeg", TestContext.Current.CancellationToken);
        MediaProps languageProps = processFile.MkvMergeProps;
        VideoProps video = languageProps.Video[0];
        switch (change)
        {
            case "number":
                video.Number += 100;
                break;
            case "type":
                _ = languageProps.Video.Remove(video);
                languageProps.Audio.Add(
                    new AudioProps(languageProps)
                    {
                        Number = video.Number,
                        Language = video.Language,
                    }
                );
                break;
            case "language":
                video.Language = "zxx";
                break;
            case "dropped":
                languageProps.Audio.RemoveAt(0);
                break;
            default:
                break;
        }

        _ = (
            await PlexCleaner.Convert.RestoreTagsAndFlagsAsync(
                tempName,
                languageProps,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .Be(success);

        _ = File.Exists(propEditLog).Should().Be(success);
        if (success)
        {
            _ = (await File.ReadAllTextAsync(propEditLog, TestContext.Current.CancellationToken))
                .Should()
                .Contain("name.tmp1");
        }
        if (change == "undefinedvideo")
        {
            _ = (await File.ReadAllTextAsync(propEditLog, TestContext.Current.CancellationToken))
                .Should()
                .Contain($" --edit track:@{video.Number} --set language={video.LanguageAny} ");
        }
    }

    // FfMpeg marks the first of several audio or subtitle tracks as default when none of the type is
    [Theory]
    [InlineData("Matroska", true)]
    [InlineData("QuickTime/MP4", false)]
    public async Task RestoreTagsAndFlags_KeepsTheFlagsTheSourceStates(
        string container,
        bool statesFlags
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string propEditLog = WriteFakeTools("*.tmp1", 0);
        MediaProps source = new(MediaTool.ToolType.MkvMerge, "name.mkv") { Container = container };
        source.Video.Add(new VideoProps(source) { Number = 1, Language = "eng" });
        source.Audio.AddRange([
            new AudioProps(source) { Number = 2, Language = "eng" },
            new AudioProps(source)
            {
                Number = 3,
                Language = "fre",
                Flags = TrackProps.FlagsType.Original | TrackProps.FlagsType.Commentary,
            },
        ]);
        source.Subtitle.AddRange([
            new SubtitleProps(source) { Number = 4, Language = "eng" },
            new SubtitleProps(source)
            {
                Number = 5,
                Language = "fre",
                Flags = TrackProps.FlagsType.Default | TrackProps.FlagsType.Forced,
            },
            new SubtitleProps(source)
            {
                Number = 6,
                Language = "ger",
                Title = "Forced",
            },
        ]);
        source.GetTrackList().ForEach(item => item.SetFlagsFromTitle());
        _ = source.Subtitle[2].Flags.Should().Be(TrackProps.FlagsType.Forced);
        _ = FakeTools.WriteChangedIdentify(_directory, "MkvMergeInfoData.json", identify =>
            identify["tracks"] = new JsonArray([
                .. source
                    .GetTrackList()
                    .Select(item => new JsonObject
                    {
                        ["type"] = item switch
                        {
                            VideoProps => "video",
                            AudioProps => "audio",
                            _ => "subtitles",
                        },
                        ["properties"] = new JsonObject
                        {
                            ["number"] = item.Number,
                            ["language"] = item.Language,
                        },
                    }),
            ])
        );

        _ = (
            await PlexCleaner.Convert.RestoreTagsAndFlagsAsync(
                Path.Combine(_directory, "name.tmp1"),
                source,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        string languages =
            $"{FlagEdit("name.tmp1")} --edit track:@1 --set language=eng --edit track:@2 --set language=eng --edit track:@3 --set language=fre --edit track:@4 --set language=eng --edit track:@5 --set language=fre --edit track:@6 --set language=ger";
        string flags =
            $"{FlagEdit("name.tmp1")} --edit track:@1 --set flag-default=0 --edit track:@2 --set flag-default=0 --edit track:@3 --set flag-original=1 --set flag-commentary=1 --set flag-default=0 --edit track:@4 --set flag-default=0 --edit track:@5 --set flag-default=1 --set flag-forced=1 --edit track:@6 --set flag-default=0";
        _ = (await File.ReadAllLinesAsync(propEditLog, TestContext.Current.CancellationToken))
            .Should()
            .Equal(statesFlags ? [languages, flags] : [languages]);
    }

    // A rewrite numbers its tracks without a gap, so the source number names another track or none
    [Fact]
    public async Task ConvertToMkv_GapInSourceTrackNumbers_KeepsOriginal()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        ProcessFile processFile = await CreateProcessFileAsync();
        processFile.MkvMergeProps.Audio[0].Number = 3;
        string propEditLog = WriteFakeTools("*.tmp1|*.tmp4", 0);

        await AssertConvertKeepsOriginalAsync(processFile);

        _ = File.Exists(propEditLog).Should().BeFalse();
    }

    [Fact]
    public async Task ConvertToMkv_FlagRestoreFails_KeepsOriginal()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        ProcessFile processFile = await CreateProcessFileAsync();
        string propEditLog = WriteFakeTools("*.tmp1|*.tmp4", 0);
        FakeTools.WriteScript(
            Tools.MkvPropEdit.GetToolPath(),
            "echo \"$@\" >> \"$0.log\"\ncase \"$*\" in *flag-default*) exit 2 ;; esac\n"
        );

        await AssertConvertKeepsOriginalAsync(processFile);

        _ = (await File.ReadAllLinesAsync(propEditLog, TestContext.Current.CancellationToken))
            .Should()
            .HaveCount(2);
    }

    private async Task AssertConvertKeepsOriginalAsync(ProcessFile processFile)
    {
        string mediaFile = processFile.FileInfo.FullName;
        byte[] original = await File.ReadAllBytesAsync(
            mediaFile,
            TestContext.Current.CancellationToken
        );

        (bool converted, _) = await PlexCleaner.Convert.ConvertToMkvAsync(
            mediaFile,
            new SelectMediaProps(processFile.FfProbeProps, true),
            processFile.MkvMergeProps,
            () => false,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = converted.Should().BeFalse();
        _ = (await File.ReadAllBytesAsync(mediaFile, TestContext.Current.CancellationToken))
            .Should()
            .Equal(original);
        _ = Directory.GetFiles(_directory, "name.tmp*").Should().BeEmpty();
    }

    [Fact]
    public void GetHandBrakeTrackOrder_NumbersCopiesByType_LeavesOriginal()
    {
        MediaProps original = new(MediaTool.ToolType.MkvMerge, "name.mkv")
        {
            Container = "Matroska",
        };
        original.Video.Add(new VideoProps(original) { Number = 1, Language = "eng" });
        original.Subtitle.Add(
            new SubtitleProps(original)
            {
                Number = 2,
                Language = "fre",
                LanguageIetf = "fr-CA",
            }
        );
        original.Audio.Add(
            new AudioProps(original)
            {
                Number = 3,
                Language = "ger",
                LanguageIetf = "de-CH",
            }
        );

        MediaProps ordered = PlexCleaner.Convert.GetHandBrakeTrackOrder(original);

        _ = ordered
            .GetTrackList()
            .Select(item => (item.Type, item.Number, item.LanguageAny))
            .Should()
            .Equal(
                (TrackProps.TrackType.Video, 1L, "eng"),
                (TrackProps.TrackType.Audio, 2L, "de-CH"),
                (TrackProps.TrackType.Subtitle, 3L, "fr-CA")
            );
        _ = ordered.IsContainerMkv().Should().BeTrue();
        _ = original.GetTrackList().Select(item => item.Number).Should().Equal(1L, 3L, 2L);
    }

    [Theory]
    [InlineData("exit 2\n")]
    [InlineData("echo '{'\n")]
    public async Task RestoreTagsAndFlags_IdentifyFails_ReturnsFalse(string mkvMerge)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        ProcessFile processFile = await CreateProcessFileAsync();
        string propEditLog = WriteFakeTools("*.tmp1", 0);
        FakeTools.WriteScript(Tools.MkvMerge.GetToolPath(), mkvMerge);
        string tempName = Path.ChangeExtension(processFile.FileInfo.FullName, ".tmp1");
        await File.WriteAllTextAsync(tempName, "ffmpeg", TestContext.Current.CancellationToken);

        _ = (
            await PlexCleaner.Convert.RestoreTagsAndFlagsAsync(
                tempName,
                processFile.MkvMergeProps,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = File.Exists(propEditLog).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, false)]
    public async Task RemoveClosedCaptions_ReplacesOriginalOnlyAfterLanguageRestore(
        int propEditExit,
        bool success
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        ProcessFile processFile = await CreateProcessFileAsync();
        string mediaFile = processFile.FileInfo.FullName;
        byte[] original = await File.ReadAllBytesAsync(
            mediaFile,
            TestContext.Current.CancellationToken
        );
        string propEditLog = WriteFakeTools("*.tmp10", propEditExit);
        FakeTools.WriteSampleToolData(_directory);
        processFile.FfProbeProps.Video[0].ClosedCaptions = true;
        processFile.FfProbeProps.Video[0].Format = "h264";

        bool removed = await processFile.RemoveClosedCaptionsAsync(
            false,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = removed.Should().Be(success);
        _ = processFile.Modified.Should().Be(success);
        _ = (await File.ReadAllTextAsync(propEditLog, TestContext.Current.CancellationToken))
            .Should()
            .Contain("name.tmp10");
        if (success)
        {
            _ = (await File.ReadAllTextAsync(mediaFile, TestContext.Current.CancellationToken))
                .Should()
                .StartWith("mkvmerge");
            _ = processFile.State.Should().HaveFlag(SidecarFile.StatesType.ClearedCaptions);
            await AssertFlagsRestoredAsync("name.tmp10");
        }
        else
        {
            _ = (await File.ReadAllBytesAsync(mediaFile, TestContext.Current.CancellationToken))
                .Should()
                .Equal(original);
            _ = processFile.State.Should().Be(SidecarFile.StatesType.None);
        }
        _ = Directory.GetFiles(_directory, "name.tmp*").Should().BeEmpty();
    }

    [Theory]
    [InlineData("Matroska", 0, true)]
    [InlineData("AVI", 0, false)]
    [InlineData("Matroska", 2, false)]
    public async Task RemuxByExtension_FfMpegFallback_RestoresLanguageAndFlagsOnlyForMatroska(
        string container,
        int identifyExit,
        bool restored
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        string mkvFile = FakeTools.CopyUnverifiedSample(_directory);
        File.Delete(Path.ChangeExtension(mkvFile, ".PlexCleaner"));
        string aviFile = Path.ChangeExtension(mkvFile, ".avi");
        File.Move(mkvFile, aviFile);
        Program.Config.ProcessOptions.ReMuxExtensions = new HashSet<string>(
            [".avi"],
            StringComparer.OrdinalIgnoreCase
        );
        string propEditLog = WriteFakeTools("*.tmp2|*.tmp4", 0);
        FakeTools.WriteSampleToolData(_directory);

        // The input identifies as the given container, the FfMpeg output as the sample Matroska tracks
        // Only the input's audio track carries en-GB and no default flag, so the restored values show which list was read
        string identify = FakeTools.SampleIdentifyCase(_directory);
        string inputJson = FakeTools.WriteChangedIdentify(
            _directory,
            "InputInfoData.json",
            inputInfo =>
            {
                inputInfo["container"]!["type"] = container;
                FirstTrack(inputInfo, "audio")["properties"]!["language_ietf"] = "en-GB";
                FirstTrack(inputInfo, "audio")["properties"]!["default_track"] = false;
            }
        );

        // MkvMerge fails to remux the input, then remuxes the FfMpeg output
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            $"case \"$*\" in *--identify*name.avi*) cat \"{inputJson}\"; exit {identifyExit} ;; esac\n"
                + identify
                + "case \"$*\" in *.tmp4*) ;; *) exit 2 ;; esac\n"
                + "for a; do case $a in *.tmp4) echo mkvmerge > \"$a\" ;; esac; done\n"
        );

        ProcessFile processFile = new(aviFile);
        _ = (
            await processFile.RemuxByExtensionAsync(
                false,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = processFile.Modified.Should().BeTrue();
        _ = processFile.FileInfo.FullName.Should().Be(mkvFile);
        _ = (await File.ReadAllTextAsync(mkvFile, TestContext.Current.CancellationToken))
            .Should()
            .StartWith("mkvmerge");
        _ = File.Exists(aviFile).Should().BeFalse();
        _ = File.Exists(propEditLog).Should().Be(restored);
        if (restored)
        {
            string propEditArgs = await File.ReadAllTextAsync(
                propEditLog,
                TestContext.Current.CancellationToken
            );
            _ = propEditArgs.Should().Contain("name.tmp2");
            long number = FirstTrack(
                JsonNode.Parse(
                    await File.ReadAllTextAsync(inputJson, TestContext.Current.CancellationToken)
                )!,
                "audio"
            )["properties"]!["number"]!.GetValue<long>();
            _ = propEditArgs
                .Should()
                .Contain($" --edit track:@{number} --set language=en-GB\n")
                .And.EndWith(
                    $"{FlagEdit("name.tmp2")} --edit track:@1 --set flag-default=1 --edit track:@{number} --set flag-default=0\n"
                );
        }
        _ = Directory.GetFiles(_directory, "name.tmp*").Should().BeEmpty();
    }

    [Theory]
    [InlineData("Matroska", true)]
    [InlineData("AVI", false)]
    public async Task ReMuxToMkv_FfMpegFallback_RestoresLanguageAndFlagsOnlyForMatroska(
        string container,
        bool restored
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        ProcessFile processFile = await CreateProcessFileAsync();
        string mediaFile = processFile.FileInfo.FullName;
        string propEditLog = WriteFakeTools("*.tmp2|*.tmp4", 0);
        processFile.MkvMergeProps.Container = container;
        processFile.MkvMergeProps.Audio[0].Flags = TrackProps.FlagsType.None;

        // MkvMerge fails to remux the input, then remuxes the FfMpeg output
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            FakeTools.SampleIdentifyCase(_directory)
                + "case \"$*\" in *.tmp4*) ;; *) exit 2 ;; esac\n"
                + "for a; do case $a in *.tmp4) echo mkvmerge > \"$a\" ;; esac; done\n"
        );

        (bool remuxed, string outputName) = await PlexCleaner.Convert.ReMuxToMkvAsync(
            mediaFile,
            processFile.MkvMergeProps,
            () => false,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );
        _ = remuxed.Should().BeTrue();

        _ = outputName.Should().Be(mediaFile);
        _ = (await File.ReadAllTextAsync(mediaFile, TestContext.Current.CancellationToken))
            .Should()
            .StartWith("mkvmerge");
        _ = File.Exists(propEditLog).Should().Be(restored);
        if (restored)
        {
            _ = (await File.ReadAllTextAsync(propEditLog, TestContext.Current.CancellationToken))
                .Should()
                .EndWith(
                    $"{FlagEdit("name.tmp2")} --edit track:@1 --set flag-default=1 --edit track:@2 --set flag-default=0\n"
                );
        }
        _ = Directory.GetFiles(_directory, "name.tmp*").Should().BeEmpty();
    }
}
