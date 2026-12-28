using System.Text.Json.Nodes;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

// Fake tools answer for a sample file that holds one added subtitle track
[Collection("Sequential")]
public sealed class SubtitleEncodingChainTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly ProcessOptions4 _processOptions = Program.Config.ProcessOptions;
    private readonly VerifyOptions2 _verifyOptions = Program.Config.VerifyOptions;
    private readonly MediaToolInfo _ffProbeInfo = Tools.FfProbe.Info;
    private readonly MediaToolInfo _mkvMergeInfo = Tools.MkvMerge.Info;
    private readonly MediaToolInfo _mediaInfoInfo = Tools.MediaInfo.Info;

    private string CallsFile => Path.Combine(_directory, "calls.log");

    private string ChecksFile => Path.Combine(_directory, "checks.log");

    private string ReadsFile => Path.Combine(_directory, "reads.log");

    private string[] Calls => File.Exists(CallsFile) ? File.ReadAllLines(CallsFile) : [];

    public SubtitleEncodingChainTests()
    {
        _ = Directory.CreateDirectory(_directory);
        ConfigFileJsonSchema4 defaults = new();
        defaults.SetDefaults();
        Program.Config.ProcessOptions = defaults.ProcessOptions;
        Program.Config.VerifyOptions = defaults.VerifyOptions;
        Program.Config.ProcessOptions.ReMux = true;
        Program.Config.ProcessOptions.Verify = true;
        Program.Config.ProcessOptions.UseSidecarFiles = true;
        Program.Config.ProcessOptions.SetIetfLanguageTags = true;
        Program.Config.ProcessOptions.SetUnknownLanguage = true;
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = false;
        Program.Config.ProcessOptions.RemoveDuplicateTracks = false;
        Program.Config.ProcessOptions.ReEncode = false;
        Program.Config.ProcessOptions.DeInterlace = false;
        Program.Config.ProcessOptions.RemoveClosedCaptions = false;
        Program.Config.VerifyOptions.AutoRepair = true;
        Program.Config.VerifyOptions.MaximumBitrate = 0;

        // An empty tools folder makes every tool without a fake fail to launch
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
        Program.Config.ProcessOptions = _processOptions;
        Program.Config.VerifyOptions = _verifyOptions;
        Tools.FfProbe.Info = _ffProbeInfo;
        Tools.MkvMerge.Info = _mkvMergeInfo;
        Tools.MediaInfo.Info = _mediaInfoInfo;
        Directory.Delete(_directory, true);
    }

    [Fact]
    public async Task ProcessFile_EnglishTrackNeedingRemux_ConvertsBeforeTheRemux()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: false);

        ProcessFileResult result = await ProcessAsync(mediaFile);

        _ = result.Result.Should().BeTrue();
        _ = result.State.Should().HaveFlag(SidecarFile.StatesType.Verified);
        _ = result.State.Should().HaveFlag(SidecarFile.StatesType.ReMuxed);
        _ = Calls.Should().HaveCount(2);
        _ = Calls[0].Should().Contain("--sub-charset 2:WINDOWS-1252").And.Contain(".tmp13");
        _ = Calls[1].Should().NotContain("--sub-charset");
    }

    [Fact]
    public async Task RemuxByExtension_MisnamedMatroska_ConvertsWithoutASidecar()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = Path.ChangeExtension(CreateMediaFile("eng", "en", true), ".avi");
        File.Move(Path.ChangeExtension(mediaFile, ".mkv"), mediaFile);
        ProcessFile processFile = new(mediaFile);
        bool result = false;

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            result = await processFile.RemuxByExtensionAsync(
                true,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        );

        _ = result.Should().BeTrue();
        _ = Calls.Should().HaveCount(2);
        _ = Calls[0].Should().Contain("--sub-charset 2:WINDOWS-1252").And.Contain(".tmp13");
        _ = Calls[1].Should().NotContain("--sub-charset");
        _ = processFile.State.Should().HaveFlag(SidecarFile.StatesType.ReMuxed);
        _ = processFile.State.Should().NotHaveFlag(SidecarFile.StatesType.FileModified);
        _ = events
            .Should()
            .NotContain(item =>
                item.MessageTemplate.Text.StartsWith(
                    "Sidecar out of sync",
                    StringComparison.Ordinal
                )
            );
        _ = File.Exists(mediaFile).Should().BeFalse();
        _ = File.Exists(Path.ChangeExtension(mediaFile, ".mkv")).Should().BeTrue();
    }

    [Theory]
    [InlineData("rus", "ru", true, true)]
    [InlineData("gre", "el", false, true)]
    [InlineData("eng", "en", false, false)]
    public async Task ProcessFile_TrackNotConvertible_FailsBeforeTheRemux(
        string language,
        string ietf,
        bool ietfTags,
        bool autoRepair
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        Program.Config.VerifyOptions.AutoRepair = autoRepair;
        string mediaFile = CreateMediaFile(language, ietf, ietfTags);
        byte[] original = await ReadAsync(mediaFile);

        ProcessFileResult result = await ProcessAsync(mediaFile);

        _ = result.Result.Should().BeFalse();
        _ = result.State.Should().HaveFlag(SidecarFile.StatesType.VerifyFailed);
        _ = Calls.Should().BeEmpty();
        _ = (await ReadAsync(mediaFile)).Should().Equal(original);

        // A later run does not rewrite the file either
        _ = (await ProcessAsync(mediaFile)).Result.Should().BeFalse();
        _ = Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("rus", "ru", true)]
    [InlineData("rus", "ru", false)]
    [InlineData("fre", "fr", true)]
    public async Task ProcessFile_DamagedTrackThatIsRemoved_IsDroppedByTheCheck(
        string language,
        string ietf,
        bool autoRepair
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = true;
        Program.Config.VerifyOptions.AutoRepair = autoRepair;
        string mediaFile = CreateMediaFile(language, ietf, ietfTags: true);

        bool checkResult = await CheckAsync(mediaFile);

        _ = checkResult.Should().BeTrue();
        _ = Calls.Should().ContainSingle().Which.Should().Contain("--no-subtitles");
        _ = Calls[0].Should().NotContain("--sub-charset");
    }

    [Fact]
    public async Task ProcessFile_DamagedTrackThatIsRemoved_DoesNotFail()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = true;
        string mediaFile = CreateMediaFile("rus", "ru", ietfTags: true);

        ProcessFileResult result = await ProcessAsync(mediaFile);

        _ = result.State.Should().NotHaveFlag(SidecarFile.StatesType.VerifyFailed);
        _ = result.State.Should().HaveFlag(SidecarFile.StatesType.ReMuxed);
        _ = result.Result.Should().BeTrue();
        _ = Calls.Should().ContainSingle().Which.Should().Contain("--no-subtitles");
    }

    [Fact]
    public async Task ProcessFile_DamagedTrackThatIsRemoved_WaitsWithReMuxOff()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = true;
        Program.Config.ProcessOptions.ReMux = false;
        string mediaFile = CreateMediaFile("rus", "ru", ietfTags: true);
        byte[] original = await ReadAsync(mediaFile);

        bool checkResult = await CheckAsync(mediaFile);

        _ = checkResult.Should().BeTrue();
        _ = Calls.Should().BeEmpty();
        _ = (await ReadAsync(mediaFile)).Should().Equal(original);
    }

    [Fact]
    public async Task ProcessFile_ConvertedTrackHoldingReplacements_KeepsTheOriginal()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: true);
        await File.WriteAllTextAsync(
            Path.Combine(_directory, "converted.srt"),
            "\uFFFD",
            TestContext.Current.CancellationToken
        );
        byte[] original = await ReadAsync(mediaFile);

        ProcessFileResult result = await ProcessAsync(mediaFile);

        _ = result.Result.Should().BeFalse();
        _ = result.State.Should().HaveFlag(SidecarFile.StatesType.VerifyFailed);

        // A conversion that fails its check is tried once more
        _ = Calls.Should().HaveCount(2);
        _ = Calls
            .Should()
            .OnlyContain(call => call.Contains("--sub-charset", StringComparison.Ordinal));
        _ = (await ReadAsync(mediaFile)).Should().Equal(original);
        _ = Directory.GetFiles(_directory, "*.tmp13").Should().BeEmpty();
    }

    [Theory]
    [InlineData("Warning: The track is odd.", true)]
    [InlineData(
        "Warning: This text subtitle track contains invalid 8-bit characters outside valid multi-byte UTF-8 sequences.",
        false
    )]
    public async Task ProcessFile_ConversionWithAWarning_RefusesOnlyReplacedText(
        string warning,
        bool converted
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: true);
        await WriteAsync("warning.txt", warning);
        byte[] original = await ReadAsync(mediaFile);

        ProcessFileResult result = await ProcessAsync(mediaFile);

        _ = result.Result.Should().Be(converted);
        _ = result.State.Should().NotHaveFlag(SidecarFile.StatesType.VerifyFailed);
        _ = Calls.Should().ContainSingle();
        _ = result.State.HasFlag(SidecarFile.StatesType.ReMuxed).Should().Be(converted);
        if (!converted)
        {
            _ = (await ReadAsync(mediaFile)).Should().Equal(original);
        }
    }

    private const string DemuxerError = "[in#0/matroska,webm @ 0x1] [error] File ended prematurely";

    [Fact]
    public async Task ProcessFile_ReadReportingOtherTrackDamage_IsClean()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: true);
        await WriteAsync(
            "read.always",
            "[h264 @ 0x1] [error] error while decoding MB 0 12, bytestream 3189\n[in#0 @ 0x1] [error] Duplicate element"
        );

        _ = (await CheckAsync(mediaFile)).Should().BeTrue();

        _ = Calls.Should().ContainSingle().Which.Should().Contain("--sub-charset");
    }

    [Theory]
    [InlineData("once", true, 3)]
    [InlineData("always", false, 2)]
    public async Task ProcessFile_ReadReportingErrors_IsReadAgain(
        string errors,
        bool converted,
        int reads
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: true);
        await WriteAsync("read." + errors, DemuxerError);

        ProcessFileResult result = await ProcessAsync(mediaFile);

        _ = result.Result.Should().Be(converted);
        _ = Calls.Should().HaveCount(converted ? 1 : 0);

        // The converted track is read once more than the stored one
        _ = (await File.ReadAllLinesAsync(ReadsFile, TestContext.Current.CancellationToken))
            .Should()
            .HaveCount(reads);
    }

    [Fact]
    public async Task ReadSubtitle_EndedBySignal_RecordsTheSignal()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "exit 137\n");
        using IDisposable scope = ToolErrorScope.BeginScope();

        _ = (
            await Tools.FfMpeg.ReadSubtitleAsync(
                "name.mkv",
                0,
                "S_TEXT/UTF8",
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeNull();
        _ = ToolErrorScope.SignalCount.Should().Be(1);
    }

    [Fact]
    public async Task ProcessFile_OtherContainerWithoutCodecId_IsChecked()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: true, identify =>
        {
            identify["container"]!["type"] = "MP4/QuickTime";
            JsonNode track = identify["tracks"]![2]!;
            track["codec"] = "Timed Text";
            _ = track["properties"]!.AsObject().Remove("codec_id");
        });
        byte[] original = await ReadAsync(mediaFile);

        ProcessFileResult result = await ProcessAsync(mediaFile);

        _ = result.Result.Should().BeFalse();
        _ = result.State.Should().HaveFlag(SidecarFile.StatesType.VerifyFailed);
        _ = Calls.Should().BeEmpty();
        _ = (await ReadAsync(mediaFile)).Should().Equal(original);
    }

    private static readonly string[] s_duplicateAndUnwanted = ["en", "en", "ru"];

    [Fact]
    public void FindKeptSubtitleTracks_DuplicateTrack_CountsAsKept()
    {
        Program.Config.ProcessOptions.RemoveDuplicateTracks = true;
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = true;
        MediaProps mediaProps = new(MediaTool.ToolType.MkvMerge, "name.mkv");
        foreach (string language in s_duplicateAndUnwanted)
        {
            int index = mediaProps.Subtitle.Count;
            mediaProps.Subtitle.Add(
                new SubtitleProps(mediaProps)
                {
                    Codec = "S_TEXT/UTF8",
                    LanguageIetf = language,
                    Id = index,
                    Number = index + 1,
                }
            );
        }

        _ = ProcessFile
            .FindKeptSubtitleTracks(mediaProps, repairTags: false)
            .Select(item => item.Number)
            .Should()
            .Equal(1, 2);
    }

    [Theory]
    [InlineData("eng", "en", "Converting subtitle tracks")]
    [InlineData("rus", "ru", "Removing damaged subtitle tracks")]
    public async Task ProcessFile_Rewrite_IsLoggedBeforeItRuns(
        string language,
        string ietf,
        string message
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = true;
        string mediaFile = CreateMediaFile(language, ietf, ietfTags: true);

        // A conversion that gives no result never reaches a log line that follows it
        await WriteAsync("write.fails", "");
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            _ = await CheckAsync(mediaFile)
        );

        _ = events.Should().ContainSingle(item => item.MessageTemplate.Text.StartsWith(message));
    }

    [Fact]
    public async Task ProcessFile_RefusalOfAFileThatDoesNotRead_IsNotSaved()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: true);
        await WriteAsync("read.always", DemuxerError);
        await WriteAsync("read.removes", mediaFile);
        using IDisposable scope = ToolErrorScope.BeginScope();
        ProcessFile processFile = new(mediaFile);
        _ = await processFile.GetMediaPropsAsync(
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        bool checkResult = true;
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            checkResult = await processFile.VerifySubtitleEncodingAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        );

        _ = checkResult.Should().BeFalse();
        _ = events
            .Should()
            .NotContain(item => item.MessageTemplate.Text.StartsWith("Verification failed"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifySubtitleEncoding_TrackListsThatDiffer_JudgesNoSingleTrack(
        bool readProps
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: true, identify =>
        {
            JsonNode second = identify["tracks"]![2]!.DeepClone();
            second["id"] = 3;
            second["properties"]!["number"] = 4;
            second["properties"]!["uid"] = 222;
            identify["tracks"]!.AsArray().Add(second);
        });
        await WriteAsync("single.clean", "");
        ProcessFile processFile = new(mediaFile);
        if (readProps)
        {
            _ = await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            );
        }

        bool checkResult = await processFile.VerifySubtitleEncodingAsync(
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = checkResult.Should().BeFalse();
        _ = processFile.State.Should().HaveFlag(SidecarFile.StatesType.VerifyFailed);
        _ = Calls.Should().BeEmpty();
    }

    // No remux follows the verify, so an open that fails says nothing about the subtitles
    [Fact]
    public async Task VerifyAndRepair_SubtitleCheckThatCannotOpen_DoesNotVerify()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: true);
        ProcessFile processFile = new(mediaFile);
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
            "echo 'name.mkv: Invalid data found when processing input' >&2; exit 1\n"
        );
        FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), "exit 0\n");
        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();

        _ = await processFile.VerifyAndRepairAsync(
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = processFile.State.Should().NotHaveFlag(SidecarFile.StatesType.Verified);
        _ = ToolErrorScope.Count.Should().BePositive();
    }

    [Theory]
    [InlineData("rus", "und", false)]
    [InlineData("rus", "en", false)]
    [InlineData("eng", "ru", false)]
    [InlineData("eng", "yue", false)]
    [InlineData("eng", "und", true)]
    [InlineData("eng", "qqq-invalid", true)]
    [InlineData("und", "fr", true)]
    [InlineData("und", "und", true)]
    public async Task VerifySubtitleEncoding_ConvertsOnlyWhereEveryTagIsWestern(
        string language,
        string ietf,
        bool converted
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile(language, ietf, ietfTags: true);

        _ = (await CheckAsync(mediaFile)).Should().Be(converted);

        _ = Calls
            .Count(call => call.Contains("--sub-charset", StringComparison.Ordinal))
            .Should()
            .Be(converted ? 1 : 0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("S_HDMV/PGS")]
    public async Task VerifySubtitleEncoding_NoTextTrack_Passes(string? codec)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: true, identify =>
        {
            JsonArray tracks = identify["tracks"]!.AsArray();
            if (codec == null)
            {
                tracks.RemoveAt(2);
                return;
            }
            tracks[2]!["properties"]!["codec_id"] = codec;
            JsonNode second = tracks[2]!.DeepClone();
            second["id"] = 3;
            second["properties"]!["number"] = 4;
            second["properties"]!["uid"] = 222;
            tracks.Add(second);
        });
        ProcessFile processFile = new(mediaFile);

        // The props are not read, as before a remux by extension, and the two lists differ
        _ = (
            await processFile.VerifySubtitleEncodingAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.State.Should().NotHaveFlag(SidecarFile.StatesType.VerifyFailed);
    }

    [Fact]
    public async Task ProcessFile_CleanTrack_IsCheckedOnce()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        string mediaFile = CreateMediaFile("eng", "en", ietfTags: true);
        await File.WriteAllTextAsync(
            Path.Combine(_directory, "converted.marker"),
            "",
            TestContext.Current.CancellationToken
        );

        ProcessFileResult result = await ProcessAsync(mediaFile);

        _ = result.Result.Should().BeTrue();
        _ = Calls.Should().BeEmpty();
        _ = (await File.ReadAllLinesAsync(ChecksFile, TestContext.Current.CancellationToken))
            .Should()
            .ContainSingle();
    }

    private Task WriteAsync(string name, string text) =>
        File.WriteAllTextAsync(
            Path.Combine(_directory, name),
            text,
            TestContext.Current.CancellationToken
        );

    private static Task<byte[]> ReadAsync(string fileName) =>
        File.ReadAllBytesAsync(fileName, TestContext.Current.CancellationToken);

    private static async Task<bool> CheckAsync(string mediaFile)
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
        return await processFile.VerifySubtitleEncodingAsync(
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );
    }

    private static Task<ProcessFileResult> ProcessAsync(string mediaFile) =>
        Process.ProcessFileAsync(
            mediaFile,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

    private string CreateMediaFile(
        string language,
        string ietf,
        bool ietfTags,
        Action<JsonNode>? change = null
    )
    {
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        File.Delete(Path.ChangeExtension(mediaFile, ".PlexCleaner"));
        FakeTools.WriteSampleToolData(_directory);

        // A remux that removes the subtitle restores the sample data
        foreach (string name in new[] { "FfProbeInfoData.json", "MediaInfoData.json" })
        {
            string source = Path.Combine(_directory, name);
            File.Copy(source, source + ".sample");
        }

        string identify = Path.Combine(_directory, "identify.json");
        string tagged = Path.Combine(_directory, "tagged.json");
        JsonObject properties = new()
        {
            ["codec_id"] = "S_TEXT/UTF8",
            ["language"] = language,
            ["language_ietf"] = ietf,
            ["number"] = 3,
            ["uid"] = 111,
        };
        AddTrack(
            "MkvMergeInfoData.json",
            tagged,
            "tracks",
            new JsonObject
            {
                ["codec"] = "SubRip/SRT",
                ["id"] = 2,
                ["type"] = "subtitles",
                ["properties"] = properties,
            }
        );
        JsonNode untagged = JsonNode.Parse(File.ReadAllText(tagged))!;
        if (!ietfTags)
        {
            _ = untagged["tracks"]![2]!["properties"]!.AsObject().Remove("language_ietf");
        }
        change?.Invoke(untagged);
        File.WriteAllText(identify, untagged.ToJsonString());

        AddTrack(
            "FfProbeInfoData.json",
            Path.Combine(_directory, "FfProbeInfoData.json"),
            "streams",
            new JsonObject
            {
                ["index"] = 2,
                ["codec_name"] = "subrip",
                ["codec_long_name"] = "SubRip subtitle",
                ["codec_type"] = "subtitle",
                ["disposition"] = new JsonObject(),
                ["tags"] = new JsonObject { ["language"] = language },
            }
        );
        string mediaInfo = Path.Combine(_directory, "MediaInfoData.json");
        JsonNode info = JsonNode.Parse(File.ReadAllText(mediaInfo))!;
        info["media"]!["track"]!
            .AsArray()
            .Add(
                (JsonNode)
                    new JsonObject
                    {
                        ["@type"] = "Text",
                        ["StreamOrder"] = "2",
                        ["ID"] = "3",
                        ["UniqueID"] = "111",
                        ["Format"] = "UTF-8",
                        ["CodecID"] = "S_TEXT/UTF8",
                        ["Language"] = ietf,
                    }
            );
        File.WriteAllText(mediaInfo, info.ToJsonString());

        File.WriteAllBytes(Path.Combine(_directory, "stored.srt"), [0xB6, 0x20, 0xB6]);
        File.WriteAllBytes(
            Path.Combine(_directory, "converted.srt"),
            [0xC2, 0xB6, 0x20, 0xC2, 0xB6]
        );

        // The marker stands for the converted file, whose subtitle decodes and reads as UTF-8
        string marker = Path.Combine(_directory, "converted.marker");
        string sample = Path.Combine(
            PlexCleanerFixture.GetSamplesAbsoluteDirectory(),
            "Sidecar.v5.mkv"
        );
        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            $$"""
            case "$*" in
            *--identify*) cat "{{identify}}" ;;
            *) echo "$*" >> "{{CallsFile}}"
                if [ -e "{{_directory}}/write.fails" ]; then exit 2; fi
                case "$*" in
                *--sub-charset*) touch "{{marker}}" ;;
                *--no-subtitles*) touch "{{marker}}"
                    cp "{{_directory}}/MkvMergeInfoData.json" "{{identify}}"
                    for f in FfProbeInfoData.json MediaInfoData.json; do cp "{{_directory}}/$f.sample" "{{_directory}}/$f"; done ;;
                *) cp "{{tagged}}" "{{identify}}" ;;
                esac
                for a; do case $a in *.tmp*) cp "{{sample}}" "$a" ;; esac; done
                case "$*" in
                *--sub-charset*) for a; do case $a in *.tmp*) echo >> "$a" ;; esac; done
                    if [ -e "{{_directory}}/warning.txt" ]; then cat "{{_directory}}/warning.txt"; exit 1; fi ;;
                esac ;;
            esac

            """
        );
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            $$"""
            case "$*" in
            *-select_streams*) echo check >> "{{ChecksFile}}"
                if [ -e "{{_directory}}/single.clean" ]; then case "$*" in *"-select_streams s:"*) exit 0 ;; esac; fi
                [ -e "{{marker}}" ] || echo "[subrip @ 0x1] [error] Invalid UTF-8" >&2 ;;
            *-count_packets*) ;;
            *) cat "{{Path.Combine(_directory, "FfProbeInfoData.json")}}" ;;
            esac

            """
        );
        FakeTools.WriteScript(
            Tools.FfMpeg.GetToolPath(),
            $$"""
            case "$*" in
            *"-f srt"*|*"-f data"*) echo read >> "{{ReadsFile}}"
                if [ -e "{{_directory}}/read.removes" ]; then rm -f "$(cat "{{_directory}}/read.removes")"; fi
                if [ -e "{{_directory}}/read.always" ]; then cat "{{_directory}}/read.always" >&2; fi
                if [ -e "{{_directory}}/read.once" ]; then cat "{{_directory}}/read.once" >&2; rm "{{_directory}}/read.once"; fi
                if [ -e "{{marker}}" ]; then cat "{{_directory}}/converted.srt"; else cat "{{_directory}}/stored.srt"; fi ;;
            esac

            """
        );
        FakeTools.WriteScript(Tools.MkvPropEdit.GetToolPath(), "");
        return mediaFile;
    }

    private void AddTrack(string source, string target, string array, JsonNode track)
    {
        JsonNode data = JsonNode.Parse(File.ReadAllText(Path.Combine(_directory, source)))!;
        data[array]!.AsArray().Add(track);
        File.WriteAllText(target, data.ToJsonString());
    }
}
