using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

public class VerifyClassifierTests
{
    [Fact]
    public void Classify_EmptyStderr_ReturnsClean()
    {
        _ = VerifyClassifier.Classify(string.Empty).Should().Be(VerifyResult.Clean);
        _ = VerifyClassifier.Classify("   \n  ").Should().Be(VerifyResult.Clean);
    }

    [Fact]
    public void Classify_OnlyDtsMuxerWarnings_ReturnsTimestampOnly()
    {
        string stderr =
            "[null @ 0x1] Application provided invalid, non monotonically increasing dts to muxer in stream 1: 8 >= 8\n"
            + "[null @ 0x1] Application provided invalid, non monotonically increasing dts to muxer in stream 1: 12 >= 12\n";
        _ = VerifyClassifier.Classify(stderr).Should().Be(VerifyResult.TimestampOnly);
    }

    [Fact]
    public void Classify_DtsWarningFollowedByRepeatMarker_ReturnsTimestampOnly()
    {
        // ffmpeg collapses consecutive identical DTS warnings, the repeat marker must not fail the file
        string stderr =
            "[null @ 0x1] Application provided invalid, non monotonically increasing dts to muxer in stream 1: 8 >= 8\n"
            + "    Last message repeated 1 times\n";
        _ = VerifyClassifier.Classify(stderr).Should().Be(VerifyResult.TimestampOnly);
    }

    [Fact]
    public void Summary_NoJudgedLine_IsTheLastIgnoredLine()
    {
        VerifyClassifier.Accumulator accumulator = new(VerifyResult.SubtitleError);
        accumulator.Add("[matroska @ 0x1] first");
        accumulator.Add("[matroska @ 0x1] second");
        _ = accumulator.Result.Should().Be(VerifyResult.Clean);
        _ = accumulator.Summary.Should().Be("[matroska @ 0x1] second");

        accumulator.Add("[pgssub @ 0x1] damaged");
        _ = accumulator.Summary.Should().Be("[pgssub @ 0x1] damaged");
    }

    [Theory]
    [InlineData("[matroska @ 0x1] Invalid data found when processing input")]
    [InlineData("[h264 @ 0x1] error while decoding MB 10 20")]
    [InlineData("[NULL @ 0x1] Invalid NAL unit size (-1148261185 > 8772).")]
    [InlineData("[truehd @ 0x1] Substream 1 checksum failed.")]
    public void Classify_DecodeError_ReturnsDecodeError(string stderr) =>
        VerifyClassifier.Classify(stderr).Should().Be(VerifyResult.DecodeError);

    [Fact]
    public void Classify_DecodeErrorMixedWithDtsWarning_ReturnsDecodeError()
    {
        string stderr =
            "[null @ 0x1] Application provided invalid, non monotonically increasing dts to muxer in stream 1: 8 >= 8\n"
            + "[h264 @ 0x1] error while decoding MB 3 4\n";
        _ = VerifyClassifier.Classify(stderr).Should().Be(VerifyResult.DecodeError);
    }

    [Fact]
    public void Classify_UnrecognizedStderr_ReturnsDecodeError() =>
        // Fail closed on anything not explicitly benign
        VerifyClassifier
            .Classify("[mystery @ 0x1] some unexpected diagnostic line")
            .Should()
            .Be(VerifyResult.DecodeError);

    [Fact]
    public void Accumulator_RepeatedErrorType_DedupedToUniqueLines()
    {
        // Lines differing only by pointer address or numbers collapse to one entry, distinct types do not
        VerifyClassifier.Accumulator accumulator = new();
        accumulator.Add("[h264 @ 0x5f38] Invalid NAL unit size (55981 > 100)");
        accumulator.Add("[h264 @ 0x5f38] Invalid NAL unit size (2183 > 90)");
        accumulator.Add("[aac @ 0x62] Prediction is not allowed in AAC-LC");

        _ = accumulator.Result.Should().Be(VerifyResult.DecodeError);
        _ = accumulator.Errors.Should().HaveCount(2);
        _ = accumulator
            .Errors[0]
            .Should()
            .Be("[h264 @ 0x5f38] Invalid NAL unit size (55981 > 100)");
        _ = accumulator.Errors[1].Should().Be("[aac @ 0x62] Prediction is not allowed in AAC-LC");
    }

