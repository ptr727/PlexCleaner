using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class ToolUpdateTests : IDisposable
{
    private readonly string _toolsRoot = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;

    public ToolUpdateTests()
    {
        _ = Directory.CreateDirectory(_toolsRoot);
        Program.Config.ToolsOptions = new ToolsOptions1
        {
            UseSystem = false,
            RootRelative = false,
            RootPath = _toolsRoot,
        };
    }

    public void Dispose()
    {
        Program.Config.ToolsOptions = _toolsOptions;
        Directory.Delete(_toolsRoot, true);
    }

    [Fact]
    public async Task Update_NoSevenZip_KeepsInstalledTool()
    {
        string toolFolder = InstallTool();

        bool updated = await UpdateAsync();

        _ = updated.Should().BeFalse();
        _ = Names(toolFolder).Should().Equal("previous");
    }

    [Fact]
    public async Task Update_ExtractFails_KeepsInstalledToolAndRemovesPartialFiles()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stub tool is a shell script");
        WriteSevenZip("MkvToolNix", exitCode: 2);
        string toolFolder = InstallTool();

        bool updated = await UpdateAsync();

        _ = updated.Should().BeFalse();
        _ = Names(toolFolder).Should().Equal("previous");
        _ = Names(_toolsRoot).Should().BeEquivalentTo("MkvToolNix", "SevenZip", "update-1.0.7z");
    }

    [Theory]
    [InlineData(MediaTool.ToolFamily.MkvToolNix, "MkvToolNix")]
    [InlineData(MediaTool.ToolFamily.FfMpeg, "update-1.0")]
    public async Task Update_ExtractSucceeds_ReplacesInstalledToolAndIgnoresStaleFiles(
        MediaTool.ToolFamily toolFamily,
        string archiveFolder
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stub tool is a shell script");
        WriteSevenZip(archiveFolder, exitCode: 0);
        string toolFolder = InstallTool(toolFamily);
        string stale = Path.Combine(_toolsRoot, "update-1.0", archiveFolder);
        _ = Directory.CreateDirectory(stale);
        await File.WriteAllTextAsync(
            Path.Combine(stale, "stale"),
            string.Empty,
            TestContext.Current.CancellationToken
        );

        bool updated = await UpdateAsync(toolFamily);

        _ = updated.Should().BeTrue();
        _ = Names(toolFolder).Should().Equal("extracted");
        _ = Names(_toolsRoot)
            .Should()
            .BeEquivalentTo(toolFamily.ToString(), "SevenZip", "update-1.0.7z");
    }

    [Fact]
    public async Task Update_ExtractedFolderCannotMove_KeepsInstalledTool()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stub tool is a shell script");
        FakeTools.WriteScript(
            Tools.SevenZip.GetToolPath(),
            $"mkdir -p \"{_toolsRoot}/update-1.0/other\"\n"
        );
        string toolFolder = InstallTool();

        _ = await this.Invoking(item => item.UpdateAsync())
            .Should()
            .ThrowAsync<DirectoryNotFoundException>();

        _ = Names(toolFolder).Should().Equal("previous");
        _ = Names(_toolsRoot).Should().BeEquivalentTo("MkvToolNix", "SevenZip", "update-1.0.7z");
    }

    private static IEnumerable<string?> Names(string path) =>
        Directory.GetFileSystemEntries(path).Select(Path.GetFileName);

    private string InstallTool(MediaTool.ToolFamily toolFamily = MediaTool.ToolFamily.MkvToolNix)
    {
        string toolFolder = Path.Combine(_toolsRoot, toolFamily.ToString());
        _ = Directory.CreateDirectory(toolFolder);
        File.WriteAllText(Path.Combine(toolFolder, "previous"), string.Empty);
        return toolFolder;
    }

    private async Task<bool> UpdateAsync(
        MediaTool.ToolFamily toolFamily = MediaTool.ToolFamily.MkvToolNix
    )
    {
        string updateFile = Path.Combine(_toolsRoot, "update-1.0.7z");
        await File.WriteAllTextAsync(
            updateFile,
            string.Empty,
            TestContext.Current.CancellationToken
        );
        MediaTool tool =
            toolFamily == MediaTool.ToolFamily.FfMpeg ? new FfMpeg.Tool() : new MkvMerge.Tool();
        return await tool.UpdateAsync(
            updateFile,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );
    }

    // Writes only where 7-Zip would drop the archive's root folder
    private static void WriteSevenZip(string archiveFolder, int exitCode) =>
        FakeTools.WriteScript(
            Tools.SevenZip.GetToolPath(),
            $"for arg; do case $arg in -o*/{archiveFolder}) out=${{arg#-o}} ;; esac; done\n"
                + "[ -n \"$out\" ] || exit 1\n"
                + $"mkdir -p \"$out\"\n: > \"$out/extracted\"\nexit {exitCode}\n"
        );
}
