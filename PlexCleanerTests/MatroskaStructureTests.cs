using System.Buffers.Binary;
using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class MatroskaStructureTests : IDisposable
{
    private const uint EbmlId = 0x1A45DFA3;
    private const uint SegmentId = 0x18538067;
    private const uint SeekHeadId = 0x114D9B74;
    private const uint InfoId = 0x1549A966;
    private const uint TracksId = 0x1654AE6B;
    private const uint CuesId = 0x1C53BB6B;

    private readonly string _fileName = Path.Combine(
        Path.GetTempPath(),
        Path.GetRandomFileName() + ".mkv"
    );

    public void Dispose() => File.Delete(_fileName);

    private static byte[] UInt32(uint value)
    {
        byte[] bytes = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Element(byte[] id, byte[] data) =>
        [.. id, (byte)(0x80 | data.Length), .. data];

    private static byte[] SeekEntry(uint id, int position) =>
        Element(
            [0x4D, 0xBB],
            [.. Element([0x53, 0xAB], UInt32(id)), .. Element([0x53, 0xAC], UInt32((uint)position))]
        );

    private MatroskaStructure.SeekIndexIssue GetIssue(byte[] segment)
    {
        File.WriteAllBytes(
            _fileName,
            [.. Element(UInt32(EbmlId), []), .. Element(UInt32(SegmentId), segment)]
        );
        return MatroskaStructure.GetSeekIndexIssue(_fileName);
    }

    private static byte[] Segment(
        IReadOnlyList<(uint Id, byte[] Data)> elements,
        params (uint Id, uint Target)[] seeks
    )
    {
        Dictionary<uint, int> positions = [];
        int position = Element(
            UInt32(SeekHeadId),
            [.. seeks.SelectMany(seek => SeekEntry(seek.Id, 0))]
        ).Length;
        List<byte> body = [];
        foreach ((uint id, byte[] data) in elements)
        {
            positions[id] = position + body.Count;
            body.AddRange(Element(UInt32(id), data));
        }
        return
        [
            .. Element(
                UInt32(SeekHeadId),
                [.. seeks.SelectMany(seek => SeekEntry(seek.Id, positions[seek.Target]))]
            ),
            .. body,
        ];
    }

    private static byte[] CuePoint => Element([0xBB], []);

    [Fact]
    public void Complete_Seek_Index_Is_Usable() =>
        _ = GetIssue(
                Segment(
                    [(InfoId, []), (TracksId, []), (CuesId, CuePoint)],
                    (InfoId, InfoId),
                    (TracksId, TracksId),
                    (CuesId, CuesId)
                )
            )
            .Should()
            .Be(MatroskaStructure.SeekIndexIssue.None);

    [Fact]
    public void Missing_Segment_Is_Reported()
    {
        File.WriteAllBytes(_fileName, Element(UInt32(EbmlId), []));

        _ = MatroskaStructure
            .GetSeekIndexIssue(_fileName)
            .Should()
            .Be(MatroskaStructure.SeekIndexIssue.NoSegment);
    }

    [Fact]
    public void Missing_Seek_Head_Is_Incomplete() =>
        _ = GetIssue(Element(UInt32(InfoId), []))
            .Should()
            .Be(MatroskaStructure.SeekIndexIssue.IncompleteSeekHead);

    [Fact]
    public void Seek_Head_Without_Cues_Is_Incomplete() =>
        _ = GetIssue(
                Segment(
                    [(InfoId, []), (TracksId, []), (CuesId, CuePoint)],
                    (InfoId, InfoId),
                    (TracksId, TracksId)
                )
            )
            .Should()
            .Be(MatroskaStructure.SeekIndexIssue.IncompleteSeekHead);

    [Fact]
    public void Cues_Before_Tracks_Are_Reported() =>
        _ = GetIssue(
                Segment(
                    [(InfoId, []), (CuesId, CuePoint), (TracksId, [])],
                    (InfoId, InfoId),
                    (TracksId, TracksId),
                    (CuesId, CuesId)
                )
            )
            .Should()
            .Be(MatroskaStructure.SeekIndexIssue.CuesBeforeTracks);

    [Fact]
    public void Cues_Position_Of_Another_Element_Is_Reported() =>
        _ = GetIssue(
                Segment(
                    [(InfoId, []), (TracksId, [])],
                    (InfoId, InfoId),
                    (TracksId, TracksId),
                    (CuesId, TracksId)
                )
            )
            .Should()
            .Be(MatroskaStructure.SeekIndexIssue.CuesNotFound);

    [Fact]
    public void Empty_Cues_Are_Reported() =>
        _ = GetIssue(
                Segment(
                    [(InfoId, []), (TracksId, []), (CuesId, [])],
                    (InfoId, InfoId),
                    (TracksId, TracksId),
                    (CuesId, CuesId)
                )
            )
            .Should()
            .Be(MatroskaStructure.SeekIndexIssue.NoCuePoints);

    [Fact]
    public void Unreadable_Seek_Position_Is_A_Parse_Error() =>
        _ = GetIssue(
                Element(
                    UInt32(SeekHeadId),
                    Element([0x4D, 0xBB], Element([0x53, 0xAC], new byte[9]))
                )
            )
            .Should()
            .Be(MatroskaStructure.SeekIndexIssue.ParseError);
}
