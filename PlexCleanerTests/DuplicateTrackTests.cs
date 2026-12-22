using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class DuplicateTrackTests : IDisposable
{
    private readonly HashSet<string> _preferredAudioFormats = Program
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
}
