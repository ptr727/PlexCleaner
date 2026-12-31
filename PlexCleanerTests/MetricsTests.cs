using System.Diagnostics.Metrics;
using System.Globalization;
using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

// Metrics is process-static, so run these in the non-parallel collection and reset run state with
// BeginRun at the start of every test.
[Collection("Sequential")]
public class MetricsTests
{
    [Fact]
    public void ComputeProgress_NoKnownWork_IsNull()
    {
        Metrics.BeginRun(0, 0);

        _ = Metrics.ComputeProgress().Should().BeNull();
    }

    [Fact]
    public void ComputeEtaSeconds_NoProgress_IsNull()
    {
        Metrics.BeginRun(2, 1000);

        _ = Metrics.ComputeEtaSeconds().Should().BeNull();
    }

    [Fact]
    public void ComputeEtaSeconds_NothingRunning_IsZeroOnlyWithNoFileInFlight()
    {
        ManualClock clock = BeginRun();
        Metrics.FileStarted(500);
        using Metrics.RunningOperation verify = Metrics.StartOperation(Metrics.Operation.Verify);
        clock.Advance(10);
        verify.Complete(true);

        // A later step of the file, such as a remux, can still run
        _ = Metrics.ComputeEtaSeconds().Should().BeNull();

        Metrics.FileInflightDone();
        _ = Metrics.ComputeEtaSeconds().Should().Be(0.0);
    }

    [Fact]
    public void ProgressGauges_PublishOnlyMeaningfulValues()
    {
        List<string> published = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Name is "plexcleaner.progress.ratio" or "plexcleaner.eta.seconds")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>(
            (instrument, _, _, _) => published.Add(instrument.Name)
        );
        ManualClock clock = BeginRun();
        Metrics.FileStarted(500);
        listener.Start();

        listener.RecordObservableInstruments();
        _ = published.Should().BeEmpty();

        using Metrics.RunningOperation verify = Metrics.StartOperation(Metrics.Operation.Verify);
        listener.RecordObservableInstruments();
        _ = published
            .Should()
            .BeEquivalentTo("plexcleaner.progress.ratio", "plexcleaner.eta.seconds");

        published.Clear();
        clock.Advance(10);
        verify.Complete(true);
        listener.RecordObservableInstruments();
        _ = published.Should().Equal("plexcleaner.progress.ratio");

