using System.Buffers;
using System.IO.Pipelines;
using System.Text.Json;

namespace PlexCleaner;

internal sealed class PacketReader
{
    private JsonReaderState _state = new(
        new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        }
    );
    private bool _inPackets;

    // Throws JsonException when the output ends before its JSON does
    public static async Task ReadAsync(
        Stream stream,
        Func<FfMpegToolJsonSchema.Packet, Task<bool>> packetFunc,
        CancellationToken cancellationToken
    )
    {
        PacketReader packetReader = new();
        PipeReader pipeReader = PipeReader.Create(
            stream,
            new StreamPipeReaderOptions(bufferSize: 64 * 1024, leaveOpen: true)
        );
        try
        {
            while (true)
            {
                ReadResult result = await pipeReader.ReadAsync(cancellationToken);
                ReadOnlySequence<byte> buffer = result.Buffer;
                while (packetReader.ReadPacket(ref buffer, result.IsCompleted) is { } packet)
                {
                    // False means the delegate wants no more packets
                    if (!await packetFunc(packet))
                    {
                        return;
                    }
                }
                if (result.IsCompleted)
                {
                    return;
                }
                pipeReader.AdvanceTo(buffer.Start, buffer.End);
            }
        }
        finally
        {
            await pipeReader.CompleteAsync();
        }
    }

    // Null when the buffer holds no further whole packet
    private FfMpegToolJsonSchema.Packet? ReadPacket(
        ref ReadOnlySequence<byte> buffer,
        bool isFinalBlock
    )
    {
        Utf8JsonReader reader = new(buffer, isFinalBlock, _state);
        FfMpegToolJsonSchema.Packet? packet = null;
        while (packet == null)
        {
            Utf8JsonReader before = reader;
            if (!reader.Read())
            {
                break;
            }
            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1)
            {
                _inPackets = reader.ValueTextEquals("packets"u8);
            }
            else if (
                _inPackets
                && reader.TokenType == JsonTokenType.StartObject
                && reader.CurrentDepth == 2
            )
            {
                // Read a packet again from its start once all of it has arrived
                Utf8JsonReader whole = reader;
                if (!whole.TrySkip())
                {
                    reader = before;
                    break;
                }
                packet = JsonSerializer.Deserialize(
                    ref reader,
                    FfMpegToolJsonContext.Default.Packet
                );
            }
        }
        _state = reader.CurrentState;
        buffer = buffer.Slice(reader.BytesConsumed);
        return packet;
    }
}
