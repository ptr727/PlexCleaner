using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class OrphanSidecarTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public OrphanSidecarTests() => _ = Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, true);

    [Fact]
    public void ProcessFile_OrphanSidecar_DeletesAndSucceeds()
    {
        string sidecarFile = SidecarFile.GetSidecarName(Path.Combine(_directory, "name.mkv"));
        File.WriteAllText(sidecarFile, "");

        ProcessFileResult fileResult = Process.ProcessFile(
            sidecarFile,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = fileResult.Result.Should().BeTrue();

        _ = File.Exists(sidecarFile).Should().BeFalse();
        _ = fileResult.Modified.Should().BeTrue();
        _ = fileResult.Ignored.Should().BeFalse();
        _ = fileResult.State.Should().HaveFlag(SidecarFile.StatesType.FileDeleted);
        _ = fileResult.FailedOperation.Should().BeNull();
    }

    [Fact]
    public void ProcessFile_SidecarWithMkv_IgnoresAndKeeps()
    {
        string mediaFile = Path.Combine(_directory, "name.mkv");
        string sidecarFile = SidecarFile.GetSidecarName(mediaFile);
        File.WriteAllText(mediaFile, "");
        File.WriteAllText(sidecarFile, "");

        ProcessFileResult fileResult = Process.ProcessFile(
            sidecarFile,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = fileResult.Result.Should().BeTrue();

        _ = fileResult.Ignored.Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }
}
