using System.Text.Json.Nodes;
using AwesomeAssertions;
using Xunit;
using ConfigFileJsonSchema = PlexCleaner.ConfigFileJsonSchema4;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class SettingsValuesTests : SamplesFixture
{
    private static ConfigFileJsonSchema NewConfig()
    {
        ConfigFileJsonSchema config = new();
        config.SetDefaults();
        return config;
    }

    [Theory]
    [InlineData(true, "", true)]
    [InlineData(false, "Tools", true)]
    [InlineData(false, "", false)]
    public void VerifyValues_Tools_Root_Is_Required_Without_System_Tools(
        bool useSystem,
        string rootPath,
        bool valid
    )
    {
        ConfigFileJsonSchema config = NewConfig();
        config.ToolsOptions.UseSystem = useSystem;
        config.ToolsOptions.RootPath = rootPath;

        _ = config.VerifyValues().Should().Be(valid);
    }

    [Theory]
    [InlineData("", "audio", "video", "audio")]
    [InlineData("video", "", "video", "audio")]
    [InlineData("video", "audio", "", "audio")]
    [InlineData("video", "audio", "video", "")]
    public void VerifyValues_Missing_Encoder_Options_Fail(
        string ffMpegVideo,
        string ffMpegAudio,
        string handBrakeVideo,
        string handBrakeAudio
    )
    {
        ConfigFileJsonSchema config = NewConfig();
        config.ConvertOptions.FfMpegOptions.Video = ffMpegVideo;
        config.ConvertOptions.FfMpegOptions.Audio = ffMpegAudio;
        config.ConvertOptions.HandBrakeOptions.Video = handBrakeVideo;
        config.ConvertOptions.HandBrakeOptions.Audio = handBrakeAudio;

        _ = config.VerifyValues().Should().BeFalse();
    }

    [Fact]
    public void VerifyValues_Missing_Default_Language_Fails()
    {
        ConfigFileJsonSchema config = NewConfig();
        config.ProcessOptions.DefaultLanguage = string.Empty;

        _ = config.VerifyValues().Should().BeFalse();
    }

    [Fact]
    public void Open_Unsupported_Schema_Version_Throws()
    {
        string fileName = GetSampleFilePath("PlexCleaner.v4.json");
        JsonNode settings = JsonNode.Parse(File.ReadAllText(fileName))!;
        settings["SchemaVersion"] = 99;
        File.WriteAllText(fileName, settings.ToJsonString());
        Action open = () => ConfigFileJsonSchema.OpenAndUpgrade(fileName);

        _ = open.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void Open_V1_With_Unequal_ReEncodeVideo_Lists_Throws()
    {
        string fileName = GetSampleFilePath("PlexCleaner.v1.json");
        JsonNode settings = JsonNode.Parse(File.ReadAllText(fileName))!;
        settings["ProcessOptions"]!["ReEncodeVideoCodecs"] = "*";
        File.WriteAllText(fileName, settings.ToJsonString());
        Action open = () => ConfigFileJsonSchema.OpenAndUpgrade(fileName);

        _ = open.Should().Throw<ArgumentException>().WithMessage("*count mismatch*");
    }
}
