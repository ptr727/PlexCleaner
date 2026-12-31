using System.Diagnostics.Metrics;

namespace PlexCleaner;

internal static class Metrics
{
    internal enum Operation
    {
        CaptionScan,
        BitrateScan,
        InterlaceScan,
        Verify,
        ReEncode,
        DeInterlace,
    }

    private static readonly Meter s_meter = new("PlexCleaner.Process");

    // Cumulative for the process lifetime, not reset between runs.
    private static readonly Counter<long> s_filesCompleted = s_meter.CreateCounter<long>(
        "plexcleaner.files.completed",
        description: "Files finished, any outcome"
    );
    private static readonly Counter<long> s_filesModified = s_meter.CreateCounter<long>(
        "plexcleaner.files.modified",
        description: "Files whose media was changed"
    );
    private static readonly Counter<long> s_filesErrors = s_meter.CreateCounter<long>(
        "plexcleaner.files.errors",
        description: "Files that errored"
    );
    private static readonly Counter<long> s_filesVerifyFailed = s_meter.CreateCounter<long>(
        "plexcleaner.files.verifyfailed",
        description: "Files that failed verification"
    );
    private static readonly Counter<long> s_filesProcessed = s_meter.CreateCounter<long>(
        "plexcleaner.files.processed",
        description: "Per-outcome tally, tagged by each State flag set"
    );

    private static readonly Histogram<double> s_fileDuration = s_meter.CreateHistogram<double>(
        "plexcleaner.file.duration",
        unit: "ms",
        description: "Per-file wall-clock time"
    );
    private static readonly Histogram<double> s_toolDuration = s_meter.CreateHistogram<double>(
        "plexcleaner.tool.duration",
        unit: "ms",
        description: "Per media-tool invocation time, tagged by tool"
    );

    // Run-scoped state, reset by BeginRun, read by the observable gauges.
    private static long s_runFilesTotal;
    private static long s_runBytesTotal;
    private static long s_runInflight;
    private static RunWork s_runWork = new(TimeProvider.System);

    // Set only while folders are monitored, since no other command has a queue.
    private static Func<int>? s_pendingFolders;

    // The current file's size, set in the file's flow so StartOperation can weight by it.
    private static readonly AsyncLocal<long> s_currentFileSize = new();

    // Each State flag (minus None) with its tag, pre-built once so RecordStates allocates nothing per file.
    private static readonly (
        SidecarFile.StatesType Flag,
        KeyValuePair<string, object?> Tag
    )[] s_stateTags =
    [
        .. Enum.GetValues<SidecarFile.StatesType>()
            .Where(flag => flag != SidecarFile.StatesType.None)
            .Select(flag => (flag, new KeyValuePair<string, object?>("state", flag.ToString()))),
    ];

    // Each tool with its pre-built tag, so RecordToolDuration allocates nothing per invocation.
    private static readonly Dictionary<
        MediaTool.ToolType,
        KeyValuePair<string, object?>
    > s_toolTags = Enum.GetValues<MediaTool.ToolType>()
        .ToDictionary(
            tool => tool,
            tool => new KeyValuePair<string, object?>("tool", tool.ToString())
        );

    private static readonly KeyValuePair<string, object?>[] s_operationTags =
    [
        .. Enum.GetValues<Operation>()
            .Select(operation => new KeyValuePair<string, object?>(
                "operation",
                operation.ToString()
            )),
    ];

    static Metrics()
    {
        _ = s_meter.CreateObservableGauge(
            "plexcleaner.files.total",
            () => Interlocked.Read(ref s_runFilesTotal),
            description: "Files in the current run"
        );
        _ = s_meter.CreateObservableGauge(
            "plexcleaner.files.inflight",
            () => Interlocked.Read(ref s_runInflight),
            description: "Files currently processing"
        );
        _ = s_meter.CreateObservableGauge(
            "plexcleaner.operations.inflight",
            MeasureOperations,
            description: "Heavy operations currently running, tagged by operation"
        );
        _ = s_meter.CreateObservableGauge(
            "plexcleaner.monitor.folders.pending",
            MeasurePendingFolders,
            description: "Changed folders waiting to be processed, in monitor mode"
        );
        _ = s_meter.CreateObservableGauge(
            "plexcleaner.threads.configured",
            () => (long)(Program.Options?.ThreadCount ?? 0),
            description: "Configured worker threads"
        );
        _ = s_meter.CreateObservableGauge(
            "plexcleaner.bytes.total",
            () => Interlocked.Read(ref s_runBytesTotal),
            unit: "By",
            description: "Sum of input sizes in the current run"
        );
        _ = s_meter.CreateObservableGauge(
            "plexcleaner.work.total",
            () => Volatile.Read(ref s_runWork).BytesTotal,
            unit: "By",
            description: "Operation work discovered, file size added per heavy operation, grows as the path unfolds"
        );
        _ = s_meter.CreateObservableGauge(
            "plexcleaner.work.completed",
            () => Volatile.Read(ref s_runWork).BytesCompleted,
            unit: "By",
            description: "Operation work finished, file size added per completed heavy operation"
        );
        _ = s_meter.CreateObservableGauge(
            "plexcleaner.progress.ratio",
            () => Measure(ComputeProgress()),
            description: "Time spent on heavy operations over their estimated total time [0..1]"
        );
        _ = s_meter.CreateObservableGauge(
            "plexcleaner.eta.seconds",
            () => Measure(ComputeEtaSeconds()),
            unit: "s",
            description: "Estimated time until the running heavy operations finish"
        );
    }

