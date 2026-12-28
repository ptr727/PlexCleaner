using System.Text.Json.Nodes;
using AwesomeAssertions;
using PlexCleaner;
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

    [Fact]
    public async Task ProcessFile_DamagedTrackThatIsRemoved_DoesNotFail()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Fake tools are shell scripts");
        Program.Config.ProcessOptions.RemoveUnwantedLanguageTracks = true;
        string mediaFile = CreateMediaFile("rus", "ru", ietfTags: true);

        ProcessFileResult result = await ProcessAsync(mediaFile);

        _ = result.State.Should().NotHaveFlag(SidecarFile.StatesType.VerifyFailed);
        _ = result.Result.Should().BeTrue();
        _ = Calls.Should().ContainSingle().Which.Should().Contain("--no-subtitles");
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
        _ = Calls.Should().ContainSingle().Which.Should().Contain("--sub-charset");
        _ = (await ReadAsync(mediaFile)).Should().Equal(original);
        _ = Directory.GetFiles(_directory, "*.tmp13").Should().BeEmpty();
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

    private static Task<byte[]> ReadAsync(string fileName) =>
        File.ReadAllBytesAsync(fileName, TestContext.Current.CancellationToken);

    private static Task<ProcessFileResult> ProcessAsync(string mediaFile) =>
        Process.ProcessFileAsync(
            mediaFile,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

    private string CreateMediaFile(string language, string ietf, bool ietfTags)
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
                case "$*" in
                *--sub-charset*) touch "{{marker}}" ;;
                *--no-subtitles*) touch "{{marker}}"
                    cp "{{_directory}}/MkvMergeInfoData.json" "{{identify}}"
                    for f in FfProbeInfoData.json MediaInfoData.json; do cp "{{_directory}}/$f.sample" "{{_directory}}/$f"; done ;;
                *) cp "{{tagged}}" "{{identify}}" ;;
                esac
                for a; do case $a in *.tmp*) cp "{{sample}}" "$a" ;; esac; done ;;
            esac

            """
        );
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            $$"""
            case "$*" in
            *-select_streams*) echo check >> "{{ChecksFile}}"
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
            *"-f data"*) if [ -e "{{marker}}" ]; then cat "{{_directory}}/converted.srt"; else cat "{{_directory}}/stored.srt"; fi ;;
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
