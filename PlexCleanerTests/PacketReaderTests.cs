using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class PacketReaderTests : IDisposable
{
    private const string Output = /*lang=json,strict*/
        """
        {
            "other": [{ "size": "1" }],
            "packets": [
                {
                    "codec_type": "video",
                    "stream_index": 0,
                    "dts_time": "0.5",
                    "size": "10",
                    "side_data_list": [{ "size": "2", "packets": [{ "size": "3" }] }]
                },
                { "codec_type": "audio", "stream_index": 1, "size": "20" }
            ],
            "streams": [{ "size": "4" }]
        }
        """;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;

    public PacketReaderTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.ToolsOptions = new ToolsOptions1
        {
            UseSystem = false,
            RootRelative = false,
            RootPath = _directory,
        };
    }

    public void Dispose()
    {
        Program.Config.ToolsOptions = _toolsOptions;
        Directory.Delete(_directory, true);
    }

    private sealed class ChunkStream(byte[] data, int chunkSize) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        ) => base.ReadAsync(buffer[..Math.Min(chunkSize, buffer.Length)], cancellationToken);
    }

    private static async Task<List<FfMpegToolJsonSchema.Packet>> ReadAsync(
        string output,
        int chunkSize
    )
    {
        List<FfMpegToolJsonSchema.Packet> packets = [];
        using ChunkStream stream = new(Encoding.UTF8.GetBytes(output), chunkSize);
        await PacketReader.ReadAsync(
            stream,
            packet =>
            {
                packets.Add(packet);
                return Task.FromResult(true);
            },
            TestContext.Current.CancellationToken
        );
        return packets;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(100)]
    [InlineData(int.MaxValue)]
    public async Task Read_CompleteOutput_ReturnsEachPacket(int chunkSize)
    {
        List<FfMpegToolJsonSchema.Packet> packets = await ReadAsync(Output, chunkSize);

        _ = packets
            .Select(packet => (packet.CodecType, packet.StreamIndex, packet.Size))
            .Should()
            .Equal(("video", 0, 10), ("audio", 1, 20));
        _ = packets[0].DtsTime.Should().Be(0.5);
        _ = packets[1].DtsTime.Should().Be(double.NaN);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData( /*lang=json,strict*/
        "{\"packets\":[]}"
    )]
    public async Task Read_NoPackets_ReturnsNone(string output) =>
        _ = (await ReadAsync(output, int.MaxValue)).Should().BeEmpty();

    [Theory]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public async Task Read_OutputCutAnywhere_Throws(int chunkSize)
    {
        for (int length = 0; length < Output.Length; length++)
        {
            Func<Task> read = () => ReadAsync(Output[..length], chunkSize);

            _ = await read.Should().ThrowAsync<JsonException>($"the output ends at {length}");
        }
    }

    [Fact]
    public async Task Read_DelegateReturnsFalse_StopsReading()
    {
        int count = 0;
        using ChunkStream stream = new(Encoding.UTF8.GetBytes(Output), int.MaxValue);

        await PacketReader.ReadAsync(
            stream,
            _ =>
            {
                count++;
                return Task.FromResult(false);
            },
            TestContext.Current.CancellationToken
        );

        _ = count.Should().Be(1);
    }

    private static Task<bool> ScanAsync(CancellationToken stopToken) =>
        Tools.FfProbe.GetAnalysisPacketsAsync(
            "name.mkv",
            _ => true,
            false,
            TestContext.Current.CancellationToken,
            stopToken
        );

    [Theory]
    [InlineData("{\"packets\":[{\"codec_type\":", 0)]
    [InlineData("{\"packets\":[{\"codec_type\":", 1)]
    [InlineData("{\"packets\":[{\"codec_type\":\"video\"},", 1)]
    public async Task Scan_ToolEndsEarly_FailsAsAToolError(string output, int exitCode)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            $"printf '%s' '{output}'\nexit {exitCode}\n"
        );
        using IDisposable scope = ToolErrorScope.BeginScope();

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
            _ = (await ScanAsync(TestContext.Current.CancellationToken)).Should().BeFalse()
        );

        _ = ToolErrorScope.Count.Should().Be(1);
        _ = LogCapture
            .Messages(events, LogEventLevel.Error)
            .Should()
            .Contain(error =>
                error.StartsWith("Failed to get analysis packets", StringComparison.Ordinal)
            );
    }

    [Theory]
    [InlineData("{\"packets\":[{\"codec_type\":")]
    [InlineData("{\"packets\":[{\"codec_type\":\"video\"},")]
    public async Task Scan_StoppedMidOutput_LogsTheCancelOnly(string output)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        string started = Path.Combine(_directory, "started");
        FakeTools.WriteScript(
            Tools.FfProbe.GetToolPath(),
            $"printf '%s' '{output}'\n: > \"{started}\"\nexec sleep 30\n"
        );
        using CancellationTokenSource stop = new();

        IReadOnlyList<LogEvent> events = await LogCapture.CaptureAsync(async () =>
        {
            Task<bool> scan = ScanAsync(stop.Token);
            while (!File.Exists(started))
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            await stop.CancelAsync();
            _ = (await scan).Should().BeFalse();
        });

        _ = LogCapture.Messages(events, LogEventLevel.Error).Should().BeEmpty();
        _ = LogCapture
            .Messages(events, LogEventLevel.Warning)
            .Should()
            .ContainSingle(warning =>
                warning.StartsWith("Cancelled getting analysis packets", StringComparison.Ordinal)
            );
    }
}