    [Theory]
    [InlineData("[pgssub @ 0x5f38] Unknown subtitle segment type 0x78, length 55981", true)]
    [InlineData("[subrip @ 0x5f38] Invalid UTF-8 in decoded subtitles text", true)]
    [InlineData("[subviewer1 @ 0x5f38] Invalid UTF-8 in decoded subtitles text", true)]
    [InlineData("[matroska,webm @ 0x5f38] Element at 0x1 exceeds its master element", false)]
    [InlineData("[ac3 @ 0x5f38] expacc 125 is out-of-range", false)]
    public void Accumulator_SubtitleDecoderLine_FailsOnlyTheSubtitleVerify(
        string line,
        bool subtitle
    )
    {
        VerifyClassifier.Accumulator media = new();
        media.Add(line);
        VerifyClassifier.Accumulator subtitles = new(VerifyResult.SubtitleError);
        subtitles.Add(line);

        _ = media.Result.Should().Be(subtitle ? VerifyResult.Clean : VerifyResult.DecodeError);
        _ = subtitles
            .Result.Should()
            .Be(subtitle ? VerifyResult.SubtitleError : VerifyResult.Clean);
    }

    [Theory]
    [InlineData("[srt @ 0x5f38] Cannot find color 'rgba(255,255,255,255)'")]
    [InlineData("[subrip @ 0x5f38] Invalid 0xRRGGBB[AA] color string: '#12345'")]
    [InlineData("[srt @ 0x5f38] Invalid alpha value specifier 'half' in 'white@half'")]
    public void Accumulator_UnknownSubtitleColor_IsNotDamage(string line)
    {
        VerifyClassifier.Accumulator subtitles = new(VerifyResult.SubtitleError);
        subtitles.Add(line);
        subtitles.Add("    Last message repeated 809 times");

        _ = subtitles.Result.Should().Be(VerifyResult.Clean);

        subtitles.Add("[srt @ 0x5f38] Invalid UTF-8 in decoded subtitles text");

        _ = subtitles.Result.Should().Be(VerifyResult.SubtitleError);
        _ = subtitles
            .Errors.Should()
            .Equal("[srt @ 0x5f38] Invalid UTF-8 in decoded subtitles text");
    }

    [Theory]
    [InlineData("mlp")]
    [InlineData("truehd")]
    public void Accumulator_RejectedTrueHdBlock_IsDamageOnlyWithTheLosslessCheck(string decoder)
    {
        string rejected = $"[{decoder} @ 0x5f38] quant_step_size larger than huff_lsbs";
        VerifyClassifier.Accumulator media = new();
        media.Add($"[{decoder} @ 0x5f38] [error] quant_step_size larger than huff_lsbs");
        media.Add("    Last message repeated 12 times");
        media.Add("[out#0/null @ 0x5f38] [info] video:1kB audio:2kB");

        _ = media.Result.Should().Be(VerifyResult.Clean);
        _ = media.Summary.Should().Be(rejected);

        media.Add(
            $"[{decoder} @ 0x5f38] [warning] Lossless check failed - expected 58, calculated 7d."
        );

        _ = media.Result.Should().Be(VerifyResult.DecodeError);
        _ = media.Errors.Should().Equal(rejected);
    }

    [Fact]
    public void Accumulator_RejectedTrueHdBlock_HidesNoOtherError()
    {
        VerifyClassifier.Accumulator media = new();
        media.Add("[truehd @ 0x5f38] [error] quant_step_size larger than huff_lsbs");
        media.Add("[truehd @ 0x5f38] [error] Substream 1 checksum failed.");

        _ = media.Result.Should().Be(VerifyResult.DecodeError);
        _ = media.Errors.Should().Equal("[truehd @ 0x5f38] Substream 1 checksum failed.");
    }

