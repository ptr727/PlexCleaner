using System.Runtime.Versioning;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class PostRunWriteTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly HashSet<string> _ignoreList = Program.Config.ProcessOptions.FileIgnoreList;
    private readonly bool _registerInvalidFiles = Program.Config.VerifyOptions.RegisterInvalidFiles;
    private readonly string _resultsFile = Program.Options.ResultsFile;
    private readonly string _settingsFile = Program.Options.SettingsFile;
    private readonly int _threadCount = Program.Options.ThreadCount;
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly List<(MediaTool Tool, MediaToolInfo Info)> _toolInfos =
    [
        .. Tools.GetToolFamilyList().Select(tool => (tool, tool.Info)),
    ];

    public PostRunWriteTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.ProcessOptions.FileIgnoreList = [with(StringComparer.OrdinalIgnoreCase)];
        Program.Options.ThreadCount = 1;
        Process.s_ignoreListWritePending = false;
        Process.s_ignoreListAdded.Clear();

        // The results file lists the tool versions
        _toolInfos.ForEach(item =>
            item.Tool.Info = new MediaToolInfo(item.Tool) { Version = "1.0" }
        );
    }

    public void Dispose()
    {
        Program.Config.ProcessOptions.FileIgnoreList = _ignoreList;
        Program.Config.VerifyOptions.RegisterInvalidFiles = _registerInvalidFiles;
        Program.Options.ResultsFile = _resultsFile;
        Program.Options.SettingsFile = _settingsFile;
        Program.Options.ThreadCount = _threadCount;
        Program.Config.ToolsOptions = _toolsOptions;
        _toolInfos.ForEach(item => item.Tool.Info = item.Info);
        Process.s_ignoreListWritePending = false;
        Process.s_ignoreListAdded.Clear();
        Directory.Delete(_directory, true);
    }

    private static ProcessResultJsonSchema.ProcessResult CreateResult(
        string fileName,
        SidecarFile.StatesType state
    ) =>
        new()
        {
            Result = false,
            OriginalFileName = fileName,
            NewFileName = fileName,
            State = state,
            InvalidReason = "Verify failed",
            InvalidMedia = new SidecarFile(fileName).GetMediaIdentity(),
        };

    [Fact]
    public void RegisterInvalidFiles_ExistingEntry_IsKept()
    {
        string deleted = Path.Combine(_directory, "deleted.mkv");
        File.WriteAllText(deleted, string.Empty);
        _ = Program.Config.ProcessOptions.FileIgnoreList.Add(deleted);

        bool result = Process.RegisterInvalidFiles(
            [CreateResult(deleted, SidecarFile.StatesType.VerifyFailed)],
            Path.Combine(_directory, "settings.json")
        );

        _ = result.Should().BeTrue();
        _ = Program.Config.ProcessOptions.FileIgnoreList.Should().Equal(deleted);
    }

    // The second file is processed after the verdict on the first and before the batch ends
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessFiles_InvalidFileReplacedInTheBatch_IsNotRegistered(bool replaced)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string first = Path.Combine(_directory, "first.mkv");
        string second = Path.Combine(_directory, "second.mkv");
        await File.WriteAllTextAsync(first, "old", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(second, "old", TestContext.Current.CancellationToken);
        Program.Config.VerifyOptions.RegisterInvalidFiles = true;
        Program.Options.ResultsFile = string.Empty;
        Program.Options.SettingsFile = Path.Combine(_directory, "settings.json");
        Program.Config.ToolsOptions = new ToolsOptions1
        {
            UseSystem = false,
            RootRelative = false,
            RootPath = _directory,
        };
        string replace = replaced ? $"printf new > \"{first}\"" : ":";
        FakeTools.WriteScript(
            Tools.MediaInfo.GetToolPath(),
            $"case \"$*\" in *second.mkv*) {replace} ;; esac\nexit 1\n"
        );

        (_, bool writeFailed) = await Process.ProcessFilesAsync(
            [first, second],
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );

        _ = writeFailed.Should().BeFalse();
        string[] expected = replaced ? [second] : [first, second];
        _ = Program.Config.ProcessOptions.FileIgnoreList.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void FinishProcessing_SettingsWriteFails_ReturnsFalse()
    {
        // A directory at the settings path makes the write throw
        Program.Options.SettingsFile = Path.Combine(_directory, "settings.json");
        Program.Options.ResultsFile = string.Empty;
        _ = Directory.CreateDirectory(Program.Options.SettingsFile);
        Program.Config.VerifyOptions.RegisterInvalidFiles = true;
        ProcessResultJsonSchema resultsJson = new();
        resultsJson.Results.Results.Add(
            CreateResult("failed.mkv", SidecarFile.StatesType.VerifyFailed)
        );

        _ = Process.FinishProcessing(resultsJson).Should().BeFalse();
    }

    [Fact]
    public async Task ProcessFiles_Summary_LogsTheErrorCountOnce()
    {
        Program.Options.ResultsFile = string.Empty;
        Program.Config.VerifyOptions.RegisterInvalidFiles = false;

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            _ = await Process.ProcessFilesAsync(
                [],
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message => message.StartsWith("Error files", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, "Skipping ignored file")]
    [InlineData(false, "Skipping inaccessible file")]
    public async Task ProcessFiles_MissingFile_FailsUnlessIgnored(bool ignored, string expected)
    {
        Program.Options.ResultsFile = string.Empty;
        Program.Config.VerifyOptions.RegisterInvalidFiles = false;
        string missing = Path.Combine(_directory, "missing.mkv");
        if (ignored)
        {
            _ = Program.Config.ProcessOptions.FileIgnoreList.Add(missing);
        }

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            _ = await Process.ProcessFilesAsync(
                [missing],
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        );

        _ = LogCapture
            .Messages(events, ignored ? LogEventLevel.Information : LogEventLevel.Error)
            .Should()
            .ContainSingle(message => message.StartsWith(expected, StringComparison.Ordinal));
        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message =>
                message.Equals($"Error files : {(ignored ? 0 : 1)}", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void FinishProcessing_FailedFileNotJudgedInvalid_IsNotRegistered()
    {
        string settingsFile = Path.Combine(_directory, "settings.json");
        Program.Options.SettingsFile = settingsFile;
        Program.Options.ResultsFile = string.Empty;
        Program.Config.VerifyOptions.RegisterInvalidFiles = true;
        ProcessResultJsonSchema resultsJson = new();
        ProcessResultJsonSchema.ProcessResult carried = CreateResult(
            Path.Combine(_directory, "carried.mkv"),
            SidecarFile.StatesType.VerifyFailed | SidecarFile.StatesType.ProcessFailed
        );
        carried.InvalidReason = null;
        resultsJson.Results.Results.Add(carried);

        _ = Process.FinishProcessing(resultsJson).Should().BeTrue();
        _ = Program.Config.ProcessOptions.FileIgnoreList.Should().BeEmpty();
        _ = File.Exists(settingsFile).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinishProcessing_OneWriteFails_OtherWriteStillRuns(bool settingsFails)
    {
        // A directory at the path, or a missing parent directory, makes the write throw
        string settingsFile = Path.Combine(_directory, "settings.json");
        string resultsFile = Path.Combine(_directory, "results.json");
        if (settingsFails)
        {
            _ = Directory.CreateDirectory(settingsFile);
        }
        else
        {
            resultsFile = Path.Combine(_directory, "missing", "results.json");
        }
        Program.Options.SettingsFile = settingsFile;
        Program.Options.ResultsFile = resultsFile;
        Program.Config.VerifyOptions.RegisterInvalidFiles = true;
        ProcessResultJsonSchema resultsJson = new();
        resultsJson.Results.Results.Add(
            CreateResult("failed.mkv", SidecarFile.StatesType.VerifyFailed)
        );

        _ = Process.FinishProcessing(resultsJson).Should().BeFalse();
        _ = File.Exists(settingsFile).Should().Be(!settingsFails);
        _ = File.Exists(resultsFile).Should().Be(settingsFails);
    }

    [Fact]
    public void RegisterInvalidFiles_SettingsWriteFails_ReturnsFalse()
    {
        // A directory at the settings path makes the write throw
        string settingsFile = Path.Combine(_directory, "settings.json");
        _ = Directory.CreateDirectory(settingsFile);

        bool result = Process.RegisterInvalidFiles(
            [CreateResult("failed.mkv", SidecarFile.StatesType.VerifyFailed)],
            settingsFile
        );

        _ = result.Should().BeFalse();
    }

    [Fact]
    public async Task ProcessFiles_ResultsWriteFails_ReportsWriteFailure()
    {
        Program.Config.VerifyOptions.RegisterInvalidFiles = false;
        Program.Options.ResultsFile = Path.Combine(_directory, "missing", "results.json");

        (bool result, bool writeFailed) = await Process.ProcessFilesAsync(
            [],
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );
        _ = result.Should().BeTrue();
        _ = writeFailed.Should().BeTrue();
    }

    [Fact]
    public async Task ProcessFiles_ResultsWriteSucceeds_ReportsNoFailure()
    {
        Program.Config.VerifyOptions.RegisterInvalidFiles = false;
        Program.Options.ResultsFile = Path.Combine(_directory, "results.json");

        (bool result, bool writeFailed) = await Process.ProcessFilesAsync(
            [],
            CancellationToken.None,
            TestContext.Current.CancellationToken
        );
        _ = result.Should().BeTrue();
        _ = writeFailed.Should().BeFalse();
        _ = File.Exists(Program.Options.ResultsFile).Should().BeTrue();
    }

    [Fact]
    public void RegisterInvalidFiles_MissingFileInExistingFolder_IsPruned()
    {
        string present = Path.Combine(_directory, "present.mkv");
        File.WriteAllText(present, string.Empty);
        string missing = Path.Combine(_directory, "missing.mkv");
        string unmounted = Path.Combine(_directory, "unmounted", "share.mkv");
        Program.Config.ProcessOptions.FileIgnoreList.UnionWith([present, missing, unmounted]);
        string settingsFile = Path.Combine(_directory, "settings.json");

        bool result = Process.RegisterInvalidFiles([], settingsFile);

        _ = result.Should().BeTrue();
        _ = Program
            .Config.ProcessOptions.FileIgnoreList.Should()
            .BeEquivalentTo(present, unmounted);
        _ = File.Exists(settingsFile).Should().BeTrue();
    }

    [Fact]
    public void RegisterInvalidFiles_NothingToPrune_WritesNothing()
    {
        string present = Path.Combine(_directory, "present.mkv");
        File.WriteAllText(present, string.Empty);
        _ = Program.Config.ProcessOptions.FileIgnoreList.Add(present);
        string settingsFile = Path.Combine(_directory, "settings.json");

        _ = Process.RegisterInvalidFiles([], settingsFile).Should().BeTrue();
        _ = File.Exists(settingsFile).Should().BeFalse();
    }

    [Fact]
    public void RegisterInvalidFiles_CaseMismatchEntry_IsKept()
    {
        string present = Path.Combine(_directory, "Present.mkv");
        File.WriteAllText(present, string.Empty);
        string mismatch = Path.Combine(_directory, "PRESENT.MKV");
        _ = Program.Config.ProcessOptions.FileIgnoreList.Add(mismatch);

        _ = Process
            .RegisterInvalidFiles([], Path.Combine(_directory, "settings.json"))
            .Should()
            .BeTrue();
        _ = Program.Config.ProcessOptions.FileIgnoreList.Should().Equal(mismatch);
    }

    [Fact]
    public void RegisterInvalidFiles_FailedWrite_IsRetriedOnNextCall()
    {
        string settingsFile = Path.Combine(_directory, "settings.json");
        _ = Directory.CreateDirectory(settingsFile);
        List<ProcessResultJsonSchema.ProcessResult> failed =
        [
            CreateResult(
                Path.Combine(_directory, "failed.mkv"),
                SidecarFile.StatesType.VerifyFailed
            ),
        ];
        _ = Process.RegisterInvalidFiles(failed, settingsFile).Should().BeFalse();
        Directory.Delete(settingsFile);

        // Nothing is modified, the pending write still runs
        _ = Process.RegisterInvalidFiles([], settingsFile).Should().BeTrue();
        _ = File.Exists(settingsFile).Should().BeTrue();

        // The flag is cleared, so an unmodified list writes nothing
        File.Delete(settingsFile);
        _ = Process.RegisterInvalidFiles([], settingsFile).Should().BeTrue();
        _ = File.Exists(settingsFile).Should().BeFalse();
    }

    [Fact]
    public void RegisterInvalidFiles_SettingsEditedDuringRun_KeepsTheEdits()
    {
        string settingsFile = Path.Combine(_directory, "settings.json");
        string failed = Path.Combine(_directory, "failed.mkv");
        string other = Path.Combine(_directory, "other.mkv");
        string removed = Path.Combine(_directory, "removed.mkv");
        string missing = Path.Combine(_directory, "missing.mkv");
        foreach (string file in new[] { failed, other, removed })
        {
            File.WriteAllText(file, string.Empty);
        }
        Program.Config.ProcessOptions.FileIgnoreList.UnionWith([removed, missing]);
        ConfigFileJsonSchema4 edited = new();
        edited.SetDefaults();
        edited.VerifyOptions.MaximumBitrate = 12345;
        edited.ProcessOptions.FileIgnoreList.UnionWith([other, missing]);
        ConfigFileJsonSchema4.ToFile(settingsFile, edited);

        _ = Process
            .RegisterInvalidFiles(
                [CreateResult(failed, SidecarFile.StatesType.VerifyFailed)],
                settingsFile
            )
            .Should()
            .BeTrue();

        ConfigFileJsonSchema4 saved = ConfigFileJsonSchema4.FromFile(settingsFile);
        _ = saved.VerifyOptions.MaximumBitrate.Should().Be(12345);
        _ = saved.ProcessOptions.FileIgnoreList.Should().BeEquivalentTo(failed, other);
        _ = Program.Config.ProcessOptions.FileIgnoreList.Should().BeEquivalentTo(failed, removed);
    }

    [Fact]
    public async Task RegisterInvalidFiles_OtherInstanceWriting_KeepsBothEntries()
    {
        (string settingsFile, string failed, string other) = CreateSharedSettings();

        // The other instance read the file before this one registers, and writes it after
        ConfigFileJsonSchema4 otherConfig = ConfigFileJsonSchema4.FromFile(settingsFile);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> register = Task.FromResult(false);
        FileStream? settingsLock = PersistentFile.Lock(settingsFile);
        try
        {
            _ = settingsLock.Should().NotBeNull();
            register = Task.Run(
                () =>
                {
                    started.SetResult();
                    return Process.RegisterInvalidFiles(
                        [CreateResult(failed, SidecarFile.StatesType.VerifyFailed)],
                        settingsFile
                    );
                },
                TestContext.Current.CancellationToken
            );
            await started.Task.WaitAsync(TestContext.Current.CancellationToken);
            await Task.Delay(300, TestContext.Current.CancellationToken);
            _ = otherConfig.ProcessOptions.FileIgnoreList.Add(other);
            ConfigFileJsonSchema4.ToFile(settingsFile, otherConfig);
        }
        finally
        {
            if (settingsLock != null)
            {
                await settingsLock.DisposeAsync();
            }
            _ = await register;
        }

        _ = (await register).Should().BeTrue();
        _ = ReadIgnoreList(settingsFile).Should().BeEquivalentTo(failed, other);
    }

    // An instance of another user leaves a lock file this one cannot write
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RegisterInvalidFiles_LockNotReleased_IsRetriedOnNextCall(bool readOnly)
    {
        Assert.SkipWhen(readOnly && OperatingSystem.IsWindows(), "Unix file modes");
        (string settingsFile, string failed, _) = CreateSharedSettings();
        if (readOnly && !OperatingSystem.IsWindows())
        {
            File.WriteAllText(settingsFile + ".lock", string.Empty);
            File.SetUnixFileMode(settingsFile + ".lock", UnixFileMode.UserRead);
        }
        using (FileStream? settingsLock = PersistentFile.Lock(settingsFile))
        {
            _ = settingsLock.Should().NotBeNull();
            _ = Process
                .RegisterInvalidFiles(
                    [CreateResult(failed, SidecarFile.StatesType.VerifyFailed)],
                    settingsFile
                )
                .Should()
                .BeFalse();
            _ = ReadIgnoreList(settingsFile).Should().BeEmpty();
        }

        _ = Process.RegisterInvalidFiles([], settingsFile).Should().BeTrue();
        _ = ReadIgnoreList(settingsFile).Should().Equal(failed);
    }

    // A settings file in a read-only folder is written in place, without a lock beside it
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void RegisterInvalidFiles_ReadOnlyFolder_IsWritten()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix folder modes");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Root ignores folder modes");
        (string settingsFile, string failed, _) = CreateSharedSettings();
        UnixFileMode mode = File.GetUnixFileMode(_directory);
        File.SetUnixFileMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            _ = Process
                .RegisterInvalidFiles(
                    [CreateResult(failed, SidecarFile.StatesType.VerifyFailed)],
                    settingsFile
                )
                .Should()
                .BeTrue();
        }
        finally
        {
            File.SetUnixFileMode(_directory, mode);
        }
        _ = ReadIgnoreList(settingsFile).Should().Equal(failed);
    }

    private (string SettingsFile, string Failed, string Other) CreateSharedSettings()
    {
        string settingsFile = Path.Combine(_directory, "settings.json");
        string failed = Path.Combine(_directory, "failed.mkv");
        string other = Path.Combine(_directory, "other.mkv");
        File.WriteAllText(failed, string.Empty);
        File.WriteAllText(other, string.Empty);
        ConfigFileJsonSchema4 config = new();
        config.SetDefaults();
        ConfigFileJsonSchema4.ToFile(settingsFile, config);
        return (settingsFile, failed, other);
    }

    private static HashSet<string> ReadIgnoreList(string settingsFile) =>
        ConfigFileJsonSchema4.FromFile(settingsFile).ProcessOptions.FileIgnoreList;

    [Fact]
    public void RegisterInvalidFiles_SettingsUnreadable_KeepsTheFileAndRetries()
    {
        string settingsFile = Path.Combine(_directory, "settings.json");
        string failed = Path.Combine(_directory, "failed.mkv");
        File.WriteAllText(failed, string.Empty);
        File.WriteAllText(settingsFile, "{ half an edit");

        _ = Process
            .RegisterInvalidFiles(
                [CreateResult(failed, SidecarFile.StatesType.VerifyFailed)],
                settingsFile
            )
            .Should()
            .BeFalse();
        _ = File.ReadAllText(settingsFile).Should().Be("{ half an edit");

        ConfigFileJsonSchema4.WriteDefaultsToFile(settingsFile);
        _ = Process.RegisterInvalidFiles([], settingsFile).Should().BeTrue();
        _ = ConfigFileJsonSchema4
            .FromFile(settingsFile)
            .ProcessOptions.FileIgnoreList.Should()
            .Equal(failed);
    }

    [Fact]
    public void RegisterInvalidFiles_WildcardAndHiddenEntries_AreMatchedLiterally()
    {
        // Wildcard characters are only legal in names on Linux
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Wildcard characters are not legal in names");
        File.WriteAllText(Path.Combine(_directory, "Whats.mkv"), string.Empty);
        File.WriteAllText(Path.Combine(_directory, ".Hidden.mkv"), string.Empty);
        string wildcard = Path.Combine(_directory, "What?.mkv");
        string hidden = Path.Combine(_directory, ".HIDDEN.MKV");
        Program.Config.ProcessOptions.FileIgnoreList.UnionWith([wildcard, hidden]);

        _ = Process
            .RegisterInvalidFiles([], Path.Combine(_directory, "settings.json"))
            .Should()
            .BeTrue();
        _ = Program.Config.ProcessOptions.FileIgnoreList.Should().Equal(hidden);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void RegisterInvalidFiles_UnreadableFolder_KeepsEntry()
    {
        // Root bypasses the mode, and Windows has no mode
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess,
            "A privileged process or Windows reads a locked folder"
        );
        string folder = Path.Combine(_directory, "locked");
        _ = Directory.CreateDirectory(folder);
        string entry = Path.Combine(folder, "a.mkv");
        File.WriteAllText(entry, string.Empty);
        _ = Program.Config.ProcessOptions.FileIgnoreList.Add(entry);
        File.SetUnixFileMode(folder, UnixFileMode.None);
        try
        {
            // A DAC-override capability still reads the folder, so the exception path is not reached
            Assert.SkipWhen(File.Exists(entry), "The process can still read the locked folder");
            _ = Process
                .RegisterInvalidFiles([], Path.Combine(_directory, "settings.json"))
                .Should()
                .BeTrue();
            _ = Program.Config.ProcessOptions.FileIgnoreList.Should().Equal(entry);
        }
        finally
        {
            File.SetUnixFileMode(
                folder,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            );
        }
    }
}
