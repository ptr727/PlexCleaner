using System.Globalization;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class TrackChoiceLogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly bool _removeDuplicateTracks = Options.RemoveDuplicateTracks;
    private readonly bool _removeUnwantedLanguageTracks = Options.RemoveUnwantedLanguageTracks;
    private readonly bool _setTrackFlags = Options.SetTrackFlags;
    private readonly bool _useSidecarFiles = Options.UseSidecarFiles;
    private readonly bool _keepOriginalLanguage = Options.KeepOriginalLanguage;
    private readonly HashSet<string> _keepLanguages = Options.KeepLanguages;
    private readonly List<string> _preferredAudioFormats = Options.PreferredAudioFormats;
    private readonly List<string>? _backupAudioFormats = Options.BackupAudioFormats;
    private readonly MediaToolInfo _ffProbeInfo = Tools.FfProbe.Info;
    private readonly MediaToolInfo _mkvMergeInfo = Tools.MkvMerge.Info;
    private readonly MediaToolInfo _mediaInfoInfo = Tools.MediaInfo.Info;

    public TrackChoiceLogTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Options.RemoveDuplicateTracks = true;
        Options.RemoveUnwantedLanguageTracks = true;
        Options.SetTrackFlags = true;
        Options.UseSidecarFiles = true;
        Options.KeepOriginalLanguage = false;
        Options.KeepLanguages = ["en"];
        Options.PreferredAudioFormats = ["truehd", "e-ac-3", "ac-3"];
        Options.BackupAudioFormats = ["ac-3", "e-ac-3"];
        Program.Config.ToolsOptions = new ToolsOptions1
        {
            UseSystem = false,
            RootRelative = false,
            RootPath = _directory,
        };
    }

    private static ProcessOptions4 Options => Program.Config.ProcessOptions;

    public void Dispose()
    {
        Program.Config.ToolsOptions = _toolsOptions;
        Options.RemoveDuplicateTracks = _removeDuplicateTracks;
        Options.RemoveUnwantedLanguageTracks = _removeUnwantedLanguageTracks;
        Options.SetTrackFlags = _setTrackFlags;
        Options.UseSidecarFiles = _useSidecarFiles;
        Options.KeepOriginalLanguage = _keepOriginalLanguage;
        Options.KeepLanguages = _keepLanguages;
        Options.PreferredAudioFormats = _preferredAudioFormats;
        Options.BackupAudioFormats = _backupAudioFormats;
        Tools.FfProbe.Info = _ffProbeInfo;
        Tools.MkvMerge.Info = _mkvMergeInfo;
        Tools.MediaInfo.Info = _mediaInfoInfo;
        Directory.Delete(_directory, true);
    }

    // Audio tracks are format:language, a trailing d marks the Default flag
    private async Task<List<string>> RunStepAsync(string step, string audio, LogEventLevel floor)
    {
        string mediaFile = FakeTools.CopyUnverifiedSample(_directory);
        FakeTools.WriteSampleToolData(_directory);
        CancellationToken killToken = CancellationToken.None;
        CancellationToken stopToken = TestContext.Current.CancellationToken;
        ProcessFile processFile = new(mediaFile);
        _ = (await processFile.GetMediaPropsAsync(killToken, stopToken)).Should().BeTrue();

        // The step ends at its first tool run, after it logged its decision
        FakeTools.WriteScript(Tools.MkvMerge.GetToolPath(), "exit 2\n");
        FakeTools.WriteScript(Tools.MkvPropEdit.GetToolPath(), "exit 2\n");
        MediaProps mediaProps = processFile.MkvMergeProps;
        mediaProps.Video.RemoveRange(1, mediaProps.Video.Count - 1);
        mediaProps.Video[0].LanguageIetf = "en";
        mediaProps.Video[0].Flags = TrackProps.FlagsType.None;
        mediaProps.Subtitle.Clear();
        mediaProps.Audio.Clear();
        foreach (string track in audio.Split(','))
        {
            mediaProps.Audio.Add(
                new AudioProps(mediaProps)
                {
                    Number = mediaProps.Audio.Count + 2,
                    Format = track.Split(':')[0],
                    LanguageIetf = track.Split(':')[1][..2],
                    Flags = track.EndsWith('d')
                        ? TrackProps.FlagsType.Default
                        : TrackProps.FlagsType.None,
                }
            );
        }

        using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
        using IDisposable logScope = PerFileLogLevel.BeginScope(floor);
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(
            async () =>
                _ = step switch
                {
                    "duplicate" => await processFile.RemoveDuplicateTracksAsync(
                        killToken,
                        stopToken
                    ),
                    "language" => await processFile.RemoveUnwantedLanguageTracksAsync(
                        killToken,
                        stopToken
                    ),
                    "default" => await processFile.RepairDefaultFlagsAsync(killToken, stopToken),
                    _ => throw new NotImplementedException(),
                },
            filter: new PerFileLogLevel.Filter(floor)
        );
        return [.. events.Select(item => item.RenderMessage(CultureInfo.InvariantCulture))];
    }

    [Theory]
    [InlineData(
        "duplicate",
        "TrueHD:en,E-AC-3:en,AC-3:en",
        "Duplicate tracks detected|Preferred audio selected|Backup audio kept|Removing duplicate tracks"
    )]
    [InlineData(
        "language",
        "TrueHD:en,AC-3:ja",
        "Unwanted language tracks detected|Track languages compared|Removing unwanted language tracks"
    )]
    [InlineData(
        "default",
        "TrueHD:en-d,AC-3:en-d",
        "Redundant Default flags detected|Preferred audio selected|Clearing redundant Default flags"
    )]
    public async Task Warning_IsFollowedByTheChoices(string step, string audio, string expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string[] starts = expected.Split('|');

        List<string> messages = await RunStepAsync(step, audio, LogEventLevel.Warning);

        _ = messages.Should().HaveCountGreaterThanOrEqualTo(starts.Length);
        for (int index = 0; index < starts.Length; index++)
        {
            _ = messages[index].Should().StartWith(starts[index]);
        }
        _ = messages.Should().OnlyHaveUniqueItems();
    }

    // The fallback warning elevates the file partway, though every track is kept
    [Fact]
    public async Task FallbackWarning_WithNothingRemoved_LogsTheChoices()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        List<string> messages = await RunStepAsync(
            "language",
            "TrueHD:ja,AC-3:ja",
            LogEventLevel.Warning
        );

        _ = messages.Should().HaveCount(3);
        _ = messages[0].Should().StartWith("No audio track matching requested language");
        _ = messages[1].Should().StartWith("Preferred audio selected");
        _ = messages[2].Should().StartWith("Backup audio kept");
    }

    [Theory]
    // The choice removes nothing, so no warning follows
    [InlineData("duplicate", "TrueHD:en,AC-3:en")]
    [InlineData("language", "TrueHD:en,AC-3:en")]
    [InlineData("default", "TrueHD:en-d,AC-3:en")]
    public async Task UnchangedFile_LogsNothing(string step, string audio)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        _ = (await RunStepAsync(step, audio, LogEventLevel.Warning)).Should().BeEmpty();
    }

    [Fact]
    public async Task InformationLevel_LogsEachChoiceOnceBeforeTheWarning()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");

        List<string> messages = await RunStepAsync(
            "duplicate",
            "TrueHD:en,E-AC-3:en,AC-3:en",
            LogEventLevel.Information
        );

        _ = messages[0].Should().StartWith("Preferred audio selected");
        _ = messages[1].Should().StartWith("Backup audio kept");
        _ = messages[2].Should().StartWith("Duplicate tracks detected");
        _ = messages.Should().OnlyHaveUniqueItems();
    }
}
