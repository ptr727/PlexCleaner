using System.Runtime.Versioning;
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

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void WriteAllText_Existing_Target_In_Read_Only_Directory_Writes_In_Place()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || Environment.UserName == "root",
            "The directory permission needs a non-root Unix user"
        );
        string directory = Path.Combine(_directory, "locked");
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "state.json");
        File.WriteAllText(path, "old content");
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            PersistentFile.WriteAllText(path, "new");

            _ = File.ReadAllText(path).Should().Be("new");
        }
        finally
        {
            File.SetUnixFileMode(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            );
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void WriteAllText_Existing_Target_Keeps_Unix_Mode()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix modes only");
        string path = Path.Combine(_directory, "state.json");
        File.WriteAllText(path, "old");
        UnixFileMode mode =
            UnixFileMode.UserRead
            | UnixFileMode.UserWrite
            | UnixFileMode.GroupRead
            | UnixFileMode.GroupWrite;
        File.SetUnixFileMode(path, mode);

        PersistentFile.WriteAllText(path, "new");

        _ = File.GetUnixFileMode(path).Should().Be(mode);
    }

    [Fact]
    public void WriteAllText_Symbolic_Link_Writes_The_Target_And_Keeps_The_Link()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic links need privileges on Windows");
        string target = Path.Combine(_directory, "target.json");
        string link = Path.Combine(_directory, "link.json");
        File.WriteAllText(target, "old");
        _ = File.CreateSymbolicLink(link, target);

        PersistentFile.WriteAllText(link, "new");

        _ = File.ReadAllText(target).Should().Be("new");
        _ = new FileInfo(link).LinkTarget.Should().NotBeNull();
    }

    [Fact]
    public void WriteAllText_Symbolic_Link_To_Missing_Target_Creates_The_Target_And_Keeps_The_Link()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic links need privileges on Windows");
        string target = Path.Combine(_directory, "target.json");
        string link = Path.Combine(_directory, "link.json");
        _ = File.CreateSymbolicLink(link, "target.json");

        PersistentFile.WriteAllText(link, "new");

        _ = new FileInfo(link).LinkTarget.Should().Be("target.json");
        _ = File.ReadAllText(target).Should().Be("new");
        _ = Directory.GetFileSystemEntries(_directory).Should().HaveCount(2);
    }

    [Fact]
    public void WriteAllText_Chained_Links_To_Missing_Target_Keeps_Both_Links()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic links need privileges on Windows");
        string target = Path.Combine(_directory, "target.json");
        string inner = Path.Combine(_directory, "inner.json");
        string outer = Path.Combine(_directory, "outer.json");
        _ = File.CreateSymbolicLink(inner, "target.json");
        _ = File.CreateSymbolicLink(outer, "inner.json");

        PersistentFile.WriteAllText(outer, "new");

        _ = new FileInfo(outer).LinkTarget.Should().Be("inner.json");
        _ = new FileInfo(inner).LinkTarget.Should().Be("target.json");
        _ = File.ReadAllText(target).Should().Be("new");
    }

    [Theory]
    [InlineData(243)]
    [InlineData(247)]
    public void WriteAllText_Long_Name_Within_Name_Max_Writes_The_Target(int nameBytes)
    {
        string name = $"{new string('a', nameBytes - 5)}.json";
        string path = Path.Combine(_directory, name);

        PersistentFile.WriteAllText(path, "content");

        _ = File.ReadAllText(path).Should().Be("content");
        _ = Directory.GetFiles(_directory).Should().ContainSingle().Which.Should().Be(path);
    }

    [Fact]
    public void WriteAllText_Unauthorized_Move_Over_Existing_Target_Writes_In_Place()
    {
        string path = Path.Combine(_directory, "state.json");
        File.WriteAllText(path, "old content");

        PersistentFile.WriteAllText(path, "new", (_, _, _) =>
            throw new UnauthorizedAccessException()
        );

        _ = File.ReadAllText(path).Should().Be("new");
        _ = Directory.GetFiles(_directory).Should().ContainSingle().Which.Should().Be(path);
    }

    [Fact]
    public void WriteAllText_Unauthorized_Move_Without_Existing_Target_Throws_And_Removes_Temp_File()
    {
        string path = Path.Combine(_directory, "state.json");

        Action action = () =>
            PersistentFile.WriteAllText(path, "new", (_, _, _) =>
                throw new UnauthorizedAccessException()
            );

        _ = action.Should().Throw<UnauthorizedAccessException>();
        _ = Directory.GetFileSystemEntries(_directory).Should().BeEmpty();
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void WriteAllText_Failed_In_Place_Fallback_Removes_Temp_File()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || Environment.UserName == "root",
            "The read-only mode needs a non-root Unix user"
        );
        string path = Path.Combine(_directory, "state.json");
        File.WriteAllText(path, "old");
        File.SetUnixFileMode(path, UnixFileMode.UserRead);

        Action action = () =>
            PersistentFile.WriteAllText(path, "new", (_, _, _) =>
                throw new UnauthorizedAccessException()
            );

        _ = action.Should().Throw<UnauthorizedAccessException>();
        _ = Directory.GetFiles(_directory).Should().ContainSingle().Which.Should().Be(path);
        _ = File.ReadAllText(path).Should().Be("old");
    }
}