    // Reset the run-scoped gauges, called once per ProcessFilesAsync run.
    internal static void BeginRun(
        long totalFiles,
        long totalBytes,
        TimeProvider? timeProvider = null
    )
    {
        _ = Interlocked.Exchange(ref s_runFilesTotal, totalFiles);
        _ = Interlocked.Exchange(ref s_runBytesTotal, totalBytes);
        _ = Interlocked.Exchange(ref s_runInflight, 0);
        Volatile.Write(ref s_runWork, new RunWork(timeProvider ?? TimeProvider.System));
    }

    internal static void FileStarted(long sizeBytes)
    {
        s_currentFileSize.Value = sizeBytes;
        _ = Interlocked.Increment(ref s_runInflight);
    }

    internal static void FileInflightDone()
    {
        s_currentFileSize.Value = 0;
        _ = Interlocked.Decrement(ref s_runInflight);
    }

    // A heavy full-file operation started, disposing it before Complete aborts it.
    internal static RunningOperation StartOperation(Operation operation) =>
        Volatile.Read(ref s_runWork).Start(operation, s_currentFileSize.Value);

    internal static void MonitorStarted(Func<int> pendingFolders) =>
        Volatile.Write(ref s_pendingFolders, pendingFolders);

    internal static void MonitorStopped() => Volatile.Write(ref s_pendingFolders, null);

    internal static void FileCompleted(TimeSpan wall)
    {
        s_filesCompleted.Add(1);
        s_fileDuration.Record(wall.TotalMilliseconds);
    }

    internal static void FileErrored() => s_filesErrors.Add(1);

    internal static void RecordModified() => s_filesModified.Add(1);

    internal static void RecordVerifyFailed() => s_filesVerifyFailed.Add(1);

    internal static void RecordStates(SidecarFile.StatesType state)
    {
        foreach ((SidecarFile.StatesType flag, KeyValuePair<string, object?> tag) in s_stateTags)
        {
            if ((state & flag) == flag)
            {
                s_filesProcessed.Add(1, tag);
            }
        }
    }

    internal static void RecordToolDuration(MediaTool.ToolType tool, double milliseconds) =>
        s_toolDuration.Record(milliseconds, s_toolTags[tool]);

    internal static void Dispose() => s_meter.Dispose();

    internal static double? ComputeProgress() => Volatile.Read(ref s_runWork).ComputeProgress();

    internal static double? ComputeEtaSeconds() =>
        Volatile
            .Read(ref s_runWork)
            .ComputeEtaSeconds(filesInflight: Interlocked.Read(ref s_runInflight) > 0);

    private static IEnumerable<Measurement<long>> MeasureOperations()
    {
        long[] running = Volatile.Read(ref s_runWork).CountRunning();
        return s_operationTags.Select((tag, index) => new Measurement<long>(running[index], tag));
    }

    private static IEnumerable<Measurement<int>> MeasurePendingFolders() =>
        Volatile.Read(ref s_pendingFolders) is { } pendingFolders
            ? [new Measurement<int>(pendingFolders())]
            : [];

    private static IEnumerable<Measurement<double>> Measure(double? value) =>
        value is { } measured ? [new Measurement<double>(measured)] : [];

    internal static IEnumerable<SidecarFile.StatesType> EnumerateSetStates(
        SidecarFile.StatesType state
    )
    {
        foreach ((SidecarFile.StatesType flag, _) in s_stateTags)
        {
            if ((state & flag) == flag)
            {
                yield return flag;
            }
        }
    }

    internal sealed class RunningOperation(
        RunWork runWork,
        Operation operation,
        long sizeBytes,
        long startTimestamp
    ) : IDisposable
    {
        public Operation Operation => operation;
        public long SizeBytes => sizeBytes;
        public long StartTimestamp => startTimestamp;

        // A run that failed or did less than the usual work of its kind must not measure the rate.
        public void Complete(bool measuresRate) => runWork.Complete(this, measuresRate);

        public void Dispose() => runWork.Abort(this);
    }

    // The heavy operations of one run, so an operation that outlives its run cannot change the next one.
    internal sealed class RunWork(TimeProvider timeProvider)
    {
        // A running operation past this share of its estimate stays at this share of a growing one.
        private const double MaximumCredit = 0.95;

        // Less measured time than this says more about how fast a tool starts than about its rate.
        private const double MinimumSampleSeconds = 1.0;