    [Fact]
    public void Accumulator_RejectedTrueHdBlock_NeedsALaterWarningOfItsOwnDecoder()
    {
        VerifyClassifier.Accumulator media = new();
        media.Add(
            "[truehd @ 0x5f38] [warning] Lossless check failed - expected 58, calculated 7d."
        );
        media.Add("[truehd @ 0x5f38] [error] quant_step_size larger than huff_lsbs");
        media.Add(
            "[truehd @ 0x6a10] [warning] Lossless check failed - expected 58, calculated 7d."
        );

        _ = media.Result.Should().Be(VerifyResult.Clean);

        media.Add(
            "[truehd @ 0x5f38] [warning] Lossless check failed - expected 58, calculated 7d."
        );

        _ = media.Result.Should().Be(VerifyResult.DecodeError);
    }

    [Fact]
    public void Accumulator_LosslessWarningAlone_IsNotJudged()
    {
        VerifyClassifier.Accumulator media = new();
        media.Add(
            "[truehd @ 0x5f38] [warning] Lossless check failed - expected 58, calculated 7d."
        );

        _ = media.Result.Should().Be(VerifyResult.Clean);
    }

    [Theory]
    [InlineData("[matroska,webm @ 0x55ce] [error] File ended prematurely", true)]
    [InlineData(
        "[matroska,webm @ 0x55ce] [error] 0x00 at pos 48247280 (0x2e031f0) invalid as first byte of an EBML number",
        true
    )]
    [InlineData(
        "[mov,mp4,m4a,3gp,3g2,mj2 @ 0x55ce] [error] stream 0, offset 0x150: partial file",
        true
    )]
    [InlineData("[h264 @ 0x5f38] Invalid NAL unit size (0 > 8772).", false)]
    [InlineData("[ac3 @ 0x5f38] expacc 125 is out-of-range", false)]
    [InlineData("[matroska,webm @ 0x55ce] [error] Read error", true)]
    [InlineData(
        "[matroska,webm @ 0x55ce] [error] Element at 0x5 ending at 0x9 exceeds containing master element ending at 0x7",
        true
    )]
    [InlineData("[mov,mp4,m4a,3gp,3g2,mj2 @ 0x55ce] [error] moov atom not found", true)]
    [InlineData(
        "[matroska,webm @ 0x55ce] [error] 0x00 at pos 4711 (0x1267) invalid as first byte of an EBML number",
        true
    )]
    [InlineData(
        "[matroska,webm @ 0x55ce] [error] Length 5 indicated by an EBML number's first byte 0x0a at pos 35 (0x23) exceeds max length 4.",
        false
    )]
    [InlineData(
        "[matroska,webm @ 0x55ce] [error] 0x00 at pos 0 (0x0) invalid as first byte of an EBML number",
        true
    )]
    [InlineData(
        "[mov,mp4,m4a,3gp,3g2,mj2 @ 0x55ce] [warning] Packet corrupt (stream = 0, dts = 36352).",
        true
    )]
    [InlineData(
        "[matroska,webm @ 0x55ce] [warning] Found unknown-length element 0x1 other than a cluster at 0x2.",
        false
    )]
    [InlineData("[matroska,webm @ 0x55ce] [error] Duplicate element", false)]
    [InlineData("[in#0 @ 0x55ce] [error] Duplicate element", false)]
    [InlineData("[in#0/matroska,webm @ 0x55ce] [error] File ended prematurely", true)]
    [InlineData("[in#0/matroska,webm @ 0x55ce] [error] Read error", true)]
    [InlineData(
        "[in#0/matroska,webm @ 0x55ce] [error] Element at 0x1 ending at 0x9 exceeds containing master element ending at 0x8",
        true
    )]
    [InlineData("[h264 @ 0x55ce] [error] error while decoding MB 0 12, bytestream 3189", false)]
    [InlineData("[matroska,webm @ 0x55ce] [error] incomplete attachment", false)]
    [InlineData(
        "[mov,mp4,m4a,3gp,3g2,mj2 @ 0x55ce] [error] Referenced QT chapter track not found",
        false
    )]
    [InlineData("name.avi: Invalid data found when processing input", false)]
    public void Accumulator_Container_JudgesOnlyDemuxerLines(string line, bool damaged)
    {
        VerifyClassifier.Accumulator container = new(VerifyResult.ContainerError);
        container.Add(line);
        _ = container
            .Result.Should()
            .Be(damaged ? VerifyResult.ContainerError : VerifyResult.Clean);
    }

