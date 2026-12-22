using System.Diagnostics;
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
                [$"\"{Path.Combine(_directory, "missing")}\""],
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
        Monitor monitor = new();

        _ = (await RunMonitorUntilAsync(monitor, _directory, () => !Directory.Exists(empty)))
            .Should()
            .BeTrue();

        _ = Directory.Exists(empty).Should().BeFalse();
    }

    [Fact]
    public async Task Created_Folder_Is_Queued_And_Processed()
    {
        string empty = NewEmptyFolder("media");
        Monitor monitor = new() { SettleTime = TimeSpan.Zero };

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
        Monitor monitor = new() { SettleTime = settleTime };
        Stopwatch stopwatch = Stopwatch.StartNew();

        monitor.OnChanged(Changed(WatcherChangeTypes.Created, Path.Combine(_directory, "media")));
        _ = (await RunMonitorUntilAsync(monitor, _directory, () => !Directory.Exists(empty)))
            .Should()
            .BeTrue();

        _ = Directory.Exists(empty).Should().BeFalse();
        _ = stopwatch.Elapsed.Should().BeGreaterThanOrEqualTo(settleTime);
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
    public void Temp_Sidecar_And_Missing_Paths_Are_Not_Queued(string fileName)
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
        Monitor monitor = new() { SettleTime = TimeSpan.Zero };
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
    public async Task Unreadable_Path_Delays_Its_Folder_And_Monitoring_Continues(bool denyFile)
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
        Monitor monitor = new() { SettleTime = TimeSpan.Zero };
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
    public async Task ProcessChanges_Missing_Folder_Is_Skipped_And_The_Rest_Processed()
    {
        string empty = NewEmptyFolder("media");

        _ = (
            await Monitor.ProcessChangesAsync(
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
                await Monitor.ProcessChangesAsync(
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

    [Fact]
    public async Task ProcessChanges_Stopped_Returns_False()
    {
        string empty = NewEmptyFolder("media");

        _ = (
            await Monitor.ProcessChangesAsync(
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
