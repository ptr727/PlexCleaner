using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class DuplicateTrackTests : IDisposable
{
    private readonly List<string> _preferredAudioFormats = Program
        .Config
        .ProcessOptions
        .PreferredAudioFormats;
    private readonly List<string>? _backupAudioFormats = Program
        .Config
        .ProcessOptions
        .BackupAudioFormats;

    public DuplicateTrackTests()
    {
        Program.Config.ProcessOptions.PreferredAudioFormats = ["ac-3", "dts"];
        Program.Config.ProcessOptions.BackupAudioFormats = [];
    }

    public void Dispose()
    {
        Program.Config.ProcessOptions.PreferredAudioFormats = _preferredAudioFormats;
        Program.Config.ProcessOptions.BackupAudioFormats = _backupAudioFormats;
    }

    private static MediaProps NewMediaProps(
        IEnumerable<(string Format, TrackProps.FlagsType Flags)> audio,
        IEnumerable<TrackProps.FlagsType> subtitles
    )
    {
        MediaProps mediaProps = new(MediaTool.ToolType.MkvMerge, "name.mkv");
        int number = 0;
        mediaProps.Audio.AddRange(
            audio.Select(track => new AudioProps(mediaProps)
            {
                Number = ++number,
                Format = track.Format,
                LanguageIetf = "en",
                Flags = track.Flags,
            })
        );
        mediaProps.Subtitle.AddRange(
            subtitles.Select(flags => new SubtitleProps(mediaProps)
            {
                Number = ++number,
                LanguageIetf = "en",
                Flags = flags,
            })
        );
        return mediaProps;
    }

    // Kept tracks by number, audio tracks first
    private static IEnumerable<long> FindKept(MediaProps mediaProps) =>
        ProcessFile
            .FindDuplicateTracks(mediaProps)
            .Selected.GetTrackList()
            .Select(track => track.Number);

    [Theory]
    [InlineData(TrackProps.FlagsType.None, TrackProps.FlagsType.None)]
    [InlineData(TrackProps.FlagsType.Default, TrackProps.FlagsType.None)]
    [InlineData(TrackProps.FlagsType.None, TrackProps.FlagsType.Default)]
    [InlineData(TrackProps.FlagsType.Default, TrackProps.FlagsType.Default)]
    [InlineData(TrackProps.FlagsType.Original, TrackProps.FlagsType.None)]
    [InlineData(TrackProps.FlagsType.None, TrackProps.FlagsType.Original)]
    [InlineData(TrackProps.FlagsType.Original, TrackProps.FlagsType.Original)]
    internal void DefaultAndOriginalFlags_DoNotChangeTheKeptTracks(
        TrackProps.FlagsType first,
        TrackProps.FlagsType second
    ) =>
        FindKept(NewMediaProps([("AAC", first), ("AC-3", second)], [first, second]))
            .Should()
            .BeEquivalentTo([2L, 3L]);

    [Theory]
    [InlineData(TrackProps.FlagsType.None, TrackProps.FlagsType.None, true, false)]
    [InlineData(TrackProps.FlagsType.Default, TrackProps.FlagsType.None, true, true)]
    [InlineData(TrackProps.FlagsType.None, TrackProps.FlagsType.Default, true, true)]
    [InlineData(TrackProps.FlagsType.None, TrackProps.FlagsType.Default, false, false)]
    internal void KeptTrack_TakesOverTheDefaultFlagBesideAnotherTrack(
        TrackProps.FlagsType first,
        TrackProps.FlagsType second,
        bool addCommentary,
        bool expected
    )
    {
        List<(string Format, TrackProps.FlagsType Flags)> audio =
        [
            ("AC-3", first),
            ("AAC", second),
        ];
        List<TrackProps.FlagsType> subtitles = [first, second];
        if (addCommentary)
        {
            audio.Add(("AAC", TrackProps.FlagsType.Commentary));
            subtitles.Add(TrackProps.FlagsType.Commentary);
        }

        MediaProps kept = ProcessFile.FindDuplicateTracks(NewMediaProps(audio, subtitles)).Selected;

        _ = kept.GetTrackList()
            .FindAll(track => !track.Flags.HasFlag(TrackProps.FlagsType.Commentary))
            .Should()
            .HaveCount(2)
            .And.OnlyContain(track =>
                track.Flags.HasFlag(TrackProps.FlagsType.Default) == expected
            );
    }

    [Theory]
    [InlineData(TrackProps.FlagsType.None, TrackProps.FlagsType.None, false, 0)]
    [InlineData(TrackProps.FlagsType.Original, TrackProps.FlagsType.None, true, 0)]
    [InlineData(TrackProps.FlagsType.None, TrackProps.FlagsType.Original, true, 2)]
    internal void KeptTrack_TakesOverTheOriginalFlag(
        TrackProps.FlagsType first,
        TrackProps.FlagsType second,
        bool expected,
        int movedLines
    )
    {
        MediaProps mediaProps = NewMediaProps([("AC-3", first), ("AAC", second)], [first, second]);
        List<TrackProps> kept = [];

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            kept = ProcessFile.FindDuplicateTracks(mediaProps).Selected.GetTrackList()
        );

        _ = kept.Should()
            .HaveCount(2)
            .And.OnlyContain(track =>
                track.Flags.HasFlag(TrackProps.FlagsType.Original) == expected
            );
        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Where(message =>
                message.StartsWith("Original flag of a removed duplicate", StringComparison.Ordinal)
            )
            .Should()
            .HaveCount(movedLines);
    }

    [Fact]
    public void BackupAudio_WithTheOriginalFlag_KeepsItToItself()
    {
        Program.Config.ProcessOptions.PreferredAudioFormats = ["truehd", "ac-3"];
        Program.Config.ProcessOptions.BackupAudioFormats = ["ac-3"];

        MediaProps kept = ProcessFile
            .FindDuplicateTracks(
                NewMediaProps(
                    [
                        ("TrueHD", TrackProps.FlagsType.None),
                        ("AC-3", TrackProps.FlagsType.Original),
                        ("AAC", TrackProps.FlagsType.Original),
                    ],
                    []
                )
            )
            .Selected;

        _ = kept
            .Audio.Select(track => track.Flags)
            .Should()
            .Equal(TrackProps.FlagsType.None, TrackProps.FlagsType.Original);
    }

    [Theory]
    [InlineData("TrueHD Atmos,truehd", "TrueHD", 2)]
    [InlineData("truehd,ac-3", "TrueHD Atmos", 2)]
    [InlineData("dts,ac-3", "DTS:X", 2)]
    [InlineData("dts,ac-3,dts-hd master audio", "DTS-HD Master Audio", 1)]
    [InlineData("dts,ac-3", "E-AC-3", 1)]
    [InlineData("dts", "FLAC", 1)]
    internal void PreferredAudio_RanksByTheLongestMatchingEntry(
        string preferred,
        string format,
        long expected
    )
    {
        Program.Config.ProcessOptions.PreferredAudioFormats = [.. preferred.Split(',')];

        _ = FindKept(
                NewMediaProps(
                    [("AC-3", TrackProps.FlagsType.None), (format, TrackProps.FlagsType.None)],
                    []
                )
            )
            .Should()
            .BeEquivalentTo([expected]);
    }

    [Theory]
    [InlineData(2, 6, 2)]
    [InlineData(6, 2, 1)]
    [InlineData(6, 6, 1)]
    public void PreferredAudio_EqualFormats_KeepsTheMostChannels(
        int first,
        int second,
        long expected
    )
    {
        MediaProps mediaProps = NewMediaProps(
            [("AC-3", TrackProps.FlagsType.None), ("AC-3", TrackProps.FlagsType.None)],
            []
        );
        mediaProps.Audio[0].Channels = first;
        mediaProps.Audio[1].Channels = second;

        _ = FindKept(mediaProps).Should().BeEquivalentTo([expected]);
    }

    [Fact]
    public void PreferredAudio_PrefersTheMainTrackToCommentary()
    {
        MediaProps mediaProps = NewMediaProps(
            [("AC-3", TrackProps.FlagsType.Commentary), ("DTS", TrackProps.FlagsType.Original)],
            []
        );

        _ = ProcessFile.FindPreferredAudio(mediaProps.Audio).Number.Should().Be(2);
    }

    [Fact]
    public void Remux_SetsTheDefaultAndOriginalFlagsByTrackId()
    {
        MediaProps mediaProps = NewMediaProps(
            [("AC-3", TrackProps.FlagsType.Default), ("DTS", TrackProps.FlagsType.Original)],
            []
        );
        mediaProps.Audio[0].Id = 5;
        mediaProps.Audio[1].Id = 6;

        _ = MkvMerge
            .Builder.Create("mkvmerge")
            .GlobalOptions(_ => { })
            .InputOptions(options => options.SetDefaultAndOriginalFlags(mediaProps))
            .OutputOptions(_ => { })
            .Build()
            .Arguments.Should()
            .Be("--default-track-flag 5:1 --original-flag 6:1");
    }

    [Fact]
    public void OtherFlags_KeepTheTrackBesideTheNormalOne() =>
        FindKept(
                NewMediaProps(
                    [
                        ("AC-3", TrackProps.FlagsType.Commentary),
                        ("AAC", TrackProps.FlagsType.None),
                        ("DTS", TrackProps.FlagsType.None),
                    ],
                    [
                        TrackProps.FlagsType.Forced
                            | TrackProps.FlagsType.Default
                            | TrackProps.FlagsType.Original,
                        TrackProps.FlagsType.None,
                        TrackProps.FlagsType.None,
                    ]
                )
            )
            .Should()
            .BeEquivalentTo([1L, 3L, 4L, 5L]);

    [Theory]
    [InlineData("DTS", 6, "AC-3", 2, "Order of PreferredAudioFormats")]
    [InlineData("AC-3", 2, "AC-3", 6, "Most channels")]
    [InlineData("AC-3", 6, "AC-3", 6, "First in the file")]
    public void AudioChoice_LogsTheTracksAndTheReason(
        string firstFormat,
        int firstChannels,
        string secondFormat,
        int secondChannels,
        string reason
    )
    {
        MediaProps mediaProps = NewMediaProps(
            [(firstFormat, TrackProps.FlagsType.None), (secondFormat, TrackProps.FlagsType.None)],
            []
        );
        mediaProps.Audio[0].Channels = firstChannels;
        mediaProps.Audio[1].Channels = secondChannels;

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = FindKept(mediaProps).ToList()
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle()
            .Which.Should()
            .Contain(reason)
            .And.Contain($"{firstFormat}, en, Flags: None, Channels: {firstChannels}")
            .And.Contain($"{secondFormat}, en, Flags: None, Channels: {secondChannels}")
            .And.Contain("name.mkv");
    }

    [Fact]
    public void NoDuplicates_LogsNoChoice()
    {
        MediaProps mediaProps = NewMediaProps(
            [("AC-3", TrackProps.FlagsType.Default), ("DTS", TrackProps.FlagsType.Commentary)],
            [TrackProps.FlagsType.None]
        );

        _ = LogCapture.Capture(() => _ = FindKept(mediaProps).ToList()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, "Only track of its type")]
    [InlineData(true, "Kept track replaces the duplicate")]
    public void DefaultFlagOfARemovedDuplicate_LogsWhereItGoes(bool addCommentary, string reason)
    {
        List<(string Format, TrackProps.FlagsType Flags)> audio =
        [
            ("DTS", TrackProps.FlagsType.Default),
            ("AC-3", TrackProps.FlagsType.None),
        ];
        if (addCommentary)
        {
            audio.Add(("AAC", TrackProps.FlagsType.Commentary));
        }
        MediaProps mediaProps = NewMediaProps(audio, []);

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = FindKept(mediaProps).ToList()
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message => message.StartsWith("Default flag of a removed duplicate"))
            .Which.Should()
            .Contain(reason)
            .And.Contain($"Moved: {addCommentary}");
    }

    [Theory]
    [InlineData("en", "In DefaultLanguage")]
    [InlineData("ko", "Language of the first Default track")]
    public void DefaultAudio_LogsTheLanguageRule(string secondLanguage, string reason)
    {
        MediaProps mediaProps = NewMediaProps(
            [("AC-3", TrackProps.FlagsType.Default), ("DTS", TrackProps.FlagsType.Default)],
            []
        );
        mediaProps.Audio[0].LanguageIetf = "ja";
        mediaProps.Audio[1].LanguageIetf = secondLanguage;

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = ProcessFile.FindRedundantDefaultTracks(mediaProps)
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message => message.StartsWith("Default audio selected"))
            .Which.Should()
            .Contain(reason);
    }

    // Tracks are format:channels, a trailing c marks commentary
    [Theory]
    [InlineData("TrueHD:8,AC-3:6", "1,2")]
    [InlineData("AC-3:6,TrueHD:8", "1,2")]
    [InlineData("TrueHD:8,AC-3:2,AC-3:6,AAC:8", "1,3")]
    [InlineData("TrueHD:8,AAC:2,E-AC-3:6", "1,3")]
    [InlineData("DTS-HD Master Audio:8,DTS:6,AC-3:6", "1,3")]
    [InlineData("DTS-HD Master Audio:8,DTS:6", "1")]
    [InlineData("E-AC-3:6,AC-3:6,AAC:2", "1")]
    [InlineData("TrueHD:8,TrueHD:6,AC-3:2c", "1,3")]
    [InlineData("TrueHD:8", "1")]
    internal void BackupAudio_KeepsOneTrackBesideAFormatNotListed(string tracks, string expected)
    {
        ProcessOptions4 defaults = new();
        defaults.SetDefaults();
        Program.Config.ProcessOptions.PreferredAudioFormats = defaults.PreferredAudioFormats;
        Program.Config.ProcessOptions.BackupAudioFormats = defaults.BackupAudioFormats;

        _ = FindKept(ParseAudio(tracks))
            .Should()
            .BeEquivalentTo(expected.Split(',').Select(long.Parse));
    }

    [Fact]
    public void BackupAudio_EmptyListKeepsOnlyTheBestTrack()
    {
        Program.Config.ProcessOptions.PreferredAudioFormats = ["truehd", "ac-3"];

        _ = FindKept(ParseAudio("TrueHD:8,AC-3:6")).Should().BeEquivalentTo([1L]);
    }

    [Theory]
    [InlineData("AC-3:6", "Only candidate")]
    [InlineData("AAC:8,AC-3:6", "Order of BackupAudioFormats")]
    [InlineData("AC-3:2,AC-3:6", "Most channels")]
    [InlineData("AC-3:6,AC-3:6", "First in the file")]
    public void BackupAudio_LogsBothTracksAndTheReasons(string others, string rule)
    {
        Program.Config.ProcessOptions.PreferredAudioFormats = ["truehd", "ac-3"];
        Program.Config.ProcessOptions.BackupAudioFormats = ["ac-3", "aac"];

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = FindKept(ParseAudio($"TrueHD:8,{others}")).ToList()
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message => message.StartsWith("Backup audio kept"))
            .Which.Should()
            .Contain("Best track is not in BackupAudioFormats")
            .And.Contain(rule)
            .And.Contain("AC-3, en, Flags: None, Channels: 6")
            .And.Contain("TrueHD, en, Flags: None, Channels: 8");
    }

    [Theory]
    [InlineData(1, false, true)]
    [InlineData(2, true, false)]
    public void BackupAudio_KeepsItsDefaultFlag(
        int defaultIndex,
        bool bestExpected,
        bool backupExpected
    )
    {
        Program.Config.ProcessOptions.PreferredAudioFormats = ["truehd", "ac-3"];
        Program.Config.ProcessOptions.BackupAudioFormats = ["ac-3"];
        MediaProps mediaProps = ParseAudio("TrueHD:8,AC-3:6,DTS:6");
        mediaProps.Audio[defaultIndex].Flags = TrackProps.FlagsType.Default;

        _ = FindKept(mediaProps).Should().BeEquivalentTo([1L, 2L]);

        _ = mediaProps
            .Audio[0]
            .Flags.HasFlag(TrackProps.FlagsType.Default)
            .Should()
            .Be(bestExpected);
        _ = mediaProps
            .Audio[1]
            .Flags.HasFlag(TrackProps.FlagsType.Default)
            .Should()
            .Be(backupExpected);
    }

    [Fact]
    public void BackupAudioFormats_MissingGetsTheDefaultAndEmptyStaysEmpty()
    {
        ProcessOptions4 missing = new() { DefaultLanguage = "en" };
        ProcessOptions4 empty = new() { DefaultLanguage = "en", BackupAudioFormats = [] };

        _ = missing.VerifyValues().Should().BeTrue();
        _ = empty.VerifyValues().Should().BeTrue();

        _ = missing.BackupAudioFormats.Should().Equal("ac-3", "e-ac-3", "aac");
        _ = empty.BackupAudioFormats.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void AudioFormats_BlankEntriesAreDroppedWithAWarning(string? blank)
    {
        ProcessOptions4 options = new()
        {
            DefaultLanguage = "en",
            PreferredAudioFormats = ["truehd", blank!, "ac-3"],
            BackupAudioFormats = [blank!, "aac"],
        };

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = options.VerifyValues().Should().BeTrue()
        );

        _ = options.PreferredAudioFormats.Should().Equal("truehd", "ac-3");
        _ = options.BackupAudioFormats.Should().Equal("aac");
        _ = LogCapture
            .Messages(events, LogEventLevel.Warning)
            .Should()
            .HaveCount(2)
            .And.ContainSingle(message => message.Contains("PreferredAudioFormats"))
            .And.ContainSingle(message => message.Contains("BackupAudioFormats"));
    }

    [Fact]
    public void AudioFormats_ListsWithoutBlankEntriesLogNoWarning()
    {
        ProcessOptions4 options = new()
        {
            DefaultLanguage = "en",
            PreferredAudioFormats = ["truehd"],
            BackupAudioFormats = [],
        };

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = options.VerifyValues().Should().BeTrue()
        );

        _ = LogCapture.Messages(events, LogEventLevel.Warning).Should().BeEmpty();
    }

    [Fact]
    public void AudioFormats_SpacesAroundEntriesAreTrimmed()
    {
        ProcessOptions4 options = new()
        {
            DefaultLanguage = "en",
            PreferredAudioFormats = [" truehd atmos ", null!, "ac-3 "],
            BackupAudioFormats = [" aac"],
        };

        _ = options.VerifyValues().Should().BeTrue();

        _ = options.PreferredAudioFormats.Should().Equal("truehd atmos", "ac-3");
        _ = options.BackupAudioFormats.Should().Equal("aac");
    }

    [Fact]
    public void AudioFormats_OnlyBlankEntriesUseTheDefaultBackupList()
    {
        ProcessOptions4 options = new()
        {
            DefaultLanguage = "en",
            PreferredAudioFormats = [""],
            BackupAudioFormats = ["", null!],
        };

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = options.VerifyValues().Should().BeTrue()
        );

        _ = options.PreferredAudioFormats.Should().BeEmpty();
        _ = options.BackupAudioFormats.Should().Equal("ac-3", "e-ac-3", "aac");
        _ = LogCapture
            .Messages(events, LogEventLevel.Warning)
            .Should()
            .ContainSingle(message => message.Contains("using the default list"))
            .Which.Should()
            .Contain("BackupAudioFormats");
    }

    [Theory]
    [InlineData("png,h264", 1, "First that is not cover art")]
    [InlineData("png,mjpeg", 1, "First cover art that is not PNG")]
    [InlineData("h264,h264", 0, "First in the file")]
    internal void MainVideo_GivesTheReason(string formats, int expected, string reason)
    {
        MediaProps mediaProps = new(MediaTool.ToolType.MkvMerge, "name.mkv");
        mediaProps.Video.AddRange(
            formats
                .Split(',')
                .Select(format => new VideoProps(mediaProps) { Format = format, Codec = format })
        );

        (VideoProps video, string actual) = ProcessFile.FindMainVideo(mediaProps.Video);

        _ = video.Should().BeSameAs(mediaProps.Video[expected]);
        _ = actual.Should().Be(reason);
    }

    [Fact]
    public void CommentaryChoice_LogsTheReason()
    {
        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = ProcessFile.FindPreferredAudio(ParseAudio("AC-3:2c,DTS:6").Audio)
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message => message.StartsWith("Preferred audio selected"))
            .Which.Should()
            .Contain("Main track before an alternate one");
    }

    // Every letter but I is a text format, and I is an image format
    private static MediaProps NewSubtitles(string kinds, string language)
    {
        MediaProps mediaProps = new(MediaTool.ToolType.MkvMerge, "name.mkv");
        mediaProps.Subtitle.AddRange(
            kinds.Select(
                (kind, index) =>
                    new SubtitleProps(mediaProps)
                    {
                        Number = index + 1,
                        LanguageIetf = language,
                        Codec = kind switch
                        {
                            'T' => "S_TEXT/UTF8",
                            'W' => "S_TEXT/WEBVTT",
                            'B' => "S_HDMV/TEXTST",
                            'K' => "S_KATE",
                            'S' => "S_SSA",
                            'A' => "S_ASS",
                            _ => "S_HDMV/PGS",
                        },
                    }
            )
        );
        return mediaProps;
    }

    [Theory]
    [InlineData("TT", "zh", new[] { 1L, 2L })]
    [InlineData("II", "zh", new[] { 1L, 2L })]
    [InlineData("TT", "zh-cmn", new[] { 1L, 2L })]
    [InlineData("TT", "zh-HK", new[] { 1L, 2L })]
    [InlineData("TT", "sr", new[] { 1L, 2L })]
    [InlineData("TW", "zh", new[] { 1L, 2L })]
    [InlineData("TB", "zh", new[] { 1L, 2L })]
    [InlineData("TK", "zh", new[] { 1L, 2L })]
    [InlineData("TS", "zh", new[] { 1L, 2L })]
    [InlineData("TA", "zh", new[] { 1L, 2L })]
    [InlineData("TI", "zh", new[] { 1L })]
    [InlineData("IT", "zh", new[] { 1L })]
    [InlineData("ITT", "zh", new[] { 1L, 2L, 3L })]
    [InlineData("TITI", "zh", new[] { 1L, 2L, 3L, 4L })]
    [InlineData("ITT", "en", new[] { 1L })]
    [InlineData("TT", "zh-Hans", new[] { 1L })]
    [InlineData("TT", "en", new[] { 1L })]
    [InlineData("TT", "pt-BR", new[] { 1L })]
    [InlineData("TT", "und", new[] { 1L })]
    public void Subtitles_WithoutAStatedScriptAreNotDuplicates(
        string kinds,
        string language,
        long[] expected
    ) => FindKept(NewSubtitles(kinds, language)).Should().Equal(expected);

    [Theory]
    [InlineData("TI", new[] { 1L })]
    [InlineData("TT", new[] { 2L })]
    public void Subtitles_WithoutAStatedScriptKeepTheDefaultFlag(string kinds, long[] expected)
    {
        MediaProps mediaProps = NewSubtitles(kinds, "zh");
        mediaProps.Subtitle.AddRange(NewSubtitles("T", "en").Subtitle);
        mediaProps.Subtitle[1].Flags = TrackProps.FlagsType.Default;

        IEnumerable<long> withDefault = ProcessFile
            .FindDuplicateTracks(mediaProps)
            .Selected.Subtitle.Where(track => track.Flags.HasFlag(TrackProps.FlagsType.Default))
            .Select(track => track.Number);

        _ = withDefault.Should().Equal(expected);
    }

    [Theory]
    [InlineData("zh", "Subtitle tracks kept", "Script not stated")]
    [InlineData("zh-Hant", "First track selected", "First in the file")]
    public void SubtitlesOfOneKind_LogTheReason(string language, string line, string reason)
    {
        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = FindKept(NewSubtitles("TT", language)).ToList()
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith(line)
            .And.Contain(reason);
    }

    [Theory]
    [InlineData(TrackProps.FlagsType.None, 0)]
    [InlineData(TrackProps.FlagsType.Forced, 1)]
    internal void SubtitleChoice_LogsTheFirstAndTheFlaggedTracks(
        TrackProps.FlagsType thirdFlags,
        int flaggedLines
    )
    {
        MediaProps mediaProps = NewMediaProps(
            [("AC-3", TrackProps.FlagsType.Commentary), ("AC-3", TrackProps.FlagsType.None)],
            [TrackProps.FlagsType.None, TrackProps.FlagsType.None, thirdFlags]
        );

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = FindKept(mediaProps).ToList()
        );
        List<string> messages = [.. LogCapture.Messages(events, LogEventLevel.Information)];

        _ = messages
            .Should()
            .ContainSingle(message => message.StartsWith("First track selected"))
            .Which.Should()
            .Contain("First in the file");
        List<string> flagged = messages.FindAll(message =>
            message.StartsWith("Flagged tracks kept", StringComparison.Ordinal)
        );
        _ = flagged.Should().HaveCount(flaggedLines);
        // The only other audio track had no competition, so its commentary is not listed
        _ = flagged.Should().OnlyContain(message => !message.Contains("Commentary"));
    }

    [Theory]
    [InlineData(1, "Default flag not needed", "Only track of its type")]
    [InlineData(2, "No Default flag kept", "Several subtitle tracks are Default")]
    public void ClearedSubtitleDefaults_LogTheReason(int count, string line, string reason)
    {
        MediaProps mediaProps = NewMediaProps(
            [],
            Enumerable.Repeat(TrackProps.FlagsType.Default, count)
        );

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            _ = ProcessFile.FindRedundantDefaultTracks(mediaProps)
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message => message.StartsWith(line))
            .Which.Should()
            .Contain(reason);
    }

    private static MediaProps ParseAudio(string tracks)
    {
        string[] trackList = tracks.Split(',');
        MediaProps mediaProps = NewMediaProps(
            trackList.Select(track =>
                (
                    track.Split(':')[0],
                    track.EndsWith('c', StringComparison.Ordinal)
                        ? TrackProps.FlagsType.Commentary
                        : TrackProps.FlagsType.None
                )
            ),
            []
        );
        for (int i = 0; i < trackList.Length; i++)
        {
            mediaProps.Audio[i].Channels = int.Parse(
                trackList[i].Split(':')[1].TrimEnd('c'),
                System.Globalization.CultureInfo.InvariantCulture
            );
        }
        return mediaProps;
    }
}
