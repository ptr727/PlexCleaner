using System.Text.Json.Nodes;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class MediaPropsMismatchTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly int _threadCount = Program.Options.ThreadCount;

    public MediaPropsMismatchTests()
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

    public static IEnumerable<TheoryDataRow> EmptyTrackLists =>
        [
            new(
                // lang=json
                """{"media":{"track":[]}}""",
                (Func<string, string, MediaProps?>)MediaInfo.Tool.GetMediaPropsFromJson
            ),
            new(
                // lang=json
                """{"container":{"supported":true},"tracks":[]}""",
                (Func<string, string, MediaProps?>)MkvMerge.Tool.GetMediaPropsFromJson
            ),
            new(
                // lang=json
                """{"streams":[]}""",
                (Func<string, string, MediaProps?>)FfProbe.Tool.GetMediaPropsFromJson
            ),
        ];

    public void Dispose()
    {
        Program.Options.ThreadCount = _threadCount;
        Program.Config.ToolsOptions = _toolsOptions;
        Directory.Delete(_directory, true);
    }

    [Fact]
    public async Task TestMediaInfo_Matching_Tools_Log_No_Warning() =>
        _ = (await GetWarningsAsync(_ => { })).Should().BeEmpty();

    [Theory]
    [InlineData(0, "MkvMerge video track Uid mismatch")]
    [InlineData(1, "MkvMerge audio track Uid mismatch")]
    public async Task TestMediaInfo_Other_Track_Uid_Is_Logged(int track, string expected) =>
        _ = (await GetWarningsAsync(tracks => tracks[track]!["properties"]!["uid"] = 1))
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith(expected);

    [Fact]
    public async Task TestMediaInfo_Other_Track_Count_Is_Logged() =>
        _ = (await GetWarningsAsync(tracks => tracks.RemoveAt(1)))
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith("Tool track count discrepancy");

    [Fact]
    public void TagMapSet_Other_Track_Count_Is_Not_Added()
    {
        MediaProps ffProbe = new(MediaTool.ToolType.FfProbe, "test.mkv");
        MediaProps mkvMerge = new(MediaTool.ToolType.MkvMerge, "test.mkv");
        MediaProps mediaInfo = new(MediaTool.ToolType.MediaInfo, "test.mkv");
        ffProbe.Audio.Add(new AudioProps(ffProbe) { Format = "aac" });
        TagMapSet tagMapSet = new();

        IReadOnlyList<LogEvent> added = LogCapture.Capture(() =>
            tagMapSet.Add(ffProbe, mkvMerge, mediaInfo)
        );
        IReadOnlyList<LogEvent> written = LogCapture.Capture(tagMapSet.WriteLine);

        _ = LogCapture
            .Messages(added, LogEventLevel.Error)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith("Track counts do not match");
        _ = written.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(EmptyTrackLists), DisableDiscoveryEnumeration = true)]
    internal void GetMediaPropsFromJson_Without_Tracks_Is_Not_Supported(
        string json,
        Func<string, string, MediaProps?> parse
    )
    {
        MediaProps? mediaProps = null;

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            mediaProps = parse(json, "test.mkv")
        );

        _ = mediaProps.Should().BeNull();
        _ = LogCapture
            .Messages(events, LogEventLevel.Error)
            .Should()
            .ContainSingle(message => message.Contains("Container not supported"));
    }

    private async Task<List<string>> GetWarningsAsync(Action<JsonArray> changeTracks)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        _ = FakeTools.SampleIdentifyCase(_directory);
        string identify = FakeTools.WriteChangedIdentify(_directory, "changed.json", node =>
            changeTracks(node["tracks"]!.AsArray())
        );
        FakeTools.WriteSampleToolData(
            _directory,
            $"case \"$*\" in *--identify*) cat \"{identify}\"; exit 0 ;; esac\n"
        );
        string mediaFile = Path.Combine(_directory, "movie.mkv");
        await File.WriteAllTextAsync(
            mediaFile,
            string.Empty,
            TestContext.Current.CancellationToken
        );
        bool result = false;

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            result = await ProcessDriver.TestMediaInfoAsync(
                [mediaFile],
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        );

        _ = result.Should().BeTrue();
        return LogCapture.Messages(events, LogEventLevel.Warning);
    }
}
