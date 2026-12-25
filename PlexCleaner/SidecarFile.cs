using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using ptr727.Utilities;
using Serilog.Events;

namespace PlexCleaner;

[SuppressMessage(
    "Maintainability",
    "CA1515:Consider making public types internal",
    Justification = "Plugin assemblies compile against this type"
)]
public class SidecarFile
{
    [Flags]
    public enum StatesType
    {
        None = 0,
        SetLanguage = 1,
        ReMuxed = 1 << 1,
        ReEncoded = 1 << 2,
        DeInterlaced = 1 << 3,
        Repaired = 1 << 4,
        RepairFailed = 1 << 5,
        Verified = 1 << 6,
        VerifyFailed = 1 << 7,
        BitrateExceeded = 1 << 8,
        ClearedTags = 1 << 9,
        FileReNamed = 1 << 10,
        FileDeleted = 1 << 11,
        FileModified = 1 << 12,
        ClearedCaptions = 1 << 13,
        RemovedAttachments = 1 << 14,
        SetFlags = 1 << 15,
        RemovedCoverArt = 1 << 16,
        ClearedDefaultFlags = 1 << 17,
        PostDecodeTimestamps = 1 << 18,
        ScannedInterlace = 1 << 19,
        ScannedCaptions = 1 << 20,
        ProcessFailed = 1 << 21,
    }

    // Verify results describe one media file, a rewrite or a changed file needs them measured again
    public const StatesType VerifyStates =
        StatesType.Verified
        | StatesType.VerifyFailed
        | StatesType.RepairFailed
        | StatesType.BitrateExceeded
        | StatesType.PostDecodeTimestamps
        | StatesType.ProcessFailed;

    private const string SidecarExtension = ".PlexCleaner";
    private const string MkvExtension = ".mkv";
    private const int HashWindowLength = 64 * 1024;

    private readonly FileInfo _mediaFileInfo;
    private readonly FileInfo _sidecarFileInfo;

    private string _ffProbeJson = string.Empty;
    private string _mediaInfoJson = string.Empty;
    private string _mkvMergeJson = string.Empty;

    private SidecarFileJsonSchema? _sidecarJson;

    private (long Length, string Hash)? _mediaRead;

    public SidecarFile(FileInfo mediaFileInfo)
    {
        _mediaFileInfo = mediaFileInfo;
        _sidecarFileInfo = new FileInfo(GetSidecarName(_mediaFileInfo));
        _sidecarJson = null;

        FfProbeProps = null!;
        MkvMergeProps = null!;
        MediaInfoProps = null!;
    }

    public SidecarFile(string mediaFileName)
    {
        _mediaFileInfo = new FileInfo(mediaFileName);
        _sidecarFileInfo = new FileInfo(GetSidecarName(_mediaFileInfo));
        _sidecarJson = null;

        FfProbeProps = null!;
        MkvMergeProps = null!;
        MediaInfoProps = null!;
    }

    internal MediaProps FfProbeProps { get; private set; }
    internal MediaProps MkvMergeProps { get; private set; }
    internal MediaProps MediaInfoProps { get; private set; }

    public StatesType State { get; set; }

    // A media tool that cannot read or describe the file judges the media, unlike a sidecar write failure
    public bool ToolInfoFailed { get; private set; }

    // A failed in-place edit can still have changed the file, and only this run knows it was not replaced
    public bool EditFailed { get; set; }

    public bool IsMediaReplaced() =>
        _mediaRead != null && !EditFailed && GetMediaIdentity() != _mediaRead;

    // Call before a tool reads the media, so a file that replaces it during the read is detected
    public void RecordMediaRead() => _mediaRead = GetMediaIdentity();

    public (long Length, string Hash) GetMediaIdentity()
    {
        _mediaFileInfo.Refresh();
        return _mediaFileInfo.Exists ? (_mediaFileInfo.Length, ComputeHash()) : (0, string.Empty);
    }

    public async Task<bool> CreateAsync(CancellationToken killToken, CancellationToken stopToken)
    {
        // Do not modify the state, it is managed external to the create path

        // Get tool info
        if (!await GetToolInfoAsync(killToken, stopToken))
        {
            return false;
        }

        // Set the JSON info
        if (!SetJsonInfo(true))
        {
            return false;
        }

        // Write the JSON to file
        if (!WriteJson())
        {
            return false;
        }

        Log.Debug(
            "Sidecar created : State: {State} : {FileName}",
            State,
            _sidecarFileInfo.FullName
        );

        return true;
    }

