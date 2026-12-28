using System.Runtime.Versioning;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class DeleteFailedFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly bool _deleteInvalidFiles = Program.Config.VerifyOptions.DeleteInvalidFiles;
    private readonly bool _deleteEmptyFolders = Program.Config.ProcessOptions.DeleteEmptyFolders;
    private readonly bool _deleteUnwantedExtensions = Program
        .Config
        .ProcessOptions
        .DeleteUnwantedExtensions;
    private readonly int _threadCount = Program.Options.ThreadCount;

    public DeleteFailedFileTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.VerifyOptions.DeleteInvalidFiles = true;
    }

    public void Dispose()
    {
        Program.Config.VerifyOptions.DeleteInvalidFiles = _deleteInvalidFiles;
        Program.Config.ProcessOptions.DeleteEmptyFolders = _deleteEmptyFolders;
        Program.Config.ProcessOptions.DeleteUnwantedExtensions = _deleteUnwantedExtensions;
        Program.Options.ThreadCount = _threadCount;
        foreach (string file in Directory.EnumerateFiles(_directory))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(_directory, true);
    }

    private string CreateFile(string name, bool readOnly = false)
    {
        string fileName = Path.Combine(_directory, name);
        File.WriteAllText(fileName, "");
        if (readOnly)
        {
            File.SetAttributes(fileName, FileAttributes.ReadOnly);
        }
        return fileName;
    }

    [Fact]
    public async Task ReadOnlyMediaFile_IsSkippedNotDeleted()
    {
        string mediaFile = CreateFile("name.mkv", readOnly: true);
        string sidecarFile = CreateFile("name.PlexCleaner");

        ProcessFileResult fileResult = await Process.ProcessFileAsync(
            mediaFile,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = fileResult.Result.Should().BeFalse();

        _ = fileResult.FailedOperation.Should().Be(nameof(ProcessFile.IsWriteable));
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }

    [Fact]
    public async Task ReadOnlySidecarFile_IsSkippedNotDeleted()
    {
        string mediaFile = CreateFile("name.mkv");
        string sidecarFile = CreateFile("name.PlexCleaner", readOnly: true);

        ProcessFileResult fileResult = await Process.ProcessFileAsync(
            mediaFile,
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = fileResult.Result.Should().BeFalse();

        _ = fileResult.FailedOperation.Should().Be(nameof(ProcessFile.IsSidecarWriteable));
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }

    [Fact]
    public void NonMkvFile_KeepsSiblingMkvSidecar()
    {
        string mediaFile = CreateFile("name.avi");
        string sidecarFile = CreateFile("name.PlexCleaner");

        _ = new ProcessFile(mediaFile)
            .DeleteFailedFile(MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)))
            .Should()
            .BeTrue();

        _ = File.Exists(mediaFile).Should().BeFalse();
        _ = File.Exists(sidecarFile).Should().BeTrue();
    }

    [Fact]
    public void MkvFile_DeletesItsSidecar()
    {
        string mediaFile = CreateFile("name.mkv");
        string sidecarFile = CreateFile("name.PlexCleaner");

        _ = new ProcessFile(mediaFile)
            .DeleteFailedFile(MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)))
            .Should()
            .BeTrue();

        _ = File.Exists(mediaFile).Should().BeFalse();
        _ = File.Exists(sidecarFile).Should().BeFalse();
    }

    [Fact]
    public void SidecarDeleteThrows_ReturnsTrueAndSetsFileDeleted()
    {
        string mediaFile = CreateFile("name.mkv");
        _ = Directory.CreateDirectory(Path.Combine(_directory, "name.PlexCleaner"));

        ProcessFile processFile = new(mediaFile);
        _ = processFile
            .DeleteFailedFile(MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)))
            .Should()
            .BeTrue();

        _ = File.Exists(mediaFile).Should().BeFalse();
        _ = processFile.State.Should().HaveFlag(SidecarFile.StatesType.FileDeleted);
    }

    [Fact]
    public void MkvFile_LogsOperationAndSidecarDelete()
    {
        string mediaFile = CreateFile("name.mkv");
        string sidecarFile = CreateFile("name.PlexCleaner");

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            new ProcessFile(mediaFile).DeleteFailedFile("Verify failed, VerifyAndRepair")
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Warning)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith("Deleting media file : Verify failed, VerifyAndRepair : ")
            .And.Contain(mediaFile);
        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith("Deleting sidecar file : Media file deleted : ")
            .And.Contain(sidecarFile);
    }

    [Theory]
    [InlineData(false, "Tool error")]
    [InlineData(true, "Tool signal")]
    public async Task ToolFailure_LogsKeepReason(bool signal, string reason)
    {
        string mediaFile = CreateFile("name.mkv");

        bool deleted = true;
        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
        {
            using IDisposable toolErrorScope = ToolErrorScope.BeginScope();
            if (signal)
            {
                ToolErrorScope.RecordSignal();
            }
            else
            {
                ToolErrorScope.Record();
            }
            deleted = await new ProcessFile(mediaFile).HandleFailedFileAsync(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync)),
                CancellationToken.None,
                TestContext.Current.CancellationToken
            );
        });

        _ = deleted.Should().BeFalse();
        _ = File.Exists(mediaFile).Should().BeTrue();
        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith($"Keeping failed file : {reason} : ");
    }

    [Fact]
    public void SidecarDeleteThrows_LogsFailedDelete()
    {
        string mediaFile = CreateFile("name.mkv");
        string sidecarName = Path.Combine(_directory, "name.PlexCleaner");
        _ = Directory.CreateDirectory(sidecarName);

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            new ProcessFile(mediaFile).DeleteFailedFile(
                MediaTool.OperationName(nameof(ProcessFile.VerifyAndRepairAsync))
            )
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Error)
            .Should()
            .Contain(message =>
                message.StartsWith("Failed to delete sidecar file : ", StringComparison.Ordinal)
                && message.Contains(sidecarName, StringComparison.Ordinal)
            );
    }

    [Fact]
    public void NonMkvDeleteThrows_LogsFailedDeleteAndPropagates()
    {
        Program.Config.ProcessOptions.DeleteUnwantedExtensions = true;
        string nonMkvName = Path.Combine(_directory, "name.avi");
        _ = Directory.CreateDirectory(nonMkvName);

        Exception? thrown = null;
        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
        {
            try
            {
                _ = new ProcessFile(nonMkvName).DeleteNonMkvFile();
            }
            catch (UnauthorizedAccessException e)
            {
                thrown = e;
            }
        });

        _ = thrown.Should().NotBeNull();
        _ = LogCapture
            .Messages(events, LogEventLevel.Warning)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith("Deleting non-MKV file : Unwanted extension : ");
        _ = LogCapture
            .Messages(events, LogEventLevel.Error)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith("Failed to delete non-MKV file : ")
            .And.Contain(nonMkvName);
    }

    [Fact]
    public void DeleteEmptyFolders_LogsEachFolder()
    {
        Program.Config.ProcessOptions.DeleteEmptyFolders = true;
        Program.Options.ThreadCount = 1;
        string outer = Path.Combine(_directory, "outer");
        string inner = Path.Combine(outer, "inner");
        _ = Directory.CreateDirectory(inner);

        bool result = false;
        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            result = Process.DeleteEmptyFolders([_directory], TestContext.Current.CancellationToken)
        );

        _ = result.Should().BeTrue();
        _ = Directory.Exists(outer).Should().BeFalse();
        List<string> deletes =
        [
            .. LogCapture
                .Messages(events, LogEventLevel.Information)
                .Where(message =>
                    message.StartsWith("Deleting folder : Empty : ", StringComparison.Ordinal)
                ),
        ];
        _ = deletes.Should().HaveCount(2);
        _ = deletes[0].Should().Contain(inner);
        _ = deletes[1].Should().Contain(outer);
    }

    private static (bool Result, IReadOnlyList<LogEvent> Events) DeleteEmptyFolders(
        IReadOnlyList<string> folders,
        Func<string, bool>? keepFolder = null,
        Action<LogEvent>? onEvent = null,
        IReadOnlyList<string>? emptiedFolders = null
    )
    {
        Program.Config.ProcessOptions.DeleteEmptyFolders = true;
        Program.Options.ThreadCount = 1;

        bool result = false;
        IReadOnlyList<LogEvent> events = LogCapture.Capture(
            () =>
                result = Process.DeleteEmptyFolders(
                    folders,
                    TestContext.Current.CancellationToken,
                    keepFolder,
                    emptiedFolders: emptiedFolders
                ),
            onEvent
        );
        return (result, events);
    }

    private static void AssertNothingFailed(bool result, IReadOnlyList<LogEvent> events)
    {
        _ = result.Should().BeTrue();
        _ = LogCapture.Messages(events, LogEventLevel.Error).Should().BeEmpty();
        _ = events.Should().NotContain(logEvent => logEvent.Exception != null);
        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .Contain("Deleted folders : 0");
    }

    [Fact]
    public void DeleteEmptyFolders_MissingFolder_IsNotAFailure()
    {
        (bool result, IReadOnlyList<LogEvent> events) = DeleteEmptyFolders([
            Path.Combine(_directory, "missing"),
        ]);

        AssertNothingFailed(result, events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeleteEmptyFolders_FolderGoneAfterListing_IsNotAFailure(bool atChild)
    {
        string gone = Path.Combine(_directory, "gone");
        _ = Directory.CreateDirectory(Path.Combine(gone, "child"));
        string trigger = atChild ? Path.Combine(gone, "child") : gone;

        (bool result, IReadOnlyList<LogEvent> events) = DeleteEmptyFolders([_directory], folder =>
        {
            if (folder == trigger)
            {
                Directory.Delete(gone, true);
            }
            return false;
        });

        AssertNothingFailed(result, events);
    }

    [Fact]
    public void DeleteEmptyFolders_FolderGoneBeforeDelete_IsNotAFailure()
    {
        string gone = Path.Combine(_directory, "gone");
        _ = Directory.CreateDirectory(gone);

        (bool result, IReadOnlyList<LogEvent> events) = DeleteEmptyFolders(
            [_directory],
            onEvent: logEvent =>
            {
                if (
                    logEvent.MessageTemplate.Text.StartsWith(
                        "Deleting {What",
                        StringComparison.Ordinal
                    )
                )
                {
                    Directory.Delete(gone);
                }
            }
        );

        AssertNothingFailed(result, events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeleteEmptyFolders_EmptiedFolderGone_IsNotAFailure(bool beforeDelete)
    {
        string gone = Path.Combine(_directory, "gone");
        if (beforeDelete)
        {
            _ = Directory.CreateDirectory(gone);
        }

        (bool result, IReadOnlyList<LogEvent> events) = DeleteEmptyFolders(
            [Path.Combine(_directory, "missing")],
            onEvent: logEvent =>
            {
                if (
                    logEvent.MessageTemplate.Text.StartsWith(
                        "Deleting {What",
                        StringComparison.Ordinal
                    )
                )
                {
                    Directory.Delete(gone);
                }
            },
            emptiedFolders: [gone]
        );

        AssertNothingFailed(result, events);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void DeleteEmptyFolders_AccessDenied_FailsAndCleansTheNextFolder()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || Environment.UserName == "root",
            "The directory permission needs a non-root Unix user"
        );
        string directory = Path.Combine(_directory, "locked");
        _ = Directory.CreateDirectory(directory);
        string next = Path.Combine(_directory, "next");
        string empty = Path.Combine(next, "empty");
        _ = Directory.CreateDirectory(empty);
        File.SetUnixFileMode(directory, UnixFileMode.None);
        try
        {
            (bool result, IReadOnlyList<LogEvent> events) = DeleteEmptyFolders([directory, next]);

            _ = result.Should().BeFalse();
            _ = LogCapture.Messages(events, LogEventLevel.Error).Should().ContainSingle();
            _ = Directory.Exists(empty).Should().BeFalse();
        }
        finally
        {
            File.SetUnixFileMode(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            );
        }
    }
}
