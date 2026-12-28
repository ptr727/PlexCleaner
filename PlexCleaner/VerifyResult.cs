namespace PlexCleaner;

internal enum VerifyResult
{
    // Decode succeeded with no diagnostic output
    Clean,

    // The only diagnostics are muxer timestamp warnings (non-monotonic DTS)
    TimestampOnly,

    // A genuine decode or demux corruption signature, or any unrecognized diagnostic, verify fails
    DecodeError,

    // A subtitle track does not decode, and no repair step fixes a subtitle
    SubtitleError,

    // The container is damaged or cut off, and a rewrite only drops the lost part
    ContainerError,

    // A verify tool did not launch, was cancelled, threw, or gave no verdict, so the media is unchecked
    ToolError,
}

// What the damage lines of a decode run name, by input stream index and by decoder
internal sealed record VerifyDamage(
    IReadOnlySet<long> Streams,
    IReadOnlySet<string> ConcealingDecoders
)
{
    public static VerifyDamage None { get; } = new(new HashSet<long>(), new HashSet<string>());
}