    public bool Read() => Read(true).Success;

    public (bool Success, bool Current) Read(bool verify)
    {
        bool current = true;

        // Read the JSON from file
        if (!ReadJson())
        {
            return (false, current);
        }

        // Get the info from JSON
        if (!GetMediaPropsFromJson())
        {
            return (false, current);
        }

        // Stop here if not verifying
        if (!verify)
        {
            return (true, current);
        }

        // Log warnings
        // Do not get new tool data, do not check state, will be set in UpdateAsync()

        // Verify the media file matches the json info
        if (!IsMediaCurrent())
        {
            // The media file has been changed
            current = false;
            Log.Warning(
                "Sidecar out of sync with media file, clearing state : {FileName}",
                _sidecarFileInfo.FullName
            );
            State = StatesType.FileModified;
        }

        // Verify the tools matches the json info
        // Ignore changes if SidecarUpdateOnToolChange is not set
        if (
            !IsToolsCurrent(Program.Config.ProcessOptions.SidecarUpdateOnToolChange)
            && Program.Config.ProcessOptions.SidecarUpdateOnToolChange
        )
        {
            current = false;
            const StatesType toolStates =
                StatesType.VerifyFailed
                | StatesType.RepairFailed
                | StatesType.PostDecodeTimestamps
                | StatesType.ProcessFailed;
            if ((State & toolStates) != 0)
            {
                Log.Warning(
                    "Sidecar out of sync with tools, clearing failure and scan flags to retry : {FileName}",
                    _sidecarFileInfo.FullName
                );
                State &= ~(toolStates | StatesType.ScannedInterlace | StatesType.ScannedCaptions);
            }
        }

        Log.Debug("Sidecar read : State: {State} : {FileName}", State, _sidecarFileInfo.FullName);

        return (true, current);
    }

    private async Task<bool> UpdateAsync(
        bool modified,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Create or Read must be called before update
        Debug.Assert(_sidecarJson != null);

        // Another program replaced the media file, so the state describes a file that is gone
        // A failed in-place edit also changes the file, and its ProcessFailed must stop the retries
        bool mediaChanged =
            !modified && GetMediaIdentity() != (_sidecarJson.MediaLength, _sidecarJson.MediaHash);
        if (mediaChanged && !(EditFailed && State.HasFlag(StatesType.ProcessFailed)))
        {
            Log.Warning(
                "Media file changed during processing, not saving state : State: {State} : {FileName}",
                State,
                _mediaFileInfo.FullName
            );
            State = StatesType.FileModified;
            ToolErrorScope.Record();
            return false;
        }

        // Did the media file or tools change
        // Do not log if not current, updates are intentional
        bool refreshTools = modified || mediaChanged || !AreToolsCurrent(false);
        if (refreshTools)
        {
            // Get updated tool info
            if (!await GetToolInfoAsync(killToken, stopToken))
            {
                return false;
            }
        }

        // Set the JSON info from tool info
        if (!SetJsonInfo(refreshTools))
        {
            return false;
        }

        // Write the JSON to file
        if (!WriteJson())
        {
            return false;
        }

        EditFailed = false;
        Log.Debug(
            "Sidecar updated : State: {State} : {FileName}",
            State,
            _sidecarFileInfo.FullName
        );

        return true;
    }

    public async Task<bool> OpenAsync(
        CancellationToken killToken,
        CancellationToken stopToken,
        bool modified = false
    )
    {
        // Open will Read, Create, Update
        ToolInfoFailed = false;

        // Make sure the sidecar file has been read or created
        // If the sidecar file exists, read it
        // If we can't read it, re-create it
        // If it does not exist, create it
        // If it no longer matches, update it
        if (_sidecarJson == null)
        {
            if (_sidecarFileInfo.Exists)
            {
                // Sidecar file exists, read and verify it matches media file
                // Keep the state seeded by the caller, the sidecar load replaces it
                StatesType seeded = State;
                (bool read, bool current) = Read(true);
                if (!read)
                {
                    // Failed to read, create it
                    return await CreateAsync(killToken, stopToken);
                }
                // Media file changed, force an update
                if (!current)
                {
                    seeded &= ~VerifyStates;
                    modified = true;
                }
                State |= seeded;
            }
            else
            {
                // Sidecar file does not exist, create it
                return await CreateAsync(killToken, stopToken);
            }
        }
        Debug.Assert(_sidecarJson != null);

        // Update info if media file or tools changed, or if state is not current
        if (modified || !IsStateCurrent())
        {
            // Update will write the JSON including state, but only update tool and hash info if modified set
            return await UpdateAsync(modified, killToken, stopToken);
        }

        // Already up to date
        return true;
    }

