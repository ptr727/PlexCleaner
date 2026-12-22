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

    public DuplicateTrackTests() =>
        Program.Config.ProcessOptions.PreferredAudioFormats = ["ac-3", "dts"];

    public void Dispose() =>
        Program.Config.ProcessOptions.PreferredAudioFormats = _preferredAudioFormats;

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
    public void DefaultFlag_DoesNotChangeTheKeptTracks(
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
    public void KeptTrack_TakesOverTheDefaultFlagBesideAnotherTrack(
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
    [InlineData("TrueHD Atmos,truehd", "TrueHD", 2)]
    [InlineData("truehd,ac-3", "TrueHD Atmos", 2)]
    [InlineData("dts,ac-3", "DTS:X", 2)]
    [InlineData("dts,ac-3,dts-hd master audio", "DTS-HD Master Audio", 1)]
    [InlineData("dts,ac-3", "E-AC-3", 1)]
    [InlineData("dts", "FLAC", 1)]
    public void PreferredAudio_RanksByTheLongestMatchingEntry(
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
    public void Remux_SetsTheDefaultFlagByTrackId()
    {
        MediaProps mediaProps = NewMediaProps(
            [("AC-3", TrackProps.FlagsType.Default), ("DTS", TrackProps.FlagsType.None)],
            []
        );
        mediaProps.Audio[0].Id = 5;
        mediaProps.Audio[1].Id = 6;

        _ = MkvMerge
            .Builder.Create("mkvmerge")
            .GlobalOptions(_ => { })
            .InputOptions(options => options.SetDefaultFlags(mediaProps))
            .OutputOptions(_ => { })
            .Build()
            .Arguments.Should()
            .Be("--default-track-flag 5:1");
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
                        TrackProps.FlagsType.Forced | TrackProps.FlagsType.Default,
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
            .ContainSingle()
            .Which.Should()
            .Contain(reason);
    }
}
