using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class ProcessDriverGetFilesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly int _threadCount = Program.Options.ThreadCount;

    public ProcessDriverGetFilesTests()
    {
        Program.Options.ThreadCount = 1;
        _ = Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        Program.Options.ThreadCount = _threadCount;
        Directory.Delete(_directory, true);
    }

    private string CreateFile(params string[] parts)
    {
        string fileName = Path.Combine([_directory, .. parts]);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(fileName)!);
        File.WriteAllText(fileName, string.Empty);
        return fileName;
    }

    [Fact]
    public void GetFiles_FileInput_ListsOnlyThatFile()
    {
        string input = CreateFile("input.mkv");
        _ = CreateFile("sibling.mkv");

        (bool success, List<string> directories, List<string> files) = ProcessDriver.GetFiles(
            [input],
            TestContext.Current.CancellationToken
        );

        _ = success.Should().BeTrue();
        _ = directories.Should().BeEmpty();
        _ = files.Should().Equal(input);
    }

    [Fact]
    public void GetFiles_NameEndsInQuote_ListsThatFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows file names cannot hold a quote");
        string input = CreateFile("input \"X\"");

        (bool success, _, List<string> files) = ProcessDriver.GetFiles(
            [input],
            TestContext.Current.CancellationToken
        );

        _ = success.Should().BeTrue();
        _ = files.Should().Equal(input);
    }

    [Fact]
    public void GetFiles_FileAndFolderInputs_ListsBoth()
    {
        string input = CreateFile("input.mkv");
        string folder = Path.Combine(_directory, "folder");
        string top = CreateFile("folder", "top.mkv");
        string nested = CreateFile("folder", "nested", "deep.srt");

        (bool success, List<string> directories, List<string> files) = ProcessDriver.GetFiles(
            [input, folder],
            TestContext.Current.CancellationToken
        );

        _ = success.Should().BeTrue();
        _ = directories.Should().Equal(folder);
        _ = files.Should().BeEquivalentTo([input, top, nested]);
    }

    [Fact]
    public void GetFiles_MissingPath_Fails()
    {
        string missing = Path.Combine(_directory, "missing.mkv");

        (bool success, List<string> directories, List<string> files) = ProcessDriver.GetFiles(
            [missing],
            TestContext.Current.CancellationToken
        );

        _ = success.Should().BeFalse();
        _ = directories.Should().BeEmpty();
        _ = files.Should().BeEmpty();
    }
}
