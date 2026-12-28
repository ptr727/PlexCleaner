using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public class VerifyConcealmentTests
{
    // FFmpeg's own wording, so a parser that stops matching it must fail these tests.
    private const string Concealing =
        "[h264 @ 0x1] [info] concealing 6022 DC, 6022 AC, 6022 MV errors in B frame";

    private static VerifyClassifier.Accumulator Read(
        VerifyClassifier.Accumulator accumulator,
        params string[] lines
    )
    {
        foreach (string line in lines)
        {
            accumulator.Add(line);
        }
        return accumulator;
    }

    private static VerifyClassifier.Accumulator Read(params string[] lines) =>
        Read(new VerifyClassifier.Accumulator(), lines);

    [Theory]
    [InlineData("info")]
    [InlineData("warning")]
    [InlineData("verbose")]
    public void FfMpegConcealingWording_AtAnyLevel_IsDamage(string level)
    {
        VerifyClassifier.Accumulator accumulator = Read(
            $"[h264 @ 0x1] [{level}] concealing 12 DC, 12 AC, 12 MV errors in I frame"
        );

        _ = accumulator.Result.Should().Be(VerifyResult.DecodeError);
        _ = accumulator
            .Errors.Should()
            .Equal("[h264 @ 0x1] concealing 12 DC, 12 AC, 12 MV errors in I frame");
        _ = accumulator.Damage.ConcealingDecoders.Should().Equal("h264");
    }

    [Theory]
    [InlineData("error")]
    [InlineData("fatal")]
    [InlineData("panic")]
    public void ErrorLevelLine_IsDamageWithoutItsTag(string level)
    {
        VerifyClassifier.Accumulator accumulator = Read(
            $"[h264 @ 0x1] [{level}] error while decoding MB 1 2",
            $"[{level}] Conversion failed!"
        );

        _ = accumulator.Result.Should().Be(VerifyResult.DecodeError);
        _ = accumulator
            .Errors.Should()
            .Equal("[h264 @ 0x1] error while decoding MB 1 2", "Conversion failed!");
    }

    [Fact]
    public void InfoAndWarningLines_AreNeitherDamageNorSummary()
    {
        VerifyClassifier.Accumulator accumulator = Read(
            "[info] Input #0, matroska,webm, from 'media.mkv':",
            "[info]   Metadata:",
            "[info]     title           : concealing 1 DC, 1 AC, 1 MV errors",
            "a title that continues onto a line with no level tag",
            "[matroska,webm @ 0x1] [warning] Could not find codec parameters",
            "[null @ 0x1] [warning] Application provided invalid, non monotonically increasing dts to muxer in stream 1: 8 >= 8",
            "    Last message repeated 1 times",
            "[vist#0:0/h264 @ 0x1] [dec:h264 @ 0x2] [warning] corrupt decoded frame",
            "[out#0/null @ 0x1] [info] video:1kB audio:2kB subtitle:0kB"
        );

        _ = accumulator.Result.Should().Be(VerifyResult.Clean);
        _ = accumulator.Summary.Should().BeEmpty();
        _ = accumulator.Damage.Streams.Should().BeEmpty();
        _ = accumulator.Damage.ConcealingDecoders.Should().BeEmpty();
    }

    [Fact]
    public void UntaggedLine_AfterAnErrorLine_IsDamage()
    {
        VerifyClassifier.Accumulator accumulator = Read(
            "[info] Stream mapping:",
            "[h264 @ 0x1] [error] first",
            "second"
        );

        _ = accumulator.Errors.Should().Equal("[h264 @ 0x1] first", "second");
    }

    [Fact]
    public void TaggedDtsError_IsTimestampOnly() =>
        _ = Read(
            "[null @ 0x1] [error] Application provided invalid, non monotonically increasing dts to muxer in stream 1: 8 >= 8",
            "[out#0/null @ 0x1] [info] video:1kB"
        )
            .Result.Should()
            .Be(VerifyResult.TimestampOnly);

    [Fact]
    public void ConcealingLine_OfADecoderThatOnlyOtherTracksUse_IsIgnored() =>
        _ = Read(
            new VerifyClassifier.Accumulator(
                VerifyResult.DecodeError,
                FfMpeg.GetOtherDecoderNames("ac3", ["h264", "ac3"])
            ),
            Concealing
        )
            .Result.Should()
            .Be(VerifyResult.Clean);

    private static MediaProps CreateMedia(string videoFormats, string audioFormats)
    {
        MediaProps mediaProps = new(MediaTool.ToolType.FfProbe, "media.mkv");
        long id = 0;
        foreach (string format in videoFormats.Split(','))
        {
            mediaProps.Video.Add(new VideoProps(mediaProps) { Format = format, Id = id++ });
        }
        foreach (string format in audioFormats.Split(','))
        {
            mediaProps.Audio.Add(new AudioProps(mediaProps) { Format = format, Id = id++ });
        }
        return mediaProps;
    }

    private static long[] SelectedIds(MediaProps mediaProps, params string[] lines) =>
        [
            .. ProcessFile
                .SelectDamagedTracks(mediaProps, new HashSet<TrackProps>(), Read(lines).Damage)
                .Selected.GetTrackList()
                .Select(item => item.Id),
        ];

    [Theory]
    [InlineData(
        "[vist#0:0/h264 @ 0x1] [dec:h264 @ 0x2] [fatal] corrupt decoded frame",
        new long[] { 0 }
    )]
    [InlineData(
        "[aist#0:1/ac3 @ 0x1] [dec:ac3 @ 0x2] [error] Error submitting packet to decoder",
        new long[] { 1 }
    )]
    [InlineData(Concealing, new long[] { 0 })]
    // An output stream index is not an input stream index, and nothing named keeps the fallback
    [InlineData("[vost#0:0/wrapped_avframe @ 0x1] [error] Task failed", new long[0])]
    [InlineData("[h264 @ 0x1] [error] error while decoding MB 1 2", new long[0])]
    public void SelectDamagedTracks_SelectsTheNamedTrack(string line, long[] expected) =>
        _ = SelectedIds(CreateMedia("h264", "ac3,ac3"), line).Should().Equal(expected);

    [Fact]
    public void SelectDamagedTracks_ConcealingDecoderOfTwoTracks_NamesNeither() =>
        _ = SelectedIds(CreateMedia("h264,h264", "ac3"), Concealing).Should().BeEmpty();

    [Fact]
    public void SelectDamagedTracks_NamedTrackAndFailedTrack_AreBothSelected()
    {
        MediaProps mediaProps = CreateMedia("h264", "ac3,ac3");

        SelectMediaProps selected = ProcessFile.SelectDamagedTracks(
            mediaProps,
            new HashSet<TrackProps> { mediaProps.Audio[1] },
            Read(Concealing).Damage
        );

        _ = selected.Selected.GetTrackList().Select(item => item.Id).Should().Equal(0L, 2L);
        _ = selected.NotSelected.GetTrackList().Select(item => item.Id).Should().Equal(1L);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Verify_ConcealingLineAndCleanExit_IsDamage(bool wholeFile)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake FfMpeg is a shell script");
        string directory = Directory.CreateTempSubdirectory().FullName;
        ToolsOptions1 toolsOptions = Program.Config.ToolsOptions;
        try
        {
            Program.Config.ToolsOptions = new ToolsOptions1
            {
                UseSystem = false,
                RootRelative = false,
                RootPath = directory,
            };
            FakeTools.WriteScript(
                Tools.FfMpeg.GetToolPath(),
                $"echo '{Concealing}' >&2\nexit 0\n",
                true
            );
            MediaProps mediaProps = CreateMedia("h264", "ac3");

            VerifyResult verifyResult = wholeFile
                ? (
                    await Tools.FfMpeg.VerifyMediaAsync(
                        "media.mkv",
                        1,
                        CancellationToken.None,
                        TestContext.Current.CancellationToken
                    )
                ).Result
                : await Tools.FfMpeg.VerifyTrackAsync(
                    "media.mkv",
                    mediaProps.Video[0],
                    [mediaProps.Video[0], mediaProps.Audio[0]],
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                );

            _ = verifyResult.Should().Be(VerifyResult.DecodeError);
        }
        finally
        {
            Program.Config.ToolsOptions = toolsOptions;
            Directory.Delete(directory, true);
        }
    }
}