    [Theory]
    [InlineData("[h264 @ 0x5f38] mmco: unref short failure", false)]
    [InlineData("[ac3 @ 0x5f38] expacc 125 is out-of-range", true)]
    [InlineData("[NULL @ 0x5f38] Invalid NAL unit size (0 > 8772).", true)]
    [InlineData(
        "[vist#0:0/h264 @ 0x5f38] [dec:h264 @ 0x5f39] Error submitting packet to decoder",
        true
    )]
    [InlineData("Error while decoding h264 @ 0x5f38", true)]
    public void Accumulator_IgnoredDecoder_IgnoresOnlyItsOwnLines(string line, bool damaged)
    {
        VerifyClassifier.Accumulator accumulator = new(
            ignoredDecoders: new HashSet<string> { "h264" }
        );
        accumulator.Add(line);
        _ = accumulator.Result.Should().Be(damaged ? VerifyResult.DecodeError : VerifyResult.Clean);
    }

    [Theory]
    [InlineData("ac3", "h264 ac3", "h264")]
    [InlineData("ac3", "h264 ac3 ac3", "h264")]
    [InlineData("h264", "h264 dts mp3", "dts dca mp3 mp3float")]
    [InlineData("dts", "h264 dts dts", "h264")]
    [InlineData("eac3", "av1 eac3 ac3", "av1 libdav1d libaom-av1 ac3")]
    public void GetOtherDecoderNames_LeavesOutTheCheckedTrack(
        string format,
        string allFormats,
        string expected
    )
    {
        ArgumentNullException.ThrowIfNull(allFormats);
        ArgumentNullException.ThrowIfNull(expected);

        _ = FfMpeg
            .GetOtherDecoderNames(format, allFormats.Split(' '))
            .Should()
            .BeEquivalentTo(expected.Split(' '));
    }

    [Fact]
    public void Accumulator_DifferentCodecSameMessage_NotDeduped()
    {
        // Digits inside a codec identifier must not be masked, so distinct codecs stay separate
        VerifyClassifier.Accumulator accumulator = new();
        accumulator.Add("[h264 @ 0x1] error while decoding MB 3 4");
        accumulator.Add("[h265 @ 0x2] error while decoding MB 3 4");

        _ = accumulator.Errors.Should().HaveCount(2);
    }

    [Theory]
    [InlineData((int)VerifyResult.ContainerError, false, true)]
    [InlineData((int)VerifyResult.SubtitleError, true, true)]
    [InlineData((int)VerifyResult.SubtitleError, false, false)]
    [InlineData((int)VerifyResult.DecodeError, false, false)]
    public void Accumulator_UnreadableContainer_PassesOnlyWhereSomethingElseJudges(
        int failure,
        bool beforeRemux,
        bool unknown
    )
    {
        VerifyClassifier.Accumulator accumulator = new(
            (VerifyResult)failure,
            beforeRemux: beforeRemux
        );
        accumulator.Add("name.avi: Invalid data found when processing input");

        _ = accumulator.IsUnknownContainer.Should().Be(unknown);
    }
}