        Metrics.FileInflightDone();
    }

    [Fact]
    public void EnumerateSetStates_ReturnsEachSetFlag()
    {
        SidecarFile.StatesType state =
            SidecarFile.StatesType.ReMuxed
            | SidecarFile.StatesType.Verified
            | SidecarFile.StatesType.ClearedTags;

        List<SidecarFile.StatesType> flags = [.. Metrics.EnumerateSetStates(state)];

        _ = flags
            .Should()
            .BeEquivalentTo([
                SidecarFile.StatesType.ReMuxed,
                SidecarFile.StatesType.Verified,
                SidecarFile.StatesType.ClearedTags,
            ]);
    }

    [Fact]
    public void EnumerateSetStates_None_IsEmpty() =>
        _ = Metrics.EnumerateSetStates(SidecarFile.StatesType.None).Should().BeEmpty();

    [Fact]
    public void Instruments_AreObservableViaMeterListener()
    {
        List<(string Name, long Value, KeyValuePair<string, object?>[] Tags)> longs = [];
        List<(string Name, double Value)> doubles = [];

        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == "PlexCleaner.Process")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>(
            (instrument, measurement, tags, _) =>
                longs.Add((instrument.Name, measurement, tags.ToArray()))
        );
        listener.SetMeasurementEventCallback<double>(
            (instrument, measurement, _, _) => doubles.Add((instrument.Name, measurement))
        );
        listener.Start();

        // One operation of 400 bytes finished and one of 600 bytes runs, each for 30 seconds
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation finished = Start(Metrics.Operation.Verify, 400);
        clock.Advance(30);
        finished.Complete(true);
        Metrics.FileCompleted(TimeSpan.Zero);
        Metrics.RecordStates(SidecarFile.StatesType.ReMuxed | SidecarFile.StatesType.Verified);
        Metrics.FileStarted(600);
        using Metrics.RunningOperation running = Metrics.StartOperation(Metrics.Operation.Verify);
        clock.Advance(30);
        listener.RecordObservableInstruments();

        // The counter fired one measurement per set flag with the state tag
        List<string?> states =
        [
            .. longs
                .Where(m => m.Name == "plexcleaner.files.processed")
                .Select(m => m.Tags.Single(t => t.Key == "state").Value?.ToString()),
        ];
        _ = states.Should().BeEquivalentTo(["ReMuxed", "Verified"]);

        // One of two started files is still in flight
        _ = longs
            .Should()
            .ContainSingle(m => m.Name == "plexcleaner.files.inflight")
            .Which.Value.Should()
            .Be(1);

        // The work gauges count bytes, and the ratio counts time at the measured 400 bytes in 30 seconds
        _ = longs
            .Should()
            .ContainSingle(m => m.Name == "plexcleaner.work.completed")
            .Which.Value.Should()
            .Be(400);
        _ = longs
            .Should()
            .ContainSingle(m => m.Name == "plexcleaner.work.total")
            .Which.Value.Should()
            .Be(1000);
        _ = doubles
            .Should()
            .ContainSingle(m => m.Name == "plexcleaner.progress.ratio")
            .Which.Value.Should()
            .BeApproximately(60.0 / 75.0, 1e-9);
        _ = doubles
            .Should()
            .ContainSingle(m => m.Name == "plexcleaner.eta.seconds")
            .Which.Value.Should()
            .BeApproximately(15.0, 1e-9);

        Metrics.FileInflightDone();
    }

    internal static List<(string? Operation, long Value)> ReadGauge(string name)
    {
        List<(string? Operation, long Value)> values = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Name == name)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>(
            (_, value, tags, _) =>
                values.Add((tags.IsEmpty ? null : tags[0].Value?.ToString(), value))
        );
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => values.Add((null, value)));
        listener.Start();
        listener.RecordObservableInstruments();
        return values;
    }

    private static long ReadLong(string name) => ReadGauge(name).Single().Value;

    [Fact]
    public void OperationsGauge_CountsRunningOperationsByKind()
    {
        const string Gauge = "plexcleaner.operations.inflight";
        _ = BeginRun();
        using Metrics.RunningOperation completed = Start(Metrics.Operation.CaptionScan, 1000);
        using Metrics.RunningOperation aborted = Start(Metrics.Operation.CaptionScan, 1000);
        using Metrics.RunningOperation verify = Start(Metrics.Operation.Verify, 1000);

        List<(string? Operation, long Value)> running = ReadGauge(Gauge);
        _ = running
            .Select(item => item.Operation)
            .Should()
            .BeEquivalentTo(Enum.GetNames<Metrics.Operation>());
        _ = running
            .Where(item => item.Value != 0)
            .Should()
            .BeEquivalentTo([("CaptionScan", 2L), ("Verify", 1L)]);

        completed.Complete(true);
        aborted.Dispose();
        verify.Complete(true);
        _ = ReadGauge(Gauge).Should().OnlyContain(item => item.Value == 0);
    }

    [Fact]
    public void PendingFoldersGauge_PublishesOnlyWhileMonitoring()
    {
        const string Gauge = "plexcleaner.monitor.folders.pending";
        _ = ReadGauge(Gauge).Should().BeEmpty();

        Metrics.MonitorStarted(() => 3);
        _ = ReadGauge(Gauge).Should().Equal((null, 3L));

        Metrics.MonitorStopped();
        _ = ReadGauge(Gauge).Should().BeEmpty();
    }

    [Fact]
    public void RunningReEncode_AfterFinishedVerify_IsMostOfTheWork()
    {
        const long Size = 6_000_000_000;
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation verify = Start(Metrics.Operation.Verify, Size);
        clock.Advance(300);
        verify.Complete(true);

        using Metrics.RunningOperation reEncode = Start(Metrics.Operation.ReEncode, Size);
        clock.Advance(60);

        _ = Metrics.ComputeProgress().Should().BeInRange(0.01, 0.2);
        _ = Metrics.ComputeEtaSeconds().Should().BeGreaterThan(1800);
    }

    [Fact]
    public void ParallelOperations_NoneFinished_GiveAnEstimate()
    {
        // At the default caption scan rate these take 1000 and 2000 seconds
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation small = Start(Metrics.Operation.CaptionScan, 3_200_000_000);
        using Metrics.RunningOperation large = Start(Metrics.Operation.CaptionScan, 6_400_000_000);
        _ = Metrics.ComputeProgress().Should().Be(0.0);

        clock.Advance(500);

        _ = Metrics.ComputeProgress().Should().BeApproximately(1000.0 / 3000.0, 1e-9);
        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(1500.0, 1e-9);
    }

    [Theory]
    [InlineData(50, 0.5, 50.0)]
    [InlineData(94, 0.94, 6.0)]
    [InlineData(95, 0.95, null)]
    [InlineData(100, 0.95, null)]
    [InlineData(3600, 0.95, null)]
    public void OverdueOperation_NeverReachesFullCreditAndGivesNoEta(
        int seconds,
        double ratio,
        double? eta
    )
    {
        // The default verify rate estimates 100 seconds
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation verify = Start(Metrics.Operation.Verify, 2_000_000_000);

        clock.Advance(seconds);
        _ = Metrics.ComputeProgress().Should().BeApproximately(ratio, 1e-9);
        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(eta, 1e-9);

        verify.Complete(true);
        _ = Metrics.ComputeProgress().Should().Be(1.0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SlowOperation_SlowsTheOthersOfItsKind(bool measured)
    {
        ManualClock clock = BeginRun();
        if (measured)
        {
            // Four times the default rate
            using Metrics.RunningOperation fast = Start(Metrics.Operation.Verify, 8_000_000_000);
            clock.Advance(100);
            fast.Complete(true);
        }
        using Metrics.RunningOperation slow = Start(Metrics.Operation.Verify, 2_000_000_000);
        clock.Advance(380);

        // 2 GB in 380 seconds is at most 95% done, so 4 GB takes at least 800 seconds
        using Metrics.RunningOperation next = Start(Metrics.Operation.Verify, 4_000_000_000);
        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(800.0, 1e-9);

        // Another kind keeps its default rate
        using Metrics.RunningOperation other = Start(
            Metrics.Operation.InterlaceScan,
            17_000_000_000
        );
        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(1000.0, 1e-9);
    }

    [Fact]
    public void OperationsOverdueTogether_GiveNoEtaUntilALongerOneStarts()
    {
        // Measures 100 seconds for 2 GB
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation fast = Start(Metrics.Operation.Verify, 2_000_000_000);
        clock.Advance(100);
        fast.Complete(true);

        using Metrics.RunningOperation first = Start(Metrics.Operation.Verify, 2_000_000_000);
        using Metrics.RunningOperation second = Start(Metrics.Operation.Verify, 2_000_000_000);
        clock.Advance(50);
        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(50.0, 1e-9);

        clock.Advance(330);
        _ = Metrics.ComputeEtaSeconds().Should().BeNull();

        using Metrics.RunningOperation next = Start(Metrics.Operation.Verify, 2_000_000_000);
        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(400.0, 1e-9);
    }

    [Fact]
    public void OnlyAnOperationOfUnknownSize_GivesNoEta()
    {
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation unknown = Start(Metrics.Operation.Verify, 0);
        _ = Metrics.ComputeEtaSeconds().Should().BeNull();

        clock.Advance(40);
        _ = Metrics.ComputeEtaSeconds().Should().BeNull();
    }

    [Fact]
    public void OperationWithinItsCredit_LeavesTheRateAlone()
    {
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation first = Start(Metrics.Operation.Verify, 2_000_000_000);
        clock.Advance(90);
        using Metrics.RunningOperation next = Start(Metrics.Operation.Verify, 2_000_000_000);

        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(100.0, 1e-9);
    }

    [Fact]
    public void RunningOperationOfUnknownSize_LeavesTheRateAlone()
    {
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation unknown = Start(Metrics.Operation.Verify, 0);
        clock.Advance(40);
        using Metrics.RunningOperation next = Start(Metrics.Operation.Verify, 2_000_000_000);

        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(100.0, 1e-9);
    }

    [Fact]
    public void FinishedOperations_SetTheRateOfTheirKindOnly()
    {
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation first = Start(Metrics.Operation.Verify, 1_000_000_000);
        clock.Advance(50);
        first.Complete(true);
        using Metrics.RunningOperation second = Start(Metrics.Operation.Verify, 5_000_000_000);
        clock.Advance(100);
        second.Complete(true);

        // 6 GB in 150 seconds, twice the default rate
        using (Start(Metrics.Operation.Verify, 4_000_000_000))
        {
            _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(100.0, 1e-9);
        }

        // Still the default rate of 17 MB per second
        using (Start(Metrics.Operation.InterlaceScan, 1_700_000_000))
        {
            _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(100.0, 1e-9);
        }
    }

    [Theory]
    // A failed run, or one that did less than the usual work
    [InlineData(2_000_000_000, 10, false)]
    // A run too short to measure
    [InlineData(2_000_000_000, 0.5, true)]
    // A file whose size is unknown
    [InlineData(0, 1000, true)]
    public void BadSample_CountsItsTimeButKeepsTheDefaultRate(
        long size,
        double seconds,
        bool measuresRate
    )
    {
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation sample = Start(Metrics.Operation.Verify, size);
        clock.Advance(seconds);
        sample.Complete(measuresRate);
        _ = Metrics.ComputeProgress().Should().Be(1.0);

        using Metrics.RunningOperation next = Start(Metrics.Operation.Verify, 2_000_000_000);

        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(100.0, 1e-9);
        _ = Metrics.ComputeProgress().Should().BeApproximately(seconds / (seconds + 100.0), 1e-9);
    }

    [Theory]
    [InlineData("VerifyMedia", 0, true)]
    [InlineData("VerifyMedia", 1, false)]
    [InlineData("VerifyContainer", 0, false)]
    [InlineData("VerifySubtitles", 0, false)]
    [InlineData("ReEncodeAll", 0, true)]
    [InlineData("ReEncodeVideo", 0, true)]
    [InlineData("ReEncodeAudio", 0, false)]
    public async Task ToolRun_MeasuresTheRateOnlyForTheUsualWork(
        string step,
        int exitCode,
        bool measured
    )
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        const long Size = 2_000_000_000;
        string directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        ToolsOptions1 toolsOptions = Program.Config.ToolsOptions;
        try
        {
            Program.Config.ToolsOptions = new ToolsOptions1
            {
                UseSystem = false,
                RootRelative = false,
                RootPath = directory,
            };
            FakeTools.WriteScript(Tools.FfMpeg.GetToolPath(), $"exit {exitCode}\n");
            FakeTools.WriteScript(Tools.FfProbe.GetToolPath(), $"exit {exitCode}\n");
            string fileName = Path.Combine(directory, "name.mkv");
            MediaProps mediaProps = new(MediaTool.ToolType.FfProbe, fileName);
            mediaProps.Video.Add(new VideoProps(mediaProps) { Id = 0 });
            mediaProps.Audio.Add(new AudioProps(mediaProps) { Id = 1 });

            // The clock moves 10 seconds between the start and the end of the run
            ManualClock clock = BeginRun();
            clock.SecondsPerRead = 10;
            Metrics.FileStarted(Size);
            await RunAsync();
            clock.SecondsPerRead = 0;
            Metrics.FileInflightDone();

            using Metrics.RunningOperation next = Start(
                step.StartsWith("Verify", StringComparison.Ordinal)
                    ? Metrics.Operation.Verify
                    : Metrics.Operation.ReEncode,
                Size
            );
            double eta = Metrics.ComputeEtaSeconds().GetValueOrDefault();
            _ = (Math.Abs(eta - 10.0) < 1e-6).Should().Be(measured);
            _ = ReadLong("plexcleaner.work.completed").Should().Be(Size);

            Task RunAsync() =>
                step switch
                {
                    "VerifyMedia" => Tools.FfMpeg.VerifyMediaAsync(
                        fileName,
                        1,
                        CancellationToken.None,
                        TestContext.Current.CancellationToken
                    ),
                    "VerifyContainer" => Tools.FfProbe.VerifyContainerAsync(
                        fileName,
                        CancellationToken.None,
                        TestContext.Current.CancellationToken
                    ),
                    "VerifySubtitles" => Tools.FfProbe.VerifySubtitlesAsync(
                        fileName,
                        false,
                        CancellationToken.None,
                        TestContext.Current.CancellationToken
                    ),
                    "ReEncodeAll" => ReEncodeAsync(null),
                    "ReEncodeVideo" => ReEncodeAsync(new(mediaProps, item => item is VideoProps)),
                    "ReEncodeAudio" => ReEncodeAsync(new(mediaProps, item => item is AudioProps)),
                    _ => throw new NotImplementedException(),
                };

            Task ReEncodeAsync(SelectMediaProps? selectMediaProps) =>
                Tools.FfMpeg.ConvertToMkvAsync(
                    fileName,
                    selectMediaProps,
                    Path.Combine(directory, "out.mkv"),
                    CancellationToken.None,
                    TestContext.Current.CancellationToken
                );
        }
        finally
        {
            Program.Config.ToolsOptions = toolsOptions;
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void AbortedOperation_LeavesNoWorkAndNoRate()
    {
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation finished = Start(Metrics.Operation.InterlaceScan, 1000);
        clock.Advance(60);
        finished.Complete(true);

        using (Start(Metrics.Operation.Verify, 2_000_000_000))
        {
            clock.Advance(60);
            _ = Metrics.ComputeProgress().Should().BeApproximately(120.0 / 160.0, 1e-9);
        }

        _ = Metrics.ComputeProgress().Should().Be(1.0);
        _ = Metrics.ComputeEtaSeconds().Should().Be(0.0);
        _ = ReadLong("plexcleaner.work.total").Should().Be(1000);

        using Metrics.RunningOperation next = Start(Metrics.Operation.Verify, 2_000_000_000);
        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(100.0, 1e-9);
    }

    [Fact]
    public void EndedOperation_CannotEndAgain()
    {
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation verify = Start(Metrics.Operation.Verify, 1000);
        clock.Advance(60);
        verify.Complete(true);

        verify.Complete(true);
        verify.Dispose();

        _ = ReadLong("plexcleaner.work.total").Should().Be(1000);
        _ = ReadLong("plexcleaner.work.completed").Should().Be(1000);
        _ = Metrics.ComputeProgress().Should().Be(1.0);
    }

    [Fact]
    public void OperationOfAnEarlierRun_DoesNotReachTheNextRun()
    {
        ManualClock clock = BeginRun();
        using Metrics.RunningOperation finished = Start(Metrics.Operation.Verify, 1000);
        clock.Advance(1000);
        finished.Complete(true);
        using Metrics.RunningOperation completesLate = Start(Metrics.Operation.Verify, 1000);
        using Metrics.RunningOperation abortsLate = Start(Metrics.Operation.Verify, 1000);

        _ = BeginRun();
        clock.Advance(10);
        completesLate.Complete(true);
        abortsLate.Dispose();

        _ = Metrics.ComputeProgress().Should().BeNull();
        _ = Metrics.ComputeEtaSeconds().Should().BeNull();
        _ = ReadLong("plexcleaner.work.total").Should().Be(0);
        _ = ReadLong("plexcleaner.work.completed").Should().Be(0);
        _ = ReadGauge("plexcleaner.operations.inflight")
            .Should()
            .OnlyContain(item => item.Value == 0);

        // The rate the earlier run measured is gone too
        using Metrics.RunningOperation next = Start(Metrics.Operation.Verify, 2_000_000_000);
        _ = Metrics.ComputeEtaSeconds().Should().BeApproximately(100.0, 1e-9);
    }

    [Fact]
    public void OperationAfterInflightDone_HasNoSize()
    {
        _ = BeginRun();
        Metrics.FileStarted(400);
        Metrics.FileInflightDone();

        using Metrics.RunningOperation late = Metrics.StartOperation(Metrics.Operation.Verify);

        _ = ReadLong("plexcleaner.work.total").Should().Be(0);
    }

    [Fact]
    public async Task ParallelOperations_WhileGaugesRead_EndWithExactTotals()
    {
        const int Workers = 8;
        const int Operations = 2000;
        ManualClock clock = BeginRun();
        Task workers = Task.WhenAll(
            Enumerable
                .Range(0, Workers)
                .Select(_ =>
                    Task.Run(
                        () =>
                        {
                            Metrics.FileStarted(10);
                            for (int i = 0; i < Operations; i++)
                            {
                                using Metrics.RunningOperation operation = Metrics.StartOperation(
                                    Metrics.Operation.Verify
                                );
                                clock.Advance(1);
                                if (i % 2 == 0)
                                {
                                    operation.Complete(true);
                                }
                            }
                            Metrics.FileInflightDone();
                        },
                        TestContext.Current.CancellationToken
                    )
                )
        );
        while (!workers.IsCompleted)
        {
            _ = Metrics.ComputeProgress().GetValueOrDefault().Should().BeInRange(0.0, 1.0);
            _ = Metrics
                .ComputeEtaSeconds()
                .GetValueOrDefault()
                .Should()
                .BeGreaterThanOrEqualTo(0.0);
        }
        await workers;

        const long Bytes = Workers * Operations / 2 * 10;
        _ = ReadLong("plexcleaner.work.total").Should().Be(Bytes);
        _ = ReadLong("plexcleaner.work.completed").Should().Be(Bytes);
        _ = Metrics.ComputeProgress().Should().Be(1.0);
    }

    private sealed record ReplayOperation(
        Metrics.Operation Operation,
        double Gigabytes,
        double Start,
        double End
    );

    // Built to give the ratios and the running operations of a real pass of 65 GB in total, in minutes
    private static readonly ReplayOperation[] s_parallelPass =
    [
        new(Metrics.Operation.CaptionScan, 3.8, 0, 40),
        new(Metrics.Operation.InterlaceScan, 3.8, 40, 46),
        new(Metrics.Operation.Verify, 3.8, 46, 50),
        new(Metrics.Operation.CaptionScan, 6.2, 0, 50),
        new(Metrics.Operation.InterlaceScan, 6.2, 50, 59),
        new(Metrics.Operation.ReEncode, 6.2, 59, 120),
        new(Metrics.Operation.Verify, 6.2, 121, 125),
        .. new (double Gigabytes, double End)[]
        {
            (9.9, 45),
            (10.5, 46),
            (11.0, 47),
            (11.5, 47),
            (12.1, 48),
        }.SelectMany(file =>
            new ReplayOperation[]
            {
                new(Metrics.Operation.CaptionScan, file.Gigabytes, 0, file.End),
                new(Metrics.Operation.InterlaceScan, file.Gigabytes, file.End, file.End + 12),
                new(Metrics.Operation.Verify, file.Gigabytes, file.End + 12, file.End + 24),
            }
        ),
    ];

    [Theory]
    [InlineData(19)]
    [InlineData(44)]
    [InlineData(73)]
    [InlineData(115)]
    public void Replay_OneFilePerThread_IsCloserThanBytes(double minute)
    {
        (double left, double oldEta, double eta) = Replay(s_parallelPass, minute);

        AssertCloserThanBytes(left, oldEta, eta);
    }

    // No estimate knows of the files that wait, so each one reads far below the time left
    [Theory]
    [InlineData(0.1)]
    [InlineData(0.5)]
    [InlineData(0.9)]
    public void Replay_ManyWaitingFiles_IsCloserThanBytes(double position)
    {
        const int Files = 100;
        double[] threads = new double[4];
        List<ReplayOperation> pass = [];
        for (int file = 0; file < Files; file++)
        {
            double gigabytes = 1 + (file * 7 % 12);
            int thread = Array.IndexOf(threads, threads.Min());
            Run(Metrics.Operation.CaptionScan, 5.2);
            if (file % 2 == 0)
            {
                Run(Metrics.Operation.InterlaceScan, 1.0);
            }
            Run(Metrics.Operation.Verify, 0.8);

            void Run(Metrics.Operation operation, double minutesPerGigabyte)
            {
                double end = threads[thread] + (gigabytes * minutesPerGigabyte);
                pass.Add(new(operation, gigabytes, threads[thread], end));
                threads[thread] = end;
            }
        }

        (double left, double oldEta, double eta) = Replay(pass, threads.Max() * position);

        AssertCloserThanBytes(left, oldEta, eta);
    }

    // Where the old estimate had no value, the new one only has to be better than 0
    private static void AssertCloserThanBytes(double left, double oldEta, double eta) =>
        _ = Math.Abs(eta - left)
            .Should()
            .BeLessThan(double.IsNaN(oldEta) ? left : Math.Abs(oldEta - left));

    private static (double Left, double OldEta, double Eta) Replay(
        IReadOnlyCollection<ReplayOperation> pass,
        double minute
    )
    {
        ManualClock clock = BeginRun();
        Dictionary<ReplayOperation, Metrics.RunningOperation> running = [];
        double now = 0;
        void AdvanceTo(double time)
        {
            clock.Advance((time - now) * 60);
            now = time;
        }
        foreach (
            (double time, bool end, ReplayOperation operation) in pass.SelectMany(item =>
                    new (double Time, bool End, ReplayOperation Operation)[]
                    {
                        (item.Start, false, item),
                        (item.End, true, item),
                    }
                )
                .Where(item => item.Time <= minute)
                .OrderBy(item => item.Time)
                .ThenByDescending(item => item.End)
        )
        {
            AdvanceTo(time);
            if (end)
            {
                running[operation].Complete(true);
            }
            else
            {
                running[operation] = Start(operation.Operation, (long)(operation.Gigabytes * 1e9));
            }
        }
        AdvanceTo(minute);

        // The old estimate extrapolated from the bytes of the finished operations
        double oldRatio =
            (double)ReadLong("plexcleaner.work.completed") / ReadLong("plexcleaner.work.total");
        double ratio = Metrics.ComputeProgress().GetValueOrDefault(double.NaN);
        _ = ratio.Should().BeInRange(0.01, 0.995);
        double left = pass.Max(item => item.End) - minute;
        double oldEta = Extrapolate(oldRatio);
        double eta = Metrics.ComputeEtaSeconds().GetValueOrDefault(double.NaN) / 60;
        TestContext.Current.TestOutputHelper?.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{minute:F0} min: left {left:F0}, old ratio {oldRatio:F3} ETA {oldEta:F1}, new ratio {ratio:F3} extrapolated {Extrapolate(ratio):F1} ETA {eta:F1}"
            )
        );
        return (left, oldEta, eta);

        double Extrapolate(double done) => done > 0 ? minute * (1 - done) / done : double.NaN;
    }

    private static ManualClock BeginRun()
    {
        ManualClock clock = new();
        Metrics.BeginRun(0, 0, clock);
        return clock;
    }

    private static Metrics.RunningOperation Start(Metrics.Operation operation, long sizeBytes)
    {
        Metrics.FileStarted(sizeBytes);
        Metrics.RunningOperation running = Metrics.StartOperation(operation);
        Metrics.FileInflightDone();
        return running;
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public double SecondsPerRead { get; set; }

        public override long GetTimestamp() =>
            Interlocked.Add(ref _timestamp, TimeSpan.FromSeconds(SecondsPerRead).Ticks);

        public void Advance(double seconds) =>
            _ = Interlocked.Add(ref _timestamp, TimeSpan.FromSeconds(seconds).Ticks);
    }
}
