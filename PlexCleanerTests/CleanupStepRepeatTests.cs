using System.Text.Json.Nodes;
using AwesomeAssertions;
using PlexCleaner;
using ptr727.Utilities;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class CleanupStepRepeatTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly bool _reMux = Program.Config.ProcessOptions.ReMux;
    private readonly bool _setTrackFlags = Program.Config.ProcessOptions.SetTrackFlags;
    private readonly bool _setIetfLanguageTags = Program.Config.ProcessOptions.SetIetfLanguageTags;
    private readonly bool _useSidecarFiles = Program.Config.ProcessOptions.UseSidecarFiles;
    private readonly bool _deInterlace = Program.Config.ProcessOptions.DeInterlace;
    private readonly bool _reEncode = Program.Config.ProcessOptions.ReEncode;
    private readonly bool _removeClosedCaptions = Program
        .Config
        .ProcessOptions
        .RemoveClosedCaptions;
    private readonly bool _verify = Program.Config.ProcessOptions.Verify;
    private readonly bool _autoRepair = Program.Config.VerifyOptions.AutoRepair;
    private readonly MediaToolInfo _ffProbeInfo = Tools.FfProbe.Info;
    private readonly MediaToolInfo _mkvMergeInfo = Tools.MkvMerge.Info;
    private readonly MediaToolInfo _mediaInfoInfo = Tools.MediaInfo.Info;

    public CleanupStepRepeatTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.ProcessOptions.ReMux = true;
        Program.Config.ProcessOptions.SetTrackFlags = true;
        Program.Config.ProcessOptions.SetIetfLanguageTags = true;
        Program.Config.ProcessOptions.UseSidecarFiles = true;
        Program.Config.VerifyOptions.AutoRepair = true;
        Program.Config.ProcessOptions.DeInterlace = false;
        Program.Config.ProcessOptions.ReEncode = false;
        Program.Config.ProcessOptions.RemoveClosedCaptions = false;
        Program.Config.ProcessOptions.Verify = false;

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
        Tools.FfProbe.Info = _ffProbeInfo;
        Tools.MkvMerge.Info = _mkvMergeInfo;
        Tools.MediaInfo.Info = _mediaInfoInfo;
        Program.Config.ProcessOptions.ReMux = _reMux;
        Program.Config.ProcessOptions.SetTrackFlags = _setTrackFlags;
        Program.Config.ProcessOptions.SetIetfLanguageTags = _setIetfLanguageTags;
        Program.Config.ProcessOptions.UseSidecarFiles = _useSidecarFiles;
        Program.Config.VerifyOptions.AutoRepair = _autoRepair;
        Program.Config.ProcessOptions.DeInterlace = _deInterlace;
        Program.Config.ProcessOptions.ReEncode = _reEncode;
        Program.Config.ProcessOptions.RemoveClosedCaptions = _removeClosedCaptions;
        Program.Config.ProcessOptions.Verify = _verify;
        Directory.Delete(_directory, true);
    }

    private string CallsFile => Path.Combine(_directory, "calls.txt");

    private string[] Calls => File.Exists(CallsFile) ? File.ReadAllLines(CallsFile) : [];

    // The sidecar and the tools report the same edited media, and every edit is logged
    private Task<ProcessFile> CreateProcessFileAsync(
        SidecarFile.StatesType state,
        Action<JsonNode>? mkvMerge = null,
        Action<JsonNode>? mediaInfo = null,
        string mkvPropEditBody = "",
        string mkvMergeRemuxBody = ""
    ) =>
        LoadAsync(
            PrepareProcessFile(state, mkvMerge, mediaInfo, mkvPropEditBody, mkvMergeRemuxBody)
        );

    private string PrepareProcessFile(
        SidecarFile.StatesType state,
        Action<JsonNode>? mkvMerge,
        Action<JsonNode>? mediaInfo,
        string mkvPropEditBody,
        string mkvMergeRemuxBody
    )
    {
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory, state);
        FakeTools.WriteSampleToolData(_directory);
        string sidecarPath = Path.Combine(_directory, "name.PlexCleaner");
        JsonNode sidecar = JsonNode.Parse(File.ReadAllText(sidecarPath))!;
        foreach (
            (string key, Action<JsonNode>? edit) in new (string, Action<JsonNode>?)[]
            {
                ("MkvMergeInfoData", mkvMerge),
                ("MediaInfoData", mediaInfo),
            }
        )
        {
            string dataFile = Path.Combine(_directory, key + ".json");
            File.Copy(dataFile, Path.Combine(_directory, key + ".orig.json"));
            JsonNode data = JsonNode.Parse(File.ReadAllText(dataFile))!;
            edit?.Invoke(data);
            File.WriteAllText(dataFile, data.ToJsonString());
            sidecar[key] = StringCompression.Compress(data.ToJsonString());
        }
        File.WriteAllText(sidecarPath, sidecar.ToJsonString());

        FakeTools.WriteScript(
            Tools.MkvMerge.GetToolPath(),
            $$"""
            case "$*" in
            *--identify*) cat "{{Path.Combine(_directory, "MkvMergeInfoData.json")}}" ;;
            *) echo mkvmerge >> "{{CallsFile}}"
                for a; do case $a in *.tmp*) echo mkvmerge > "$a" ;; esac; done
                {{mkvMergeRemuxBody}} ;;
            esac

            """
        );
        FakeTools.WriteScript(
            Tools.MkvPropEdit.GetToolPath(),
            $"echo mkvpropedit >> \"{CallsFile}\"\n{mkvPropEditBody}\n"
        );

        return mediaFile;
    }

    private static async Task<ProcessFile> LoadAsync(string mediaFile)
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

    // MediaInfo reports an image track that MkvMerge does not list
    private static void AddMediaInfoCoverArt(JsonNode mediaInfo)
    {
        JsonArray tracks = mediaInfo["media"]!["track"]!.AsArray();
        JsonNode coverArt = tracks.First(item => (string?)item!["@type"] == "Video")!.DeepClone();
        coverArt["Format"] = "JPEG";
        coverArt["CodecID"] = "V_MJPEG";
        coverArt["ID"] = "3";
        coverArt["StreamOrder"] = "2";
        tracks.Add(coverArt);
    }

    private static JsonNode TrackNode(JsonNode mkvMerge, string type) =>
        mkvMerge["tracks"]!.AsArray().First(item => (string?)item!["type"] == type)!;

    private static void SetCoverArt(
        JsonNode track,
        string codec = "Motion JPEG",
        string codecId = "V_MJPEG"
    )
    {
        track["codec"] = codec;
        track["properties"]!["codec_id"] = codecId;
    }

    // The sample holds video track 0 and audio track 1
    private static JsonNode AddTrack(JsonNode mkvMerge, string type)
    {
        JsonNode track = TrackNode(mkvMerge, type).DeepClone();
        track["id"] = 2;
        track["properties"]!["number"] = 3;
        track["properties"]!["uid"] = 3;
        mkvMerge["tracks"]!.AsArray().Add(track);
        return track;
    }

    private static void AddVobSub(JsonNode mkvMerge)
    {
        JsonNode track = AddTrack(mkvMerge, "audio");
        track["type"] = "subtitles";
        track["codec"] = "VobSub";
        track["properties"]!["codec_id"] = "S_VOBSUB";
    }

    private static JsonObject AddMediaInfoVobSub(JsonNode mediaInfo)
    {
        JsonArray tracks = mediaInfo["media"]!["track"]!.AsArray();
        JsonObject track = tracks
            .First(item => (string?)item!["@type"] == "Audio")!
            .DeepClone()
            .AsObject();
        track["@type"] = "Text";
        track["Format"] = "VobSub";
        track["CodecID"] = "S_VOBSUB";
        track["ID"] = "3";
        track["StreamOrder"] = "2";
        tracks.Add(track);
        return track;
    }

    private static JsonNode TrackProperties(JsonNode mkvMerge, string type) =>
        TrackNode(mkvMerge, type)["properties"]!;

    // A lone track with the Default flag is reported as redundant
    private static void ClearDefaultFlags(JsonNode mkvMerge)
    {
        foreach (JsonNode? track in mkvMerge["tracks"]!.AsArray())
        {
            track!["properties"]!["default_track"] = false;
        }
    }

    private static JsonNode AudioProperties(JsonNode mkvMerge) =>
        TrackProperties(mkvMerge, "audio");

    // The tool data takes the flag only when MkvPropEdit sets it on the sample audio track
    private string SetsCommentaryFlag(string flagged) =>
        $"t=; for a; do case $a in track:@*) t=${{a#track:@}} ;; flag-commentary=1) [ \"$t\" = 2 ] && cp \"{flagged}\" \"{_directory}/MkvMergeInfoData.json\" ;; esac; done";

    // A remux gives every track a UID of its own, as MkvMerge does
    [Theory]
    [InlineData("shared", true)]
    [InlineData("shared", false)]
    [InlineData("missing", true)]
    [InlineData("unique", true)]
    public async Task RemuxDuplicateTrackUids_RemuxesOnlyTracksThatShareAUid(
        string uids,
        bool reMux
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.ProcessOptions.ReMux = reMux;
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data =>
            {
                foreach (JsonNode? track in data["tracks"]!.AsArray())
                {
                    JsonObject properties = track!["properties"]!.AsObject();
                    if (uids == "shared")
                    {
                        properties["uid"] = 1234;
                    }
                    else if (uids == "missing")
                    {
                        _ = properties.Remove("uid");
                    }
                }
            },
            mkvMergeRemuxBody: $"cp \"{_directory}/MkvMergeInfoData.orig.json\" \"{_directory}/MkvMergeInfoData.json\""
        );
        bool remuxed = reMux && uids != "unique";

        // The second call finds nothing left to repair
        for (int i = 0; i < 2; i++)
        {
            _ = (
                await processFile.RemuxDuplicateTrackUidsAsync(
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                )
            )
                .Should()
                .Be(reMux);
        }
        _ = Calls.Should().Equal(remuxed ? ["mkvmerge"] : []);
        _ = processFile.ChangeCount.Should().Be(remuxed ? 1 : 0);
        _ = processFile.State.HasFlag(SidecarFile.StatesType.ReMuxed).Should().Be(remuxed);
    }

    [Fact]
    public async Task RemoveCoverArt_MediaInfoCoverArtRemains_RemuxesOnceAcrossRuns()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mediaInfo: AddMediaInfoCoverArt
        );

        _ = (
            await processFile.RemoveCoverArtAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.Modified.Should().BeTrue();
        _ = Calls.Should().Equal("mkvmerge");
        _ = processFile.State.Should().HaveFlag(SidecarFile.StatesType.RemovedCoverArt);

        // The cleanup re-run in the same run does not remux again
        int changesBefore = processFile.ChangeCount;
        _ = (
            await processFile.RemoveCoverArtAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.ChangeCount.Should().Be(changesBefore);

        // A later run does not remux again either, and needs no ReMux option for that
        Program.Config.ProcessOptions.ReMux = false;
        ProcessFile nextRun = await LoadAsync(processFile.FileInfo.FullName);
        _ = (
            await nextRun.RemoveCoverArtAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = nextRun.Modified.Should().BeFalse();
        _ = Calls.Should().Equal("mkvmerge");
    }

    [Fact]
    public async Task RemoveCoverArt_MediaInfoCoverArtAttachment_RemovesInPlaceWithoutRemux()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        // Clearing the attachment also clears what MediaInfo reports
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data =>
                data["attachments"]!
                    .AsArray()
                    .Add(new JsonObject { ["content_type"] = "image/jpeg", ["id"] = 1 }),
            mediaInfo: AddMediaInfoCoverArt,
            mkvPropEditBody: $"cd \"{_directory}\" && for k in MkvMergeInfoData MediaInfoData; do cp $k.orig.json $k.json; done"
        );

        _ = (
            await processFile.RemoveCoverArtAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.Modified.Should().BeTrue();
        _ = Calls.Should().Equal("mkvpropedit");
        _ = processFile.State.Should().HaveFlag(SidecarFile.StatesType.RemovedAttachments);
        _ = processFile.State.Should().NotHaveFlag(SidecarFile.StatesType.ReMuxed);
        _ = processFile.MediaInfoProps.HasCovertArt().Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveCoverArt_OnlyVideoIsMotionJpeg_KeepsItAndRemovesAttachedImage(
        bool attachedImage
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        // MediaInfo counts an attached image as a video track, and clearing the attachment removes it
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data =>
            {
                SetCoverArt(TrackNode(data, "video"));
                if (attachedImage)
                {
                    data["attachments"]!
                        .AsArray()
                        .Add(new JsonObject { ["content_type"] = "image/jpeg", ["id"] = 1 });
                }
            },
            mediaInfo: data =>
            {
                if (attachedImage)
                {
                    AddMediaInfoCoverArt(data);
                }
            },
            mkvPropEditBody: $"cp \"{_directory}/MediaInfoData.orig.json\" \"{_directory}/MediaInfoData.json\""
        );

        _ = (
            await processFile.RemoveCoverArtAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = Calls.Should().Equal(attachedImage ? ["mkvpropedit"] : []);
        _ = processFile.Modified.Should().Be(attachedImage);
        _ = processFile.VerifyMediaInfo().Should().BeTrue();
    }

    [Fact]
    public async Task RemoveCoverArt_MotionJpegWithAttachedImageAndReMuxOff_Fails()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.ProcessOptions.ReMux = false;
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data => SetCoverArt(TrackNode(data, "video")),
            mediaInfo: AddMediaInfoCoverArt
        );

        _ = (
            await processFile.RemoveCoverArtAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
        _ = Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, false, 2)]
    [InlineData(false, false, 0)]
    [InlineData(true, true, 2)]
    public async Task RemuxRemoveExtraVideoTracks_KeepsFirstTrackNotCoverArt(
        bool firstIsCoverArt,
        bool secondIsMotionJpeg,
        int keptId
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string arguments = Path.Combine(_directory, "arguments.txt");
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data =>
            {
                JsonNode second = AddTrack(data, "video");
                if (firstIsCoverArt)
                {
                    SetCoverArt(TrackNode(data, "video"), "PNG", "V_PNG");
                }
                if (secondIsMotionJpeg)
                {
                    SetCoverArt(second);
                }
            },
            mkvMergeRemuxBody: $"echo \"$*\" > \"{arguments}\"; cp \"{_directory}/MkvMergeInfoData.orig.json\" \"{_directory}/MkvMergeInfoData.json\""
        );

        _ = (
            await processFile.RemuxRemoveExtraVideoTracksAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = Calls.Should().Equal("mkvmerge");
        _ = (await File.ReadAllTextAsync(arguments, TestContext.Current.CancellationToken))
            .Should()
            .Contain($"--video-tracks {keptId} ");
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public async Task RepairMetadataErrors_VobSubWithoutMuxingMode_RemovesOnlyWhenRemuxDoesNotFix(
        bool remuxFixes,
        bool otherErrorRemains,
        bool remuxFails
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        // The first remux keeps every track, a second drops the subtitle from what the tools report
        string arguments = Path.Combine(_directory, "arguments.txt");
        string fixedInfo = Path.Combine(_directory, "fixed.json");
        string restore =
            $"for k in MkvMergeInfoData MediaInfoData; do cp \"{_directory}/$k.orig.json\" \"{_directory}/$k.json\"; done";
        string firstRemux =
            remuxFixes ? $"cp \"{fixedInfo}\" \"{_directory}/MediaInfoData.json\""
            : remuxFails ? "exit 2"
            : ":";
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data =>
            {
                AddVobSub(data);
                if (otherErrorRemains)
                {
                    AudioProperties(data)["language"] = "und";
                    AudioProperties(data)["language_ietf"] = "en";
                }
            },
            mediaInfo: data =>
            {
                JsonObject vobSub = AddMediaInfoVobSub(data);
                vobSub["MuxingMode"] = "zlib";
                File.WriteAllText(fixedInfo, data.ToJsonString());
                _ = vobSub.Remove("MuxingMode");
            },
            mkvMergeRemuxBody: $"echo \"$*\" >> \"{arguments}\"; if [ \"$(wc -l < \"{arguments}\")\" -eq 1 ]; then {firstRemux}; else {restore}; fi"
        );

        _ = (
            await processFile.RepairMetadataErrorsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .Be(!otherErrorRemains);

        string[] remuxes = await File.ReadAllLinesAsync(
            arguments,
            TestContext.Current.CancellationToken
        );
        _ = remuxes.Should().HaveCount(remuxFixes ? 1 : 2);
        _ = remuxes[0].Should().NotContain("--no-subtitles");
        _ = remuxes[^1]
            .Contains("--no-subtitles", StringComparison.Ordinal)
            .Should()
            .Be(!remuxFixes);
        _ = processFile.MkvMergeProps.Subtitle.Should().HaveCount(remuxFixes ? 1 : 0);
        _ = processFile
            .State.HasFlag(SidecarFile.StatesType.VerifyFailed)
            .Should()
            .Be(otherErrorRemains);
    }

    [Fact]
    public async Task RepairMetadataErrors_TrackFlagsDoNotStick_SetsOnceAcrossRuns()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data => AudioProperties(data)["track_name"] = "Commentary"
        );

        _ = (
            await processFile.RepairMetadataErrorsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.Modified.Should().BeTrue();
        _ = Calls.Should().Equal("mkvpropedit");
        _ = processFile.State.Should().HaveFlag(SidecarFile.StatesType.SetFlags);

        // The cleanup re-run in the same run does not set them again
        int changesBefore = processFile.ChangeCount;
        _ = (
            await processFile.RepairMetadataErrorsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.ChangeCount.Should().Be(changesBefore);

        // A later run does not set them again either
        ProcessFile nextRun = await LoadAsync(processFile.FileInfo.FullName);
        _ = (
            await nextRun.RepairMetadataErrorsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = nextRun.Modified.Should().BeFalse();
        _ = Calls.Should().Equal("mkvpropedit");
    }

    [Theory]
    [InlineData("ReMux", LogEventLevel.Warning)]
    [InlineData("SetIetfLanguageTags", LogEventLevel.Information)]
    [InlineData("SetTrackFlags", LogEventLevel.Warning)]
    public async Task RepairMetadataErrors_RepairOptionOff_ReportsAndContinuesWithoutEditing(
        string option,
        LogEventLevel level
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.ProcessOptions.ReMux = option != "ReMux";
        Program.Config.ProcessOptions.SetIetfLanguageTags = option != "SetIetfLanguageTags";
        Program.Config.ProcessOptions.SetTrackFlags = option != "SetTrackFlags";
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data =>
            {
                JsonNode properties = AudioProperties(data);
                switch (option)
                {
                    // A language tag that does not match its IETF tag needs a remux
                    case "ReMux":
                        properties["language"] = "eng";
                        properties["language_ietf"] = "de";
                        break;
                    // A language tag with no IETF tag needs one set
                    case "SetIetfLanguageTags":
                        properties["language"] = "eng";
                        _ = properties.AsObject().Remove("language_ietf");
                        break;
                    default:
                        properties["track_name"] = "Commentary";
                        break;
                }
            }
        );

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            (
                await processFile.RepairMetadataErrorsAsync(
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                )
            )
                .Should()
                .BeTrue()
        );

        _ = processFile.Modified.Should().BeFalse();
        _ = Calls.Should().BeEmpty();
        _ = processFile.State.Should().NotHaveFlag(SidecarFile.StatesType.VerifyFailed);
        _ = events
            .Should()
            .ContainSingle(item =>
                item.MessageTemplate.Text.Contains(option + " option not enabled")
            )
            .Which.Level.Should()
            .Be(level);
    }

    [Fact]
    public async Task RepairMetadataErrors_TrackNeedsRemuxAndFlags_ReportsBoth()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        Program.Config.ProcessOptions.ReMux = false;
        Program.Config.ProcessOptions.SetTrackFlags = false;
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data =>
            {
                JsonNode properties = AudioProperties(data);
                properties["language"] = "eng";
                properties["language_ietf"] = "de";
                properties["track_name"] = "Commentary";
            }
        );
        _ = processFile
            .MkvMergeProps.Audio.Single()
            .Actions.Should()
            .Be(TrackProps.ActionsType.ReMux | TrackProps.ActionsType.SetFlags);

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            (
                await processFile.RepairMetadataErrorsAsync(
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                )
            )
                .Should()
                .BeTrue()
        );

        _ = processFile.Modified.Should().BeFalse();
        _ = Calls.Should().BeEmpty();
        _ = events
            .Should()
            .ContainSingle(item => item.MessageTemplate.Text.Contains("ReMux option not enabled"));
        _ = events
            .Should()
            .ContainSingle(item =>
                item.MessageTemplate.Text.Contains("SetTrackFlags option not enabled")
            );
    }

    [Fact]
    public async Task RepairMetadataErrors_TrackNeedsRemuxAndFlags_RemuxesThenSetsFlags()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        // The remux fixes the language tags and keeps the title that asks for a flag
        string remuxed = Path.Combine(_directory, "remuxed.json");
        string flagged = Path.Combine(_directory, "flagged.json");
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data =>
            {
                JsonNode properties = AudioProperties(data);
                properties["language"] = "eng";
                properties["language_ietf"] = "de";
                properties["track_name"] = "Commentary";
            },
            mkvMergeRemuxBody: $"cp \"{remuxed}\" \"{_directory}/MkvMergeInfoData.json\"",
            mkvPropEditBody: SetsCommentaryFlag(flagged)
        );
        JsonNode mkvMerge = JsonNode.Parse(
            await File.ReadAllTextAsync(
                Path.Combine(_directory, "MkvMergeInfoData.orig.json"),
                TestContext.Current.CancellationToken
            )
        )!;
        AudioProperties(mkvMerge)["track_name"] = "Commentary";
        await File.WriteAllTextAsync(
            remuxed,
            mkvMerge.ToJsonString(),
            TestContext.Current.CancellationToken
        );
        AudioProperties(mkvMerge)["flag_commentary"] = true;
        await File.WriteAllTextAsync(
            flagged,
            mkvMerge.ToJsonString(),
            TestContext.Current.CancellationToken
        );

        _ = (
            await processFile.RepairMetadataErrorsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = processFile.Modified.Should().BeTrue();
        _ = Calls.Should().Equal("mkvmerge", "mkvpropedit");
        _ = processFile
            .State.Should()
            .HaveFlag(SidecarFile.StatesType.ReMuxed)
            .And.HaveFlag(SidecarFile.StatesType.SetFlags)
            .And.NotHaveFlag(SidecarFile.StatesType.VerifyFailed);
        AudioProps audio = processFile.MkvMergeProps.Audio.Single();
        _ = audio.Flags.Should().HaveFlag(TrackProps.FlagsType.Commentary);
        _ = audio.Actions.Should().Be(TrackProps.ActionsType.None);
    }

    [Fact]
    public async Task RepairMetadataErrors_RewriteDropsFlagsInRun_SetsThemInCleanupReRun()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        // The remux stands in for a rewrite that drops a flag
        string dropped = Path.Combine(_directory, "dropped.json");
        string flagged = Path.Combine(_directory, "flagged.json");
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mediaInfo: AddMediaInfoCoverArt,
            mkvPropEditBody: SetsCommentaryFlag(flagged),
            mkvMergeRemuxBody: $"cp \"{dropped}\" \"{_directory}/MkvMergeInfoData.json\"; cp \"{_directory}/MediaInfoData.orig.json\" \"{_directory}/MediaInfoData.json\""
        );
        JsonNode mkvMerge = JsonNode.Parse(
            await File.ReadAllTextAsync(
                Path.Combine(_directory, "MkvMergeInfoData.json"),
                TestContext.Current.CancellationToken
            )
        )!;
        AudioProperties(mkvMerge)["track_name"] = "Commentary";
        await File.WriteAllTextAsync(
            dropped,
            mkvMerge.ToJsonString(),
            TestContext.Current.CancellationToken
        );
        AudioProperties(mkvMerge)["flag_commentary"] = true;
        await File.WriteAllTextAsync(
            flagged,
            mkvMerge.ToJsonString(),
            TestContext.Current.CancellationToken
        );

        _ = (
            await processFile.RepairMetadataErrorsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = (
            await processFile.RemoveCoverArtAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        _ = processFile.HasMetadataErrors(TrackProps.ActionsType.SetFlags).Should().BeTrue();
        _ = (
            await processFile.RepairMetadataErrorsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = Calls.Should().Equal("mkvmerge", "mkvpropedit");
        _ = processFile.HasMetadataErrors(TrackProps.ActionsType.SetFlags).Should().BeFalse();
    }

    [Fact]
    public async Task ProcessFile_RewriteDropsFlagsInRun_SetsThemInCleanupReRun()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        // The unknown language edit stands in for a rewrite that drops a flag
        string dropped = Path.Combine(_directory, "dropped.json");
        string flagged = Path.Combine(_directory, "flagged.json");
        ProcessFile processFile = await CreateProcessFileAsync(
            SidecarFile.StatesType.None,
            mkvMerge: data =>
            {
                JsonNode properties = AudioProperties(data);
                properties["language"] = "und";
                properties["language_ietf"] = "und";
                ClearDefaultFlags(data);
            },
            mkvPropEditBody: $"if [ ! -e \"{_directory}/dropped.done\" ]; then touch \"{_directory}/dropped.done\"; cp \"{dropped}\" \"{_directory}/MkvMergeInfoData.json\"; else {SetsCommentaryFlag(flagged)}; fi"
        );
        JsonNode mkvMerge = JsonNode.Parse(
            await File.ReadAllTextAsync(
                Path.Combine(_directory, "MkvMergeInfoData.json"),
                TestContext.Current.CancellationToken
            )
        )!;
        AudioProperties(mkvMerge)["language"] = "eng";
        AudioProperties(mkvMerge)["language_ietf"] = "en";
        AudioProperties(mkvMerge)["track_name"] = "Commentary";
        await File.WriteAllTextAsync(
            dropped,
            mkvMerge.ToJsonString(),
            TestContext.Current.CancellationToken
        );
        AudioProperties(mkvMerge)["flag_commentary"] = true;
        await File.WriteAllTextAsync(
            flagged,
            mkvMerge.ToJsonString(),
            TestContext.Current.CancellationToken
        );

        ProcessFileResult fileResult = await Process.ProcessFileAsync(
            processFile.FileInfo.FullName,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = fileResult.Result.Should().BeTrue();
        _ = fileResult.FailedOperation.Should().BeNull();
        _ = Calls.Should().Equal("mkvpropedit", "mkvpropedit");
        ProcessFile reloaded = await LoadAsync(processFile.FileInfo.FullName);
        _ = reloaded.State.Should().HaveFlag(SidecarFile.StatesType.SetFlags);
        _ = reloaded.HasMetadataErrors(TrackProps.ActionsType.SetFlags).Should().BeFalse();
    }
}
