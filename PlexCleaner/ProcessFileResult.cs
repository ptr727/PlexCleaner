namespace PlexCleaner;

internal sealed record ProcessFileResult(
    bool Result,
    bool Ignored,
    bool Modified,
    SidecarFile.StatesType State,
    string ProcessName,
    string? FailedOperation,
    string? InvalidReason,
    (long Length, string Hash) InvalidMedia
);
