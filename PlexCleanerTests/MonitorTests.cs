using System.Diagnostics;
using System.Runtime.Versioning;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;
using Monitor = PlexCleaner.Monitor;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class MonitorTests : IDisposable
{
    private const string QueuedMessage = "Adding folder to processing queue";
    private const string UpdatedMessage = "Updating timestamp for folder in processing queue";
    private static readonly TimeSpan s_bound = TimeSpan.FromSeconds(30);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly bool _deleteEmptyFolders = Program.Config.ProcessOptions.DeleteEmptyFolders;
    private readonly HashSet<string> _ignoreList = Program.Config.ProcessOptions.FileIgnoreList;
    private readonly bool _preProcess = Program.Options.PreProcess;
    private readonly string _resultsFile = Program.Options.ResultsFile;
    private readonly int _threadCount = Program.Options.ThreadCount;

    public MonitorTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.ProcessOptions.FileIgnoreList = [with(StringComparer.OrdinalIgnoreCase)];
        Program.Config.ProcessOptions.DeleteEmptyFolders = true;
        Program.Options.PreProcess = false;
        Program.Options.ResultsFile = string.Empty;
        Program.Options.ThreadCount = 1;
    }

    public void Dispose()
    {
        Program.Config.ProcessOptions.DeleteEmptyFolders = _deleteEmptyFolders;
        Program.Config.ProcessOptions.FileIgnoreList = _ignoreList;
        Program.Options.PreProcess = _preProcess;
        Program.Options.ResultsFile = _resultsFile;
        Program.Options.ThreadCount = _threadCount;
        Directory.Delete(_directory, true);
    }

    private static FileSystemEventArgs Changed(WatcherChangeTypes changeType, string path) =>
        new(changeType, Path.GetDirectoryName(path)!, Path.GetFileName(path));

    // Windows and macOS can report the test's own setup after the watcher starts
    private static void IgnoreEvents(FileSystemWatcher watcher) => watcher.Filter = "none";

    private string NewEmptyFolder(string parent)
    {
        string folder = Path.Combine(_directory, parent, "empty");
        _ = Directory.CreateDirectory(folder);
        return folder;
    }

    private static async Task<bool> RunMonitorUntilAsync(
        Monitor monitor,
        string folder,
        Func<bool> condition
    )
    {
        using CancellationTokenSource cancelSource = new();
        Task<bool> monitorTask = Task.Run(
            () => monitor.MonitorFoldersAsync([folder], CancellationToken.None, cancelSource.Token),
            TestContext.Current.CancellationToken
        );
        _ = SpinWait.SpinUntil(condition, s_bound);
        await cancelSource.CancelAsync();
        return await monitorTask;
    }

    [Fact]
    public async Task MonitorFolders_Missing_Folder_Fails()
    {
        Monitor monitor = new();

        _ = (
            await monitor.MonitorFoldersAsync(
                [Path.Combine(_directory, "missing")],
                TestContext.Current.CancellationToken,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();
    }

    [Fact]
    public async Task MonitorFolders_Failure_Disposes_Created_Watchers()
    {
        List<FileSystemWatcher> created = [];
        Monitor monitor = new() { WatcherCreated = created.Add };

        _ = (
            await monitor.MonitorFoldersAsync(
                [_directory, Path.Combine(_directory, "missing")],
                TestContext.Current.CancellationToken,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeFalse();

        _ = created.Should().ContainSingle();
        _ = created[0]
            .Invoking(watcher => watcher.EnableRaisingEvents = true)
            .Should()
            .Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task MonitorFolders_PreProcess_Processes_Monitored_Folder()
    {
        Program.Options.PreProcess = true;
        string empty = NewEmptyFolder("media");
        Monitor monitor = new() { WatcherCreated = IgnoreEvents };

        _ = (await RunMonitorUntilAsync(monitor, _directory, () => !Directory.Exists(empty)))
            .Should()
            .BeTrue();

        _ = Directory.Exists(empty).Should().BeFalse();
    }

    [Fact]
    public async Task Created_Folder_Is_Queued_And_Processed()
    {
        string empty = NewEmptyFolder("media");
        Monitor monitor = new() { SettleTime = TimeSpan.Zero, WatcherCreated = IgnoreEvents };

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            monitor.OnChanged(
                Changed(WatcherChangeTypes.Created, Path.Combine(_directory, "media"))
            )
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message => message.Contains(QueuedMessage));
        _ = (await RunMonitorUntilAsync(monitor, _directory, () => !Directory.Exists(empty)))
            .Should()
            .BeTrue();
        _ = Directory.Exists(empty).Should().BeFalse();
    }

    [Fact]
    public async Task Queued_Folder_Waits_For_The_Settle_Time()
    {
        string empty = NewEmptyFolder("media");
        TimeSpan settleTime = TimeSpan.FromSeconds(3);
        Monitor monitor = new() { SettleTime = settleTime, WatcherCreated = IgnoreEvents };
        Stopwatch stopwatch = Stopwatch.StartNew();

        monitor.OnChanged(Changed(WatcherChangeTypes.Created, Path.Combine(_directory, "media")));
        _ = (await RunMonitorUntilAsync(monitor, _directory, () => !Directory.Exists(empty)))
            .Should()
            .BeTrue();

        _ = Directory.Exists(empty).Should().BeFalse();
        _ = stopwatch.Elapsed.Should().BeGreaterThanOrEqualTo(settleTime);
    }

    [Fact]
    public async Task Busy_File_Holds_Back_Its_Folder_Until_Released()
    {
        string empty = NewEmptyFolder("media");
        string media = Path.Combine(_directory, "media");
        await using FileStream busy = new(
            Path.Combine(media, "movie.txt"),
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None
        );
        int delays = 0;
        bool existedWhileBusy = false;
        Monitor monitor = new() { SettleTime = TimeSpan.Zero, WatcherCreated = IgnoreEvents };
        monitor.OnChanged(Changed(WatcherChangeTypes.Created, media));

        _ = await LogCapture.CaptureAsync(
            async () =>
                _ = await RunMonitorUntilAsync(monitor, _directory, () => !Directory.Exists(empty)),
            logEvent =>
            {
                if (
                    logEvent.MessageTemplate.Text.StartsWith(
                        "Files in folder are in use",
                        StringComparison.Ordinal
                    )
                    && ++delays == 2
                )
                {
                    existedWhileBusy = Directory.Exists(empty);
                    busy.Close();
                }
            }
        );

        _ = delays.Should().Be(2);
        _ = existedWhileBusy.Should().BeTrue();
        _ = Directory.Exists(empty).Should().BeFalse();
    }

    [Fact]
    public void Repeated_Change_Updates_Rather_Than_Requeues_The_Folder()
    {
        string media = Path.Combine(_directory, "media");
        _ = Directory.CreateDirectory(media);
        string file = Path.Combine(media, "movie.mkv");
        File.WriteAllBytes(file, []);
        Monitor monitor = new();

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
        {
            monitor.OnChanged(Changed(WatcherChangeTypes.Created, file));
            monitor.OnChanged(Changed(WatcherChangeTypes.Changed, file));
        });

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message => message.Contains(QueuedMessage) && message.Contains(media));
        _ = LogCapture
            .Messages(events, LogEventLevel.Verbose)
            .Should()
            .ContainSingle(message => message.Contains(UpdatedMessage));
    }

    [Theory]
    [InlineData("movie.tmp1")]
    [InlineData("movie.PlexCleaner")]
    [InlineData("missing.mkv")]
    internal void Temp_Sidecar_And_Missing_Paths_Are_Not_Queued(string fileName)
    {
        string file = Path.Combine(_directory, fileName);
        if (!fileName.StartsWith("missing", StringComparison.Ordinal))
        {
            File.WriteAllBytes(file, []);
        }
        Monitor monitor = new();

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            monitor.OnChanged(Changed(WatcherChangeTypes.Created, file))
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .NotContain(message => message.Contains(QueuedMessage));
    }

    [Fact]
    public void Deleted_Path_Is_Not_Queued()
    {
        Monitor monitor = new();

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            monitor.OnChanged(Changed(WatcherChangeTypes.Deleted, _directory))
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .NotContain(message => message.Contains(QueuedMessage));
    }

    [Fact]
    public void Renamed_Folder_Queues_The_New_Name()
    {
        string media = Path.Combine(_directory, "media");
        _ = Directory.CreateDirectory(media);
        Monitor monitor = new();

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            monitor.OnRenamed(
                new RenamedEventArgs(WatcherChangeTypes.Renamed, _directory, "media", "old")
            )
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message => message.Contains(QueuedMessage) && message.Contains(media));
    }

    [Fact]
    public async Task Deleted_Folder_Is_Dropped_From_The_Queue()
    {
        string media = Path.Combine(_directory, "media");
        _ = Directory.CreateDirectory(media);
        string empty = NewEmptyFolder("other");
        Monitor monitor = new() { SettleTime = TimeSpan.Zero, WatcherCreated = IgnoreEvents };
        monitor.OnChanged(Changed(WatcherChangeTypes.Created, media));
        monitor.OnChanged(Changed(WatcherChangeTypes.Created, Path.Combine(_directory, "other")));
        Directory.Delete(media);

        _ = (await RunMonitorUntilAsync(monitor, _directory, () => !Directory.Exists(empty)))
            .Should()
            .BeTrue();
        _ = Directory.CreateDirectory(media);
        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            monitor.OnChanged(Changed(WatcherChangeTypes.Created, media))
        );

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Should()
            .ContainSingle(message => message.Contains(QueuedMessage) && message.Contains(media));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [UnsupportedOSPlatform("windows")]
    public async Task Denied_Path_Does_Not_End_Monitoring(bool denyFile)
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess,
            "The test needs file modes that deny access"
        );
        string denied = Path.Combine(_directory, "denied");
        _ = Directory.CreateDirectory(denied);
        string file = Path.Combine(denied, "movie.mkv");
        File.WriteAllBytes(file, []);
        string empty = NewEmptyFolder("other");
        Monitor monitor = new() { SettleTime = TimeSpan.Zero, WatcherCreated = IgnoreEvents };
        monitor.OnChanged(Changed(WatcherChangeTypes.Created, denied));
        string target = denyFile ? file : denied;
        UnixFileMode mode = File.GetUnixFileMode(target);
        File.SetUnixFileMode(target, UnixFileMode.None);
        try
        {
            using CancellationTokenSource cancelSource = new();
            Task<bool> monitorTask = monitor.MonitorFoldersAsync(
                [Path.Combine(_directory, "other")],
                CancellationToken.None,
                cancelSource.Token
            );
            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            monitor.OnChanged(
                Changed(WatcherChangeTypes.Created, Path.Combine(_directory, "other"))
            );
            _ = SpinWait.SpinUntil(
                () => !Directory.Exists(empty) || monitorTask.IsCompleted,
                s_bound
            );
            await cancelSource.CancelAsync();

            _ = (await monitorTask).Should().BeTrue();
            _ = Directory.Exists(empty).Should().BeFalse();
        }
        finally
        {
            File.SetUnixFileMode(target, mode);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task Denied_File_Does_Not_Hold_Back_Its_Folder()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess,
            "The test needs file modes that deny access"
        );
        string empty = NewEmptyFolder("media");
        string media = Path.Combine(_directory, "media");
        string file = Path.Combine(media, "movie.txt");
        File.WriteAllBytes(file, []);
        File.SetUnixFileMode(file, UnixFileMode.None);
        Monitor monitor = new() { SettleTime = TimeSpan.Zero, WatcherCreated = IgnoreEvents };
        monitor.OnChanged(Changed(WatcherChangeTypes.Created, media));

        _ = (await RunMonitorUntilAsync(monitor, _directory, () => !Directory.Exists(empty)))
            .Should()
            .BeTrue();

        _ = Directory.Exists(empty).Should().BeFalse();
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task Folder_That_Cannot_Be_Listed_Is_Processed_Once_It_Can()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess,
            "The test needs file modes that deny access"
        );
        string empty = NewEmptyFolder("media");
        string media = Path.Combine(_directory, "media");
        string denied = Path.Combine(media, "denied");
        _ = Directory.CreateDirectory(denied);
        File.WriteAllBytes(Path.Combine(denied, "movie.txt"), []);
        UnixFileMode mode = File.GetUnixFileMode(denied);
        File.SetUnixFileMode(denied, UnixFileMode.None);
        Monitor monitor = new() { SettleTime = TimeSpan.Zero, WatcherCreated = IgnoreEvents };
        try
        {
            _ = (
                await monitor.ProcessChangesAsync(
                    [media],
                    TestContext.Current.CancellationToken,
                    TestContext.Current.CancellationToken
                )
            )
                .Should()
                .BeTrue();
            _ = Directory.Exists(empty).Should().BeTrue();
        }
        finally
        {
            File.SetUnixFileMode(denied, mode);
        }

        string watched = Path.Combine(_directory, "watched");
        _ = Directory.CreateDirectory(watched);
        _ = (await RunMonitorUntilAsync(monitor, watched, () => !Directory.Exists(empty)))
            .Should()
            .BeTrue();
        _ = Directory.Exists(empty).Should().BeFalse();
    }

    [Fact]
    public void DeleteEmptyFolders_Missing_Folder_Does_Not_Stop_The_Rest()
    {
        string empty = NewEmptyFolder("media");

        _ = PlexCleaner
            .Process.DeleteEmptyFolders(
                [Path.Combine(_directory, "missing"), Path.Combine(_directory, "media")],
                TestContext.Current.CancellationToken
            )
            .Should()
            .BeFalse();

        _ = Directory.Exists(empty).Should().BeFalse();
    }

    [Fact]
    public async Task ProcessChanges_Missing_Folder_Is_Skipped_And_The_Rest_Processed()
    {
        string empty = NewEmptyFolder("media");

        _ = (
            await new Monitor().ProcessChangesAsync(
                [Path.Combine(_directory, "missing"), Path.Combine(_directory, "media")],
                TestContext.Current.CancellationToken,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = Directory.Exists(empty).Should().BeFalse();
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task ProcessChanges_Empty_Folder_Delete_Failure_Does_Not_End_Monitoring()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess,
            "The test needs file modes that deny access"
        );
        string empty = NewEmptyFolder("media");
        string media = Path.Combine(_directory, "media");
        UnixFileMode mode = File.GetUnixFileMode(media);
        File.SetUnixFileMode(media, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            _ = (
                await new Monitor().ProcessChangesAsync(
                    [media],
                    TestContext.Current.CancellationToken,
                    TestContext.Current.CancellationToken
                )
            )
                .Should()
                .BeTrue();
            _ = Directory.Exists(empty).Should().BeTrue();
        }
        finally
        {
            File.SetUnixFileMode(media, mode);
        }
    }

    private string NewUnwantedFile(params string[] path)
    {
        string file = Path.Combine([_directory, .. path]);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, []);
        return file;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessChanges_Deletes_The_Settled_Folder_It_Emptied(bool nested)
    {
        string disc = Path.GetDirectoryName(NewUnwantedFile("media", "season", "disc", "a.junk"))!;
        string season = Path.GetDirectoryName(disc)!;
        string media = Path.GetDirectoryName(season)!;
        string created = Path.Combine(media, "created");
        _ = Directory.CreateDirectory(created);

        await ProcessMonitoredAsync(nested ? [media, season] : [media], [disc, created]);

        _ = Directory.Exists(disc).Should().BeFalse();
        _ = Directory.Exists(season).Should().Be(nested);
        _ = Directory.Exists(created).Should().BeTrue();
        _ = Directory.Exists(media).Should().BeTrue();
    }

    // On Windows the delete of the last file queues its folder again while the pass runs
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessChanges_Cleans_Up_Inside_A_Nested_Monitored_Folder(bool queuedAgain)
    {
        string disc = Path.GetDirectoryName(NewUnwantedFile("media", "season", "disc", "a.junk"))!;
        string season = Path.GetDirectoryName(disc)!;
        string media = Path.GetDirectoryName(season)!;

        await ProcessMonitoredAsync([media, season], [media, season], queuedAgain ? disc : null);

        _ = Directory.Exists(disc).Should().BeFalse();
        _ = Directory.Exists(season).Should().BeTrue();
    }

    private static async Task ProcessMonitoredAsync(
        List<string> monitored,
        List<string> settled,
        string? queuedDuringPass = null
    )
    {
        Monitor monitor = new()
        {
            SettleTime = TimeSpan.FromHours(1),
            WatcherCreated = IgnoreEvents,
        };
        using CancellationTokenSource cancelSource = new();
        Task<bool> monitorTask = monitor.MonitorFoldersAsync(
            monitored,
            CancellationToken.None,
            cancelSource.Token
        );

        bool processed = false;
        _ = await LogCapture.CaptureAsync(
            async () =>
                processed = await monitor.ProcessChangesAsync(
                    settled,
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                ),
            logEvent =>
            {
                if (
                    queuedDuringPass != null
                    && logEvent.MessageTemplate.Text.StartsWith(
                        "Processing changes in",
                        StringComparison.Ordinal
                    )
                )
                {
                    monitor.OnChanged(Changed(WatcherChangeTypes.Changed, queuedDuringPass));
                }
            }
        );
        await cancelSource.CancelAsync();

        _ = processed.Should().BeTrue();
        _ = (await monitorTask).Should().BeTrue();
    }

    [Fact]
    public async Task MonitorFolders_Publishes_The_Pending_Folder_Count()
    {
        const string Gauge = "plexcleaner.monitor.folders.pending";
        string first = NewEmptyFolder("first");
        string second = NewEmptyFolder("second");
        string watched = NewEmptyFolder("watched");
        Monitor monitor = new()
        {
            SettleTime = TimeSpan.FromHours(1),
            WatcherCreated = IgnoreEvents,
        };
        using CancellationTokenSource cancelSource = new();
        Task<bool> monitorTask = monitor.MonitorFoldersAsync(
            [watched],
            CancellationToken.None,
            cancelSource.Token
        );

        _ = MetricsTests.ReadGauge(Gauge).Should().Equal((null, 0L));
        monitor.OnChanged(Changed(WatcherChangeTypes.Changed, first));
        monitor.OnChanged(Changed(WatcherChangeTypes.Changed, second));
        monitor.OnChanged(Changed(WatcherChangeTypes.Changed, second));
        _ = MetricsTests.ReadGauge(Gauge).Should().Equal((null, 2L));

        await cancelSource.CancelAsync();
        _ = (await monitorTask).Should().BeTrue();
        _ = MetricsTests.ReadGauge(Gauge).Should().BeEmpty();
    }

    // A watcher event starts with the path the watcher was given
    [Fact]
    public async Task MonitorFolders_RelativePath_Deletes_The_Folder_It_Emptied()
    {
        string season = Path.GetDirectoryName(NewUnwantedFile("media", "season", "a.junk"))!;
        string media = Path.GetDirectoryName(season)!;
        List<FileSystemWatcher> created = [];
        Monitor monitor = new() { SettleTime = TimeSpan.Zero, WatcherCreated = created.Add };
        bool queued = false;

        _ = (
            await RunMonitorUntilAsync(
                monitor,
                Path.GetRelativePath(Directory.GetCurrentDirectory(), media),
                () =>
                {
                    if (!queued && created is [{ EnableRaisingEvents: true }])
                    {
                        monitor.OnChanged(
                            new FileSystemEventArgs(
                                WatcherChangeTypes.Changed,
                                created[0].Path,
                                "season"
                            )
                        );
                        queued = true;
                    }
                    return !Directory.Exists(season);
                }
            )
        )
            .Should()
            .BeTrue();

        _ = Directory.Exists(season).Should().BeFalse();
        _ = Directory.Exists(media).Should().BeTrue();
    }

    [Fact]
    public async Task ProcessChanges_Leaves_A_Queued_Subfolder()
    {
        string settled = NewUnwantedFile("media", "settled.junk");
        string copying = NewUnwantedFile("media", "season", "disc", "copying.junk");
        string sibling = NewUnwantedFile("media", "season 2", "settled.junk");
        string empty = NewEmptyFolder("media");
        string target = Path.Combine(_directory, "media", "target");
        _ = Directory.CreateDirectory(target);
        Monitor monitor = new();
        monitor.OnChanged(
            Changed(WatcherChangeTypes.Changed, Path.Combine(_directory, "media", "season"))
        );
        monitor.OnChanged(Changed(WatcherChangeTypes.Created, target));

        _ = (
            await monitor.ProcessChangesAsync(
                [Path.Combine(_directory, "media")],
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = File.Exists(settled).Should().BeFalse();
        _ = File.Exists(sibling).Should().BeFalse();
        _ = File.Exists(copying).Should().BeTrue();
        _ = Directory.Exists(empty).Should().BeFalse();
        _ = Directory.Exists(target).Should().BeTrue();
    }

    [Fact]
    public async Task ProcessChanges_Processes_A_Settled_Subfolder_Of_A_Queued_Folder()
    {
        string settled = NewUnwantedFile("media", "season", "settled.junk");
        Monitor monitor = new();
        monitor.OnChanged(Changed(WatcherChangeTypes.Changed, Path.Combine(_directory, "media")));

        _ = (
            await monitor.ProcessChangesAsync(
                [Path.Combine(_directory, "media", "season")],
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();

        _ = File.Exists(settled).Should().BeFalse();
    }

    [Fact]
    public async Task ProcessChanges_Nested_Folders_Process_A_File_Once()
    {
        string file = NewUnwantedFile("media", "season", "movie.junk");

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            _ = await new Monitor().ProcessChangesAsync(
                [Path.Combine(_directory, "media"), Path.Combine(_directory, "media", "season")],
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        );

        _ = File.Exists(file).Should().BeFalse();
        _ = LogCapture.Messages(events, LogEventLevel.Error).Should().BeEmpty();
    }

    [Fact]
    public void Folders_Differing_In_Case_Are_Queued_Separately_On_Linux()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test needs case-sensitive paths");
        string lower = Path.Combine(_directory, "media");
        string upper = Path.Combine(_directory, "Media");
        _ = Directory.CreateDirectory(lower);
        _ = Directory.CreateDirectory(upper);
        Monitor monitor = new();

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
        {
            monitor.OnChanged(Changed(WatcherChangeTypes.Created, lower));
            monitor.OnChanged(Changed(WatcherChangeTypes.Created, upper));
        });

        _ = LogCapture
            .Messages(events, LogEventLevel.Information)
            .Count(message => message.Contains(QueuedMessage, StringComparison.Ordinal))
            .Should()
            .Be(2);
    }

    [Fact]
    public async Task SetLastWriteTime_Unchanged_Raises_No_Change_Event()
    {
        string file = NewUnwantedFile("media", "movie.mkv");
        bool restore = Program.Config.ProcessOptions.RestoreFileTimestamp;
        Program.Config.ProcessOptions.RestoreFileTimestamp = true;
        try
        {
            ProcessFile processFile = new(file);
            using FileSystemWatcher watcher = new(Path.GetDirectoryName(file)!);
            watcher.NotifyFilter = NotifyFilters.LastWrite;
            List<string> changes = [];
            watcher.Changed += (_, e) =>
            {
                lock (changes)
                {
                    changes.Add(e.Name!);
                }
            };
            watcher.EnableRaisingEvents = true;

            // Events arrive in order, so a marker's event proves that every earlier one has arrived
            void WaitForMarker(string name)
            {
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, name), "x");
                _ = SpinWait
                    .SpinUntil(
                        () =>
                        {
                            lock (changes)
                            {
                                return changes.Contains(name);
                            }
                        },
                        s_bound
                    )
                    .Should()
                    .BeTrue();
            }

            WaitForMarker("before");
            lock (changes)
            {
                changes.Clear();
            }

            _ = (
                await processFile.SetLastWriteTimeUtcAsync(
                    processFile.FileInfo.LastWriteTimeUtc,
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                )
            )
                .Should()
                .BeTrue();

            WaitForMarker("after");
            lock (changes)
            {
                _ = changes.Should().NotContain(Path.GetFileName(file));
            }
        }
        finally
        {
            Program.Config.ProcessOptions.RestoreFileTimestamp = restore;
        }
    }

    [Fact]
    public async Task ProcessChanges_Stopped_Returns_False()
    {
        string empty = NewEmptyFolder("media");

        _ = (
            await new Monitor().ProcessChangesAsync(
                [Path.Combine(_directory, "media")],
                CancellationToken.None,
                new CancellationToken(true)
            )
        )
            .Should()
            .BeFalse();

        _ = Directory.Exists(empty).Should().BeTrue();
    }
}
