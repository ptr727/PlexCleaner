using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

public class LanguageTests
{
    [Theory]
    [InlineData("zh", true)]
    [InlineData("ZH", true)]
    [InlineData("zh-cmn", true)]
    [InlineData("yue", true)]
    [InlineData("zh-HK", true)]
    [InlineData("zh-Hans", false)]
    [InlineData("zh-Hant-TW", false)]
    [InlineData("zh-yue-Hant", false)]
    [InlineData("en", false)]
    [InlineData("es-419", false)]
    [InlineData("ja", false)]
    [InlineData("und", false)]
    [InlineData("zxx", false)]
    [InlineData("mul", false)]
    [InlineData("xx", false)]
    [InlineData("not a tag", false)]
    [InlineData("", false)]
    public void IsScriptUnknown_ReadsTheTagAndTheDefaultScript(string language, bool expected) =>
        Language.IsScriptUnknown(language).Should().Be(expected);
}
