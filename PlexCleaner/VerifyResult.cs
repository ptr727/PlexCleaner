namespace PlexCleaner;

public enum VerifyResult
{
    // Decode succeeded with no diagnostic output
    Clean,

    // The only diagnostics are muxer timestamp warnings (non-monotonic DTS)
    TimestampOnly,

    // A genuine decode or demux corruption signature, or any unrecognized diagnostic, verify fails
    DecodeError,

    // A subtitle track does not decode, and no repair step fixes a subtitle
    SubtitleError,

    // A verify tool failed to launch, was cancelled, or its execution threw, so the media is unchecked
    ToolError,
}
