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
    public async Task ProcessFile_OrphanSidecar_DeletesAndSucceeds()
    {
        string sidecarFile = SidecarFile.GetSidecarName(Path.Combine(_directory, "name.mkv"));
        await File.WriteAllTextAsync(sidecarFile, "", TestContext.Current.CancellationToken);

        ProcessFileResult fileResult = await Process.ProcessFileAsync(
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
    public async Task ProcessFile_SidecarWithMkv_IgnoresAndKeeps()
    {
        string mediaFile = Path.Combine(_directory, "name.mkv");
        string sidecarFile = SidecarFile.GetSidecarName(mediaFile);
        await File.WriteAllTextAsync(mediaFile, "", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(sidecarFile, "", TestContext.Current.CancellationToken);

        ProcessFileResult fileResult = await Process.ProcessFileAsync(
            sidecarFile,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = fileResult.Result.Should().BeTrue();

        _ = fileResult.Ignored.Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }
}
