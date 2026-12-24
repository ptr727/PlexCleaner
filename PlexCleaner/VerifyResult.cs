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