        private readonly Lock _lock = new();
        private readonly HashSet<RunningOperation> _running = [];
        private readonly (long Bytes, double Seconds)[] _samples = new (long, double)[
            Enum.GetValues<Operation>().Length
        ];
        private double _finishedSeconds;
        private long _bytesTotal;
        private long _bytesCompleted;

        public long BytesTotal
        {
            get
            {
                lock (_lock)
                {
                    return _bytesTotal;
                }
            }
        }

        public long BytesCompleted
        {
            get
            {
                lock (_lock)
                {
                    return _bytesCompleted;
                }
            }
        }

        public RunningOperation Start(Operation operation, long sizeBytes)
        {
            RunningOperation running = new(this, operation, sizeBytes, timeProvider.GetTimestamp());
            lock (_lock)
            {
                _ = _running.Add(running);
                _bytesTotal += sizeBytes;
            }
            return running;
        }

        public void Complete(RunningOperation running, bool measuresRate)
        {
            lock (_lock)
            {
                if (!_running.Remove(running))
                {
                    return;
                }
                double seconds = GetElapsedSeconds(running);
                _finishedSeconds += seconds;
                _bytesCompleted += running.SizeBytes;
                if (measuresRate && running.SizeBytes > 0)
                {
                    ref (long Bytes, double Seconds) sample = ref _samples[(int)running.Operation];
                    sample.Bytes += running.SizeBytes;
                    sample.Seconds += seconds;
                }
            }
        }

        // Does nothing for an operation that completed.
        public void Abort(RunningOperation running)
        {
            lock (_lock)
            {
                if (_running.Remove(running))
                {
                    _bytesTotal -= running.SizeBytes;
                }
            }
        }

        public long[] CountRunning()
        {
            long[] counts = new long[_samples.Length];
            lock (_lock)
            {
                foreach (RunningOperation running in _running)
                {
                    counts[(int)running.Operation]++;
                }
            }
            return counts;
        }

        // Returns null when no work is known, since a pass with no heavy operation never moves off 0.
        public double? ComputeProgress()
        {
            lock (_lock)
            {
                double completed = _finishedSeconds;
                double total = _finishedSeconds;
                foreach (RunningOperation running in _running)
                {
                    (double elapsed, double estimate) = Estimate(running);
                    completed += elapsed;
                    total += estimate;
                }
                return total > 0.0 ? completed / total : null;
            }
        }

        // Every started operation that has not finished runs now, so the longest one left ends the known work.
        // Returns null when that one is overdue, since its age and size say nothing about the time left.
        // Returns null between two operations of a file, so 0 always means no file is being processed.
        public double? ComputeEtaSeconds(bool filesInflight)
        {
            lock (_lock)
            {
                RunningOperation? last = _running.MaxBy(GetRemainingSeconds);
                return last != null
                    ? IsOverdue(last)
                        ? null
                        : GetRemainingSeconds(last)
                    : !filesInflight && _finishedSeconds > 0.0
                        ? 0.0
                        : null;
            }
        }

        // An operation of unknown size has no estimate, so it is always overdue.
        private bool IsOverdue(RunningOperation running) =>
            running.SizeBytes * MaximumCredit
            <= GetFinishedRate(running.Operation) * GetElapsedSeconds(running);

        private (double Elapsed, double Estimate) Estimate(RunningOperation running)
        {
            double elapsed = GetElapsedSeconds(running);
            return (
                elapsed,
                Math.Max(running.SizeBytes / GetRate(running.Operation), elapsed / MaximumCredit)
            );
        }

        private double GetRemainingSeconds(RunningOperation running)
        {
            (double elapsed, double estimate) = Estimate(running);
            return estimate - elapsed;
        }

        private double GetElapsedSeconds(RunningOperation running) =>
            timeProvider.GetElapsedTime(running.StartTimestamp).TotalSeconds;

        // A running operation past its credit suggests that its kind runs slower now, such as under a higher load.
        private double GetRate(Operation operation)
        {
            double rate = GetFinishedRate(operation);
            foreach (RunningOperation running in _running)
            {
                if (running.Operation == operation && running.SizeBytes > 0)
                {
                    rate = Math.Min(
                        rate,
                        running.SizeBytes * MaximumCredit / GetElapsedSeconds(running)
                    );
                }
            }
            return rate;
        }

        private double GetFinishedRate(Operation operation)
        {
            (long bytes, double seconds) = _samples[(int)operation];
            return seconds >= MinimumSampleSeconds
                ? bytes / seconds
                : GetDefaultBytesPerSecond(operation);
        }

        // Used only until this run has measured the kind.
        private static double GetDefaultBytesPerSecond(Operation operation) =>
            operation switch
            {
                Operation.CaptionScan => 3_200_000,
                Operation.BitrateScan => 100_000_000,
                Operation.InterlaceScan => 17_000_000,
                Operation.Verify => 20_000_000,
                Operation.ReEncode => 1_700_000,
                Operation.DeInterlace => 1_700_000,
                _ => throw new NotImplementedException(),
            };
    }
}