    // A tool change counts only when the option is on
    internal bool AreToolsCurrent(bool log) =>
        IsToolsCurrent(log) || !Program.Config.ProcessOptions.SidecarUpdateOnToolChange;

    private bool IsStateCurrent() => State == _sidecarJson?.State;

    public bool IsWriteable() => _sidecarFileInfo is { Exists: true, IsReadOnly: false };

    public bool Exists() => _sidecarFileInfo.Exists;

    private bool GetMediaPropsFromJson()
    {
        Debug.Assert(_sidecarJson != null);

        Log.Debug("Reading media info from sidecar : {FileName}", _sidecarFileInfo.FullName);

        // Decompress the tool data
        _mediaInfoJson = StringCompression.Decompress(_sidecarJson.MediaInfoData);
        _mkvMergeJson = StringCompression.Decompress(_sidecarJson.MkvMergeData);
        _ffProbeJson = StringCompression.Decompress(_sidecarJson.FfProbeData);

        // Must have data to deserialize
        if (
            string.IsNullOrEmpty(_mediaInfoJson)
            || string.IsNullOrEmpty(_mkvMergeJson)
            || string.IsNullOrEmpty(_ffProbeJson)
        )
        {
            Log.Error("Media info tool data is missing : {FileName}", _sidecarFileInfo.FullName);
            return false;
        }

        // Deserialize the tool data
        if (
            MediaInfo.Tool.GetMediaPropsFromJson(_mediaInfoJson, _mediaFileInfo.FullName)
                is not { } mediaInfoProps
            || MkvMerge.Tool.GetMediaPropsFromJson(_mkvMergeJson, _mediaFileInfo.FullName)
                is not { } mkvMergeProps
            || FfProbe.Tool.GetMediaPropsFromJson(_ffProbeJson, _mediaFileInfo.FullName)
                is not { } ffProbeProps
        )
        {
            Log.Error("Failed to de-serialize tool data : {FileName}", _sidecarFileInfo.FullName);
            return false;
        }

        // Assign MediaProps data
        MediaInfoProps = mediaInfoProps;
        MkvMergeProps = mkvMergeProps;
        FfProbeProps = ffProbeProps;

        State = _sidecarJson.State;

        return true;
    }

    private bool IsMediaCurrent()
    {
        // Refresh file info
        _mediaFileInfo.Refresh();
        Debug.Assert(_sidecarJson != null);
        Debug.Assert(_mediaFileInfo != null);
        Debug.Assert(_sidecarFileInfo != null);

        // Compare media attributes
        bool current = true;

        // Compare last write time
        if (_mediaFileInfo.LastWriteTimeUtc != _sidecarJson.MediaLastWriteTimeUtc)
        {
            // Ignore LastWriteTimeUtc, it is unreliable over SMB
            // current = false;
            Log.Warning(
                "Sidecar LastWriteTimeUtc out of sync with media file : {SidecarJsonMediaLastWriteTimeUtc} != {MediaFileLastWriteTimeUtc} : {FileName}",
                _sidecarJson.MediaLastWriteTimeUtc,
                _mediaFileInfo.LastWriteTimeUtc,
                _sidecarFileInfo.FullName
            );
        }

        // Compare size
        if (_mediaFileInfo.Length != _sidecarJson.MediaLength)
        {
            current = false;
            Log.Warning(
                "Sidecar FileLength out of sync with media file : {SidecarJsonMediaLength} != {MediaFileLength} : {FileName}",
                _sidecarJson.MediaLength,
                _mediaFileInfo.Length,
                _sidecarFileInfo.FullName
            );
        }

        // Compare hash
        string hash = ComputeHash();
        if (!string.Equals(hash, _sidecarJson.MediaHash, StringComparison.OrdinalIgnoreCase))
        {
            current = false;
            Log.Warning(
                "Sidecar SHA256 out of sync with media file : {SidecarJsonHash} != {MediaFileHash} : {FileName}",
                _sidecarJson.MediaHash,
                hash,
                _sidecarFileInfo.FullName
            );
        }

        return current;
    }

