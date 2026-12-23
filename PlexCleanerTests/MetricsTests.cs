using System.Diagnostics.Metrics;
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
    public void ComputeEtaSeconds_AllKnownWorkDone_IsZero()
    {
        Metrics.BeginRun(1, 500);
        Metrics.FileStarted(500);
        Metrics.OpStarted(Metrics.Operation.Verify);
        Metrics.OpCompleted(Metrics.Operation.Verify);

        _ = Metrics.ComputeEtaSeconds().Should().Be(0.0);

        Metrics.FileInflightDone();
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
        Metrics.BeginRun(1, 500);
        Metrics.FileStarted(500);
        listener.Start();

        listener.RecordObservableInstruments();
        _ = published.Should().BeEmpty();

        Metrics.OpStarted(Metrics.Operation.Verify);
        listener.RecordObservableInstruments();
        _ = published.Should().Equal("plexcleaner.progress.ratio");

        published.Clear();
        Metrics.OpCompleted(Metrics.Operation.Verify);
        listener.RecordObservableInstruments();
        _ = published
            .Should()
            .BeEquivalentTo("plexcleaner.progress.ratio", "plexcleaner.eta.seconds");

        Metrics.FileInflightDone();
    }

    [Fact]
    public void ComputeEtaSeconds_PartialProgress_IsFiniteAndNonNegative()
    {
        // Discover two operations and finish one, so progress is partial and ETA is finite
        Metrics.BeginRun(2, 1000);
        Metrics.FileStarted(500);
        Metrics.OpStarted(Metrics.Operation.Verify);
        Metrics.OpCompleted(Metrics.Operation.Verify);
        Metrics.OpStarted(Metrics.Operation.Verify);

        double? eta = Metrics.ComputeEtaSeconds();

        _ = eta.Should().NotBeNull();
        _ = double.IsFinite(eta.Value).Should().BeTrue();
        _ = eta.Value.Should().BeGreaterThanOrEqualTo(0.0);

        Metrics.OpCompleted(Metrics.Operation.Verify);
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

        // File 1 runs and completes one op, file 2 starts an op and stays in flight, so operation-weighted progress is 400 of 1000 bytes
        Metrics.BeginRun(2, 1000);
        Metrics.FileStarted(400);
        Metrics.OpStarted(Metrics.Operation.Verify);
        Metrics.OpCompleted(Metrics.Operation.Verify);
        Metrics.FileInflightDone();
        Metrics.FileCompleted(TimeSpan.Zero);
        Metrics.RecordStates(SidecarFile.StatesType.ReMuxed | SidecarFile.StatesType.Verified);
        Metrics.FileStarted(600);
        Metrics.OpStarted(Metrics.Operation.Verify);
        listener.RecordObservableInstruments();

        // The counter fired one measurement per set flag with the state tag
        List<string?> states =
        [
            .. longs
                .Where(m => m.Name == "plexcleaner.files.processed")
                .Select(m => m.Tags.Single(t => t.Key == "state").Value?.ToString()),
        ];
        _ = states.Should().BeEquivalentTo(["ReMuxed", "Verified"]);

        // One of two started files is still in flight, and progress is operation-weighted
        _ = longs
            .Should()
            .ContainSingle(m => m.Name == "plexcleaner.files.inflight")
            .Which.Value.Should()
            .Be(1);
        _ = doubles
            .Should()
            .ContainSingle(m => m.Name == "plexcleaner.progress.ratio")
            .Which.Value.Should()
            .BeApproximately(0.4, 1e-9);

        // Clear the in-flight file
        Metrics.OpCompleted(Metrics.Operation.Verify);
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
            (_, value, tags, _) => values.Add((tags[0].Value?.ToString(), value))
        );
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => values.Add((null, value)));
        listener.Start();
        listener.RecordObservableInstruments();
        return values;
    }

    [Fact]
    public void OperationsGauge_CountsRunningOperationsByKind()
    {
        const string Gauge = "plexcleaner.operations.inflight";
        Metrics.BeginRun(3, 1000);
        Metrics.OpStarted(Metrics.Operation.CaptionScan);
        Metrics.OpStarted(Metrics.Operation.CaptionScan);
        Metrics.OpStarted(Metrics.Operation.Verify);

        List<(string? Operation, long Value)> running = ReadGauge(Gauge);
        _ = running
            .Select(item => item.Operation)
            .Should()
            .BeEquivalentTo(Enum.GetNames<Metrics.Operation>());
        _ = running
            .Where(item => item.Value != 0)
            .Should()
            .BeEquivalentTo([("CaptionScan", 2L), ("Verify", 1L)]);

        Metrics.OpCompleted(Metrics.Operation.CaptionScan);
        Metrics.OpAborted(Metrics.Operation.CaptionScan);
        Metrics.OpCompleted(Metrics.Operation.Verify);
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
    public void ComputeProgress_IsCompletedOverDiscoveredWork()
    {
        // Progress is completed operation work over discovered operation work, each op weighted by file size
        Metrics.BeginRun(1, 100_000);
        Metrics.FileStarted(100_000);

        // No operations yet, so there is no progress to report
        _ = Metrics.ComputeProgress().Should().BeNull();

        // First op started but not done, counted in the total only
        Metrics.OpStarted(Metrics.Operation.Verify);
        _ = Metrics.ComputeProgress().Should().Be(0.0);

        // First op done, all discovered work is complete
        Metrics.OpCompleted(Metrics.Operation.Verify);
        _ = Metrics.ComputeProgress().Should().Be(1.0);

        // A second op is discovered, the total grows and the ratio dips
        Metrics.OpStarted(Metrics.Operation.Verify);
        _ = Metrics.ComputeProgress().Should().BeApproximately(0.5, 1e-9);

        Metrics.OpCompleted(Metrics.Operation.Verify);
        _ = Metrics.ComputeProgress().Should().Be(1.0);

        Metrics.FileInflightDone();
    }

    [Fact]
    public void OpAborted_RollsBackTheStartedWork()
    {
        // An operation that never ran rolls its size back out of the total so progress still converges
        Metrics.BeginRun(1, 1000);
        Metrics.FileStarted(400);

        Metrics.OpStarted(Metrics.Operation.Verify);
        Metrics.OpCompleted(Metrics.Operation.Verify);
        _ = Metrics.ComputeProgress().Should().Be(1.0);

        // A second operation starts then aborts, the total returns to the completed work
        Metrics.OpStarted(Metrics.Operation.Verify);
        _ = Metrics.ComputeProgress().Should().BeApproximately(0.5, 1e-9);
        Metrics.OpAborted(Metrics.Operation.Verify);
        _ = Metrics.ComputeProgress().Should().Be(1.0);

        Metrics.FileInflightDone();
    }

    [Fact]
    public void OpAfterInflightDone_CountsNothing()
    {
        // FileInflightDone clears the current file size, so a stray late op adds no work
        Metrics.BeginRun(1, 1000);
        Metrics.FileStarted(400);
        Metrics.FileInflightDone();

        Metrics.OpStarted(Metrics.Operation.Verify);
        Metrics.OpCompleted(Metrics.Operation.Verify);
        _ = Metrics.ComputeProgress().Should().BeNull();
    }
}
