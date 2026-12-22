using System.Runtime.Versioning;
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
        WriteSevenZip(exitCode: 2);
        string toolFolder = InstallTool();

        bool updated = await UpdateAsync();

        _ = updated.Should().BeFalse();
        _ = Names(toolFolder).Should().Equal("previous");
        _ = Names(_toolsRoot).Should().BeEquivalentTo("MkvToolNix", "SevenZip", "update-1.0.7z");
    }

    [Fact]
    public async Task Update_ExtractSucceeds_ReplacesInstalledToolAndIgnoresStaleFiles()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stub tool is a shell script");
        WriteSevenZip(exitCode: 0);
        string toolFolder = InstallTool();
        string stale = Path.Combine(_toolsRoot, "update-1.0", "MkvToolNix");
        _ = Directory.CreateDirectory(stale);
        await File.WriteAllTextAsync(
            Path.Combine(stale, "stale"),
            string.Empty,
            TestContext.Current.CancellationToken
        );

        bool updated = await UpdateAsync();

        _ = updated.Should().BeTrue();
        _ = Names(toolFolder).Should().Equal("extracted");
        _ = Names(_toolsRoot).Should().BeEquivalentTo("MkvToolNix", "SevenZip", "update-1.0.7z");
    }

    private static IEnumerable<string?> Names(string path) =>
        Directory.GetFileSystemEntries(path).Select(Path.GetFileName);

    private string InstallTool()
    {
        string toolFolder = Path.Combine(_toolsRoot, nameof(MediaTool.ToolFamily.MkvToolNix));
        _ = Directory.CreateDirectory(toolFolder);
        File.WriteAllText(Path.Combine(toolFolder, "previous"), string.Empty);
        return toolFolder;
    }

    private async Task<bool> UpdateAsync()
    {
        string updateFile = Path.Combine(_toolsRoot, "update-1.0.7z");
        await File.WriteAllTextAsync(
            updateFile,
            string.Empty,
            TestContext.Current.CancellationToken
        );
        return await new MkvMerge.Tool().UpdateAsync(
            updateFile,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );
    }

    [UnsupportedOSPlatform("windows")]
    private void WriteSevenZip(int exitCode)
    {
        string folder = Path.Combine(_toolsRoot, nameof(MediaTool.ToolFamily.SevenZip));
        _ = Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "7z");
        File.WriteAllText(
            path,
            "#!/bin/sh\nfor arg; do case $arg in -o*) out=${arg#-o} ;; esac; done\n"
                + $"mkdir -p \"$out\"\n: > \"$out/extracted\"\nexit {exitCode}\n"
        );
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }
}