    private bool IsToolsCurrent(bool log)
    {
        Debug.Assert(_sidecarJson != null);
        Debug.Assert(_mediaFileInfo != null);
        Debug.Assert(_sidecarFileInfo != null);

        // Compare tool versions
        bool current = true;

        // FfProbe
        if (
            !_sidecarJson.FfProbeToolVersion.Equals(
                Tools.FfProbe.Info.Version,
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            current = false;
            if (log)
            {
                Log.Warning(
                    "Sidecar FfProbe tool version mismatch : {SidecarJsonFfProbeToolVersion} != {ToolsFfProbeInfoVersion} : {FileName}",
                    _sidecarJson.FfProbeToolVersion,
                    Tools.FfProbe.Info.Version,
                    _sidecarFileInfo.FullName
                );
            }
        }

        // MkvMerge
        if (
            !_sidecarJson.MkvMergeToolVersion.Equals(
                Tools.MkvMerge.Info.Version,
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            current = false;
            if (log)
            {
                Log.Warning(
                    "Sidecar MkvMerge tool version mismatch : {SidecarJsonMkvMergeToolVersion} != {ToolsMkvMergeInfoVersion} : {FileName}",
                    _sidecarJson.MkvMergeToolVersion,
                    Tools.MkvMerge.Info.Version,
                    _sidecarFileInfo.FullName
                );
            }
        }

        // MediaInfo
        if (
            !_sidecarJson.MediaInfoToolVersion.Equals(
                Tools.MediaInfo.Info.Version,
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            current = false;
            if (log)
            {
                Log.Warning(
                    "Sidecar MediaInfo tool version mismatch : {SidecarJsonMediaInfoToolVersion} != {ToolsMediaInfoVersion} : {FileName}",
                    _sidecarJson.MediaInfoToolVersion,
                    Tools.MediaInfo.Info.Version,
                    _sidecarFileInfo.FullName
                );
            }
        }

        return current;
    }

    private bool ReadJson()
    {
        try
        {
            // Create the object from the sidecar file
            _sidecarJson = SidecarFileJsonSchema.OpenAndUpgrade(_sidecarFileInfo.FullName);
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            Log.Error("Failed to read JSON from file : {FileName}", _sidecarFileInfo.FullName);
            return false;
        }
        Debug.Assert(_sidecarJson != null);
        _mediaRead = (_sidecarJson.MediaLength, _sidecarJson.MediaHash);
        return true;
    }

    private bool WriteJson()
    {
        Debug.Assert(_sidecarJson != null);
        try
        {
            // Write the object to the sidecar file
            SidecarFileJsonSchema.ToFile(_sidecarFileInfo.FullName, _sidecarJson);
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            // A failed write, such as on a full disk, says nothing about the media
            Log.Error("Failed to write JSON to file : {FileName}", _sidecarFileInfo.FullName);
            ToolErrorScope.Record();
            return false;
        }
        return true;
    }

    private bool SetJsonInfo(bool stampToolVersions)
    {
        // Create or update the sidecar JSON object
        Debug.Assert(_mediaRead != null);
        _sidecarJson ??= new SidecarFileJsonSchema();

        // Media file info
        _mediaFileInfo.Refresh();
        _sidecarJson.MediaLastWriteTimeUtc = _mediaFileInfo.LastWriteTimeUtc;
        (_sidecarJson.MediaLength, _sidecarJson.MediaHash) = _mediaRead.Value;

        // Tool version info
        if (stampToolVersions)
        {
            _sidecarJson.FfProbeToolVersion = Tools.FfProbe.Info.Version;
            _sidecarJson.MkvMergeToolVersion = Tools.MkvMerge.Info.Version;
            _sidecarJson.MediaInfoToolVersion = Tools.MediaInfo.Info.Version;
        }

        // Compressed tool info
        _sidecarJson.FfProbeData = StringCompression.Compress(_ffProbeJson);
        _sidecarJson.MkvMergeData = StringCompression.Compress(_mkvMergeJson);
        _sidecarJson.MediaInfoData = StringCompression.Compress(_mediaInfoJson);

        // State
        _sidecarJson.State = State;

        return true;
    }

    private async Task<bool> GetToolInfoAsync(
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        Log.Debug("Reading media info from tools : {FileName}", _mediaFileInfo.FullName);
        ToolInfoFailed = false;
        RecordMediaRead();

        // Read the tool data text
        if (
            await Tools.MediaInfo.GetMediaPropsJsonAsync(
                _mediaFileInfo.FullName,
                killToken,
                stopToken
            )
                is not { } mediaInfoJson
            || await Tools.MkvMerge.GetMediaPropsJsonAsync(
                _mediaFileInfo.FullName,
                killToken,
                stopToken
            )
                is not { } mkvMergeJson
            || await Tools.FfProbe.GetMediaPropsJsonAsync(
                _mediaFileInfo.FullName,
                killToken,
                stopToken
            )
                is not { } ffProbeJson
        )
        {
            Log.Logger.LogErrorUnlessStopped(
                "Failed to read media properties : {FileName}",
                _mediaFileInfo.FullName,
                stopToken
            );
            ToolInfoFailed = true;
            return false;
        }
        _mediaInfoJson = mediaInfoJson;
        _mkvMergeJson = mkvMergeJson;
        _ffProbeJson = ffProbeJson;

        // Deserialize the tool data
        if (
            MediaInfo.Tool.GetMediaPropsFromJson(_mediaInfoJson, _mediaFileInfo.FullName)
                is not { } mediaInfoProps
            || MkvMerge.Tool.GetMediaPropsFromJson(_mkvMergeJson, _mediaFileInfo.FullName)
                is not { } mkvMergeProps
            || FfProbe.Tool.GetMediaPropsFromJson(_ffProbeJson, _mediaFileInfo.FullName)
                is not { } ffProbeProps
        )
        {
            Log.Error("Failed to de-serialize tool data : {FileName}", _mediaFileInfo.FullName);
            ToolInfoFailed = true;
            return false;
        }

        // Assign the mediainfo data
        MediaInfoProps = mediaInfoProps;
        MkvMergeProps = mkvMergeProps;
        FfProbeProps = ffProbeProps;

        // Print info at Debug; this per-file track dump is diagnostic detail, not a user action
        MediaInfoProps.WriteLine(LogEventLevel.Debug);
        MkvMergeProps.WriteLine(LogEventLevel.Debug);
        FfProbeProps.WriteLine(LogEventLevel.Debug);

        return true;
    }

    // A failed read makes the file look replaced, so it counts as a tool error
    private string ComputeHash()
    {
        // Rent buffer from shared pool
        int hashSize = 2 * HashWindowLength;
        byte[] hashBuffer = ArrayPool<byte>.Shared.Rent(hashSize);
        try
        {
            // Open file for shared reading
            using FileStream fileStream = _mediaFileInfo.Open(
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read
            );

            // Small files read entire file, big files read front and back
            if (_mediaFileInfo.Length <= hashSize)
            {
                // Read the entire file
                hashSize = (int)_mediaFileInfo.Length;
                _ = fileStream.Seek(0, SeekOrigin.Begin);
                if (fileStream.Read(hashBuffer, 0, hashSize) != _mediaFileInfo.Length)
                {
                    Log.Error(
                        "Error reading from media file : {FileName}",
                        _mediaFileInfo.FullName
                    );
                    ToolErrorScope.Record();
                    return string.Empty;
                }
            }
            else
            {
                // Read the beginning of the file
                _ = fileStream.Seek(0, SeekOrigin.Begin);
                if (fileStream.Read(hashBuffer, 0, HashWindowLength) != HashWindowLength)
                {
                    Log.Error(
                        "Error reading from media file : {FileName}",
                        _mediaFileInfo.FullName
                    );
                    ToolErrorScope.Record();
                    return string.Empty;
                }

                // Read the end of the file
                _ = fileStream.Seek(-HashWindowLength, SeekOrigin.End);
                if (
                    fileStream.Read(hashBuffer, HashWindowLength, HashWindowLength)
                    != HashWindowLength
                )
                {
                    Log.Error(
                        "Error reading from media file : {FileName}",
                        _mediaFileInfo.FullName
                    );
                    ToolErrorScope.Record();
                    return string.Empty;
                }
            }
            fileStream.Close();

            // Calculate the hash and convert to string
            return System.Convert.ToBase64String(SHA256.HashData(hashBuffer.AsSpan(0, hashSize)));
        }
        catch (Exception e) when (Log.Logger.LogAndHandle(e))
        {
            ToolErrorScope.Record();
            return string.Empty;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(hashBuffer);
        }
    }

    internal static bool IsSidecarFile(FileInfo sidecarFileInfo) =>
        IsSidecarExtension(sidecarFileInfo.Extension);

    internal static bool IsSidecarExtension(string extension) =>
        extension.Equals(SidecarExtension, StringComparison.OrdinalIgnoreCase);

    public static bool IsMkvFile(string mkvName) => IsMkvExtension(Path.GetExtension(mkvName));

    internal static bool IsMkvFile(FileInfo mkvFileInfo) => IsMkvExtension(mkvFileInfo.Extension);

    internal static bool IsMkvExtension(string extension) =>
        extension.Equals(MkvExtension, StringComparison.OrdinalIgnoreCase);

    public static string GetSidecarName(string mkvName) =>
        Path.ChangeExtension(mkvName, SidecarExtension);

    internal static string GetSidecarName(FileInfo mkvFileInfo) =>
        Path.ChangeExtension(mkvFileInfo.FullName, SidecarExtension);

    internal static string GetMkvName(FileInfo sidecarFileInfo) =>
        Path.ChangeExtension(sidecarFileInfo.FullName, MkvExtension);

    public void WriteLine()
    {
        Debug.Assert(_sidecarJson != null);
        Debug.Assert(_mediaInfoJson != null);
        Debug.Assert(_mkvMergeJson != null);
        Debug.Assert(_ffProbeJson != null);

        Log.Information("State: {State}", State);
        Log.Information("MediaInfoJson: {MediaInfoJson}", _mediaInfoJson);
        Log.Information("MkvMergeJson: {MkvMergeJson}", _mkvMergeJson);
        Log.Information("FfProbeJson: {FfProbeJson}", _ffProbeJson);
        Log.Information("SchemaVersion: {SchemaVersion}", _sidecarJson.SchemaVersion);
        Log.Information(
            "MediaLastWriteTimeUtc: {MediaLastWriteTimeUtc}",
            _sidecarJson.MediaLastWriteTimeUtc
        );
        Log.Information("MediaLength: {MediaLength}", _sidecarJson.MediaLength);
        Log.Information("MediaHash: {MediaHash}", _sidecarJson.MediaHash);
        Log.Information(
            "MediaInfoToolVersion: {MediaInfoToolVersion}",
            _sidecarJson.MediaInfoToolVersion
        );
        Log.Information(
            "MkvMergeToolVersion: {MkvMergeToolVersion}",
            _sidecarJson.MkvMergeToolVersion
        );
        Log.Information(
            "FfProbeToolVersion: {FfProbeToolVersion}",
            _sidecarJson.FfProbeToolVersion
        );
    }

    public static bool GetInformation(string fileName)
    {
        // Must be a MKV file
        Debug.Assert(IsMkvFile(fileName));

        // Does a sidecar exist
        if (!File.Exists(GetSidecarName(fileName)))
        {
            // Skip if no sidecar for MKV file
            return true;
        }

        // Read sidecar information
        SidecarFile sidecarFile = new(fileName);
        if (!sidecarFile.Read())
        {
            return false;
        }

        // Print info
        sidecarFile.WriteLine();

        return true;
    }

    public static async Task<bool> CreateAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Must be a MKV file
        Debug.Assert(IsMkvFile(fileName));

        // Create new or overwrite existing sidecar file
        SidecarFile sidecarFile = new(fileName);
        return await sidecarFile.CreateAsync(killToken, stopToken);
    }

    public static Task<bool> UpdateAsync(
        string fileName,
        CancellationToken killToken,
        CancellationToken stopToken
    )
    {
        // Must be a MKV file
        Debug.Assert(IsMkvFile(fileName));

        // Create new or update existing sidecar file
        SidecarFile sidecarFile = new(fileName);
        return sidecarFile.OpenAsync(killToken, stopToken, true);
    }
}
