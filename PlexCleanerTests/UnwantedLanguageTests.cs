using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class UnwantedLanguageTests : IDisposable
{
    private readonly HashSet<string> _keepLanguages = Options.KeepLanguages;
    private readonly bool _keepOriginalLanguage = Options.KeepOriginalLanguage;
    private readonly List<string> _preferredAudioFormats = Options.PreferredAudioFormats;
    private readonly List<string>? _backupAudioFormats = Options.BackupAudioFormats;

    private static ProcessOptions4 Options => Program.Config.ProcessOptions;

    public UnwantedLanguageTests()
    {
        Options.KeepLanguages = ["en"];
        Options.KeepOriginalLanguage = false;
        Options.PreferredAudioFormats = ["truehd", "dts", "ac-3"];
        Options.BackupAudioFormats = ["ac-3", "aac"];
    }

    public void Dispose()
    {
        Options.KeepLanguages = _keepLanguages;
        Options.KeepOriginalLanguage = _keepOriginalLanguage;
        Options.PreferredAudioFormats = _preferredAudioFormats;
        Options.BackupAudioFormats = _backupAudioFormats;
    }

    // Audio tracks are format:language, a trailing o marks the original language
    private static MediaProps NewMediaProps(string audio, string subtitles = "")
    {
        MediaProps mediaProps = new(MediaTool.ToolType.MkvMerge, "name.mkv");
        int number = 0;
        foreach (string track in audio.Split(','))
        {
            mediaProps.Audio.Add(
                new AudioProps(mediaProps)
                {
                    Number = ++number,
                    Format = track.Split(':')[0],
                    LanguageIetf = track.Split(':')[1][..2],
                    Flags = track.EndsWith('o')
                        ? TrackProps.FlagsType.Original
                        : TrackProps.FlagsType.None,
                }
            );
        }
        foreach (string language in subtitles.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            mediaProps.Subtitle.Add(
                new SubtitleProps(mediaProps) { Number = ++number, LanguageIetf = language }
            );
        }
        return mediaProps;
    }

    private static IEnumerable<long> FindKept(MediaProps mediaProps) =>
        ProcessFile
            .FindUnwantedLanguageTracks(mediaProps)
            .Selected.GetTrackList()
            .Select(track => track.Number);

    [Theory]
    // A better format does not save an unwanted language
    [InlineData("TrueHD:ja,AC-3:en", "", "2")]
    // Every track in a kept language stays, duplicates are a later step
    [InlineData("TrueHD:en,AC-3:en,DTS:fr", "", "1,2")]
    // Subtitles can all go
    [InlineData("AC-3:en", "fr,en", "1,3")]
    [InlineData("AC-3:en", "fr", "1")]
    // No audio in a kept language keeps the best track
    [InlineData("AC-3:da,AAC:fr", "", "1")]
    // And its backup in the same language only
    [InlineData("AC-3:da,DTS:da,AC-3:fr", "", "1,2")]
    [InlineData("TrueHD:da,AC-3:fr", "", "1")]
    public void Languages_DecideBeforeFormats(string audio, string subtitles, string expected) =>
        FindKept(NewMediaProps(audio, subtitles))
            .Should()
            .BeEquivalentTo(expected.Split(',').Select(long.Parse));

    [Theory]
    [InlineData(false, "1")]
    [InlineData(true, "1,2")]
    public void OriginalLanguage_IsKeptOnlyWhenSet(bool keepOriginal, string expected)
    {
        Options.KeepOriginalLanguage = keepOriginal;

        _ = FindKept(NewMediaProps("AC-3:en,DTS:jao,AAC:fr"))
            .Should()
            .BeEquivalentTo(expected.Split(',').Select(long.Parse));
    }

    [Theory]
    [InlineData("AC-3:en,DTS:fr", true)]
    [InlineData("AC-3:en,DTS:en", false)]
    public void Comparison_IsLoggedOnlyWhenATrackIsRemoved(string audio, bool logged)
    {
        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = FindKept(NewMediaProps(audio)).ToList()
        );

        List<string> messages =
        [
            .. LogCapture
                .Messages(events, LogEventLevel.Information)
                .Where(message =>
                    message.StartsWith("Track languages compared", StringComparison.Ordinal)
                ),
        ];

        _ = messages.Should().HaveCount(logged ? 1 : 0);
        _ = messages.Should().OnlyContain(message => message.Contains("DTS, fr"));
    }
}
