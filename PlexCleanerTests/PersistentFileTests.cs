using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

public sealed class PersistentFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public PersistentFileTests() => _ = Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, true);

    [Fact]
    public void WriteAllText_New_Target_Writes_Content_And_Leaves_No_Temp_File()
    {
        string path = Path.Combine(_directory, "state.json");

        PersistentFile.WriteAllText(path, "content");

        _ = File.ReadAllText(path).Should().Be("content");
        _ = Directory.GetFiles(_directory).Should().ContainSingle().Which.Should().Be(path);
    }

    [Fact]
    public void WriteAllText_Existing_Target_Replaces_Content()
    {
        string path = Path.Combine(_directory, "state.json");
        File.WriteAllText(path, "old content that is longer than the new content");

        PersistentFile.WriteAllText(path, "new");

        _ = File.ReadAllText(path).Should().Be("new");
        _ = Directory.GetFiles(_directory).Should().ContainSingle();
    }

    [Fact]
    public void WriteAllText_Writes_No_Byte_Order_Mark()
    {
        string path = Path.Combine(_directory, "state.json");

        PersistentFile.WriteAllText(path, "x");

        _ = File.ReadAllBytes(path).Should().Equal("x"u8.ToArray());
    }

    [Fact]
    public void WriteAllText_Missing_Directory_Throws_And_Leaves_Nothing()
    {
        string path = Path.Combine(_directory, "missing", "state.json");

        Action action = () => PersistentFile.WriteAllText(path, "x");

        _ = action.Should().Throw<DirectoryNotFoundException>();
        _ = Directory.GetFileSystemEntries(_directory).Should().BeEmpty();
    }

    [Fact]
    public void WriteAllText_Failed_Move_Keeps_Old_Content_And_Removes_Temp_File()
    {
        string path = Path.Combine(_directory, "state.json");
        _ = Directory.CreateDirectory(path);

        Action action = () => PersistentFile.WriteAllText(path, "x");

        _ = action.Should().Throw<Exception>();
        _ = Directory
            .GetFileSystemEntries(_directory)
            .Should()
            .ContainSingle()
            .Which.Should()
            .Be(path);
    }
}
