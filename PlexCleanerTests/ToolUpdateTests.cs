using System.Net;
using System.Net.Sockets;
using System.Text;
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
    internal async Task Update_ExtractSucceeds_ReplacesInstalledToolAndIgnoresStaleFiles(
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

    [Fact]
    public async Task UpdateTool_LaterDownloadFails_KeepsTheEarlierRecord()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stub tool is a shell script");
        WriteSevenZip("MkvToolNix", exitCode: 0);
        TaskCompletionSource<int> port = new();
        Task server = ServeAsync(port, 2);
        string url = $"http://127.0.0.1:{await port.Task}/";
        string toolsFile = Path.Combine(_toolsRoot, "Tools.json");
        ToolInfoJsonSchema toolInfoJson = new();
        Task<bool> UpdateToolAsync(MediaTool tool, string fileName) =>
            Tools.UpdateToolAsync(
                tool,
                new MediaToolInfo(tool)
                {
                    Version = "1.0",
                    FileName = fileName,
                    Url = url + fileName,
                },
                toolInfoJson,
                toolsFile,
                CancellationToken.None,
                TestContext.Current.CancellationToken
            );

        _ = (await UpdateToolAsync(new MkvMerge.Tool(), "found.7z")).Should().BeTrue();
        _ = (await UpdateToolAsync(new FfMpeg.Tool(), "missing.7z")).Should().BeFalse();

        _ = ToolInfoJsonSchema
            .FromFile(toolsFile)
            .Tools.Should()
            .ContainSingle()
            .Which.ToolFamily.Should()
            .Be(MediaTool.ToolFamily.MkvToolNix);
        _ = Names(_toolsRoot).Should().BeEquivalentTo("MkvToolNix", "SevenZip", "Tools.json");
        await server;
    }

    private static async Task ServeAsync(TaskCompletionSource<int> port, int requests)
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        port.SetResult(((IPEndPoint)listener.LocalEndpoint).Port);
        for (int i = 0; i < requests; i++)
        {
            using TcpClient client = await listener.AcceptTcpClientAsync(
                TestContext.Current.CancellationToken
            );
            using StreamReader reader = new(client.GetStream());
            string request = await reader.ReadLineAsync(TestContext.Current.CancellationToken)
                ?? string.Empty;
            while (
                !string.IsNullOrEmpty(
                    await reader.ReadLineAsync(TestContext.Current.CancellationToken)
                )
            ) { }
            string status = request.Contains("found", StringComparison.Ordinal)
                ? "200 OK"
                : "404 Not Found";
            await client
                .GetStream()
                .WriteAsync(
                    Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status}\r\nContent-Length: 1\r\nConnection: close\r\n\r\nx"
                    ),
                    TestContext.Current.CancellationToken
                );
        }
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
