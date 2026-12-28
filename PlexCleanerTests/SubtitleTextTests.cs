using System.Text;
using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

public class SubtitleTextTests
{
    [Theory]
    [InlineData(new byte[] { }, (int)SubtitleEncoding.Utf8)]
    [InlineData(new byte[] { 0x41, 0x20, 0x42 }, (int)SubtitleEncoding.Utf8)]
    [InlineData(new byte[] { 0xC2, 0xB6, 0x20, 0xE2, 0x99, 0xAA }, (int)SubtitleEncoding.Utf8)]
    [InlineData(new byte[] { 0xB6, 0x20, 0x41, 0x20, 0xB6 }, (int)SubtitleEncoding.Windows1252)]
    [InlineData(new byte[] { 0x41, 0xE9 }, (int)SubtitleEncoding.Windows1252)]
    [InlineData(new byte[] { 0xB6, 0x81 }, (int)SubtitleEncoding.UndefinedByte)]
    [InlineData(new byte[] { 0xB6, 0x20, 0x8D }, (int)SubtitleEncoding.UndefinedByte)]
    [InlineData(new byte[] { 0x8F, 0x20 }, (int)SubtitleEncoding.UndefinedByte)]
    [InlineData(new byte[] { 0x90, 0x20 }, (int)SubtitleEncoding.UndefinedByte)]
    [InlineData(new byte[] { 0x9D, 0x20 }, (int)SubtitleEncoding.UndefinedByte)]
    [InlineData(new byte[] { 0xC2, 0xB6, 0x20, 0xB6 }, (int)SubtitleEncoding.Mixed)]
    public void Classify_Bytes_ReturnsTheEncoding(byte[] text, int expected) =>
        _ = SubtitleText.Classify(text).Should().Be((SubtitleEncoding)expected);

    [Fact]
    public void HasReplacementCharacter_FindsTheEncodedCharacter()
    {
        _ = SubtitleText
            .HasReplacementCharacter(Encoding.UTF8.GetBytes("a \uFFFD b"))
            .Should()
            .BeTrue();
        _ = SubtitleText
            .HasReplacementCharacter(Encoding.UTF8.GetBytes("a \u00B6 b"))
            .Should()
            .BeFalse();
    }

    [Theory]
    [InlineData("en", true)]
    [InlineData("en-US", true)]
    [InlineData("fr", true)]
    [InlineData("de", true)]
    [InlineData("es-419", true)]
    [InlineData("it", true)]
    [InlineData("pt-BR", true)]
    [InlineData("nl", true)]
    [InlineData("sv", true)]
    [InlineData("da", true)]
    [InlineData("no", true)]
    [InlineData("nb", true)]
    [InlineData("nn", true)]
    [InlineData("fi", true)]
    [InlineData("is", true)]
    [InlineData("ca", true)]
    [InlineData("gl", true)]
    [InlineData("eu", true)]
    [InlineData("af", true)]
    [InlineData("ru", false)]
    [InlineData("el", false)]
    [InlineData("pl", false)]
    [InlineData("tr", false)]
    [InlineData("zh", false)]
    [InlineData("zxx", false)]
    [InlineData("und", true)]
    [InlineData("", true)]
    public void IsWindows1252Language_DefaultEnglish_MatchesTheList(
        string language,
        bool expected
    ) => _ = SubtitleText.IsWindows1252Language(language).Should().Be(expected);

    [Theory]
    [InlineData("S_VOBSUB", "VobSub", true)]
    [InlineData("S_HDMV/PGS", "HDMV PGS", true)]
    [InlineData("S_DVBSUB", "DVBSUB", true)]
    [InlineData("S_IMAGE/BMP", "BMP", true)]
    [InlineData("unknown", "VobSub", true)]
    [InlineData("unknown", "Timed Text", false)]
    [InlineData("S_TEXT/UTF8", "SubRip/SRT", false)]
    [InlineData("S_KATE", "Kate", false)]
    public void IsImage_OnlyForAKnownImageTrack(string codec, string format, bool expected) =>
        _ = new SubtitleProps(new MediaProps(MediaTool.ToolType.MkvMerge, "name.mkv"))
        {
            Codec = codec,
            Format = format,
        }
            .IsImage.Should()
            .Be(expected);

    [Fact]
    public void ConvertSubtitlesCommand_NamesTheCharSetOfEachTrack() =>
        _ = MkvMerge
            .Tool.GetConvertSubtitlesCommand("mkvmerge", "in.mkv", "out.tmp13", [2, 3], null)
            .Arguments.Should()
            .EndWith(
                "--no-buttons --sub-charset 2:WINDOWS-1252 --sub-charset 3:WINDOWS-1252 =in.mkv --output out.tmp13"
            );

    [Fact]
    public void ConvertSubtitlesCommand_DroppedTrack_SelectsTheOthersWithTheirFlags()
    {
        MediaProps keep = new(MediaTool.ToolType.MkvMerge, "in.mkv");
        keep.Subtitle.Add(
            new SubtitleProps(keep)
            {
                Id = 2,
                Flags = TrackProps.FlagsType.Default | TrackProps.FlagsType.Original,
            }
        );

        _ = MkvMerge
            .Tool.GetConvertSubtitlesCommand("mkvmerge", "in.mkv", "out.tmp13", [2], keep)
            .Arguments.Should()
            .Contain(
                "--sub-charset 2:WINDOWS-1252 --no-video --no-audio --subtitle-tracks 2 --default-track-flag 2:1 --original-flag 2:1 =in.mkv"
            );
    }

    [Theory]
    [InlineData("ass", "srt", true)]
    [InlineData("subrip", "ssa", true)]
    [InlineData("subrip", "srt", false)]
    public void GetOtherDecoderNames_NamesTheDecoderThatFfProbeLogs(
        string format,
        string decoder,
        bool other
    ) =>
        _ = FfMpeg
            .GetOtherDecoderNames(format, ["ass", "subrip"])
            .Contains(decoder)
            .Should()
            .Be(other);

    [Fact]
    public void ReadSubtitleCommand_CopiesThePacketsAsStored() =>
        _ = FfMpeg
            .Tool.GetReadSubtitleCommand("ffmpeg", "in.mkv", 1)
            .Arguments.Should()
            .EndWith("-i in.mkv -map 0:s:1 -c copy -f data pipe:1")
            .And.StartWith("-nostdin -loglevel level+warning ");
}
