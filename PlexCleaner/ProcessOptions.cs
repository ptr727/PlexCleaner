using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PlexCleaner;

// v2 : Added
public record VideoFormat
{
    public string Format { get; set; } = string.Empty;
    public string Codec { get; set; } = string.Empty;
    public string Profile { get; set; } = string.Empty;
}

// v1
public record ProcessOptions1
{
    protected const int Version = 1;

    // v2 : Removed
    // v1 -> v2 : CSV -> List<VideoFormat::Format>
    [Obsolete("Removed in v2")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string ReEncodeVideoFormats { get; set; } = string.Empty;

    // v2 : Removed
    // v1 -> v2 : CSV -> List<VideoFormat::Codec>
    [Obsolete("Removed in v2")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string ReEncodeVideoCodecs { get; set; } = string.Empty;

    // v2 : Removed
    // v1 -> v2 : CSV -> List<VideoFormat::Profile>
    [Obsolete("Removed in v2")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string ReEncodeVideoProfiles { get; set; } = string.Empty;

    // v2 : Removed
    // v1 -> v2 : CSV -> HashSet<string>
    [Obsolete("Removed in v2")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string ReEncodeAudioFormats { get; set; } = string.Empty;

    // v2 : Removed
    // v1 -> v2 : CSV -> HashSet<string>
    [Obsolete("Removed in v2")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string ReMuxExtensions { get; set; } = string.Empty;

    // v2 : Removed
    // v1 -> v2 : CSV -> HashSet<string>
    [Obsolete("Removed in v2")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string KeepExtensions { get; set; } = string.Empty;

    // v2 : Removed
    // v1 -> v2 : CSV -> HashSet<string>
    [Obsolete("Removed in v2")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string KeepLanguages { get; set; } = string.Empty;

    // v2 : Removed
    // v1 -> v2 : CSV -> List<string>
    [Obsolete("Removed in v2")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string PreferredAudioFormats { get; set; } = string.Empty;

    [JsonRequired]
    public bool DeleteEmptyFolders { get; set; }

    // TODO: Rename to DeleteUnwantedFiles since KeepExtensions was replaced with FileIgnoreList
    [JsonRequired]
    public bool DeleteUnwantedExtensions { get; set; }

    [JsonRequired]
    public bool ReMux { get; set; }

    [JsonRequired]
    public bool DeInterlace { get; set; }

    [JsonRequired]
    public bool ReEncode { get; set; }

    [JsonRequired]
    public bool SetUnknownLanguage { get; set; }

    // v3 : Changed ISO 639-2 to RFC 5646 language tags
    [JsonRequired]
    public string DefaultLanguage { get; set; } = string.Empty;

    [JsonRequired]
    public bool RemoveUnwantedLanguageTracks { get; set; }

    [JsonRequired]
    public bool RemoveDuplicateTracks { get; set; }

    [JsonRequired]
    public bool RemoveTags { get; set; }

    [JsonRequired]
    public bool UseSidecarFiles { get; set; }

    [JsonRequired]
    public bool SidecarUpdateOnToolChange { get; set; }

    [JsonRequired]
    public bool Verify { get; set; }

    [JsonRequired]
    public bool RestoreFileTimestamp { get; set; }

    [JsonRequired]
    public HashSet<string> FileIgnoreList { get; set; } = [with(StringComparer.OrdinalIgnoreCase)];
}

// v2
public record ProcessOptions2 : ProcessOptions1
{
    protected new const int Version = 2;

    public ProcessOptions2() { }

    public ProcessOptions2(ProcessOptions1 processOptions1)
        : base(processOptions1) { }

    // v2 : Added
    // v1 -> v2 : CSV -> HashSet<string>
    // v3 -> v4 : Replaced by FileIgnoreMasks
    [Obsolete("Replaced in v4 with FileIgnoreMasks")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public new HashSet<string> KeepExtensions { get; set; } =
    [with(StringComparer.OrdinalIgnoreCase)];

    // v2 : Added
    // v1 -> v2 : CSV -> HashSet<string>
    [JsonRequired]
    public new HashSet<string> ReMuxExtensions { get; set; } =
    [with(StringComparer.OrdinalIgnoreCase)];

    // v2 : Added
    // v1 -> v2 : CSV -> List<VideoFormat>
    [JsonRequired]
    public List<VideoFormat> ReEncodeVideo { get; set; } = [];

    // v2 : Added
    // v1 -> v2 : CSV -> HashSet<string>
    [JsonRequired]
    public new HashSet<string> ReEncodeAudioFormats { get; set; } =
    [with(StringComparer.OrdinalIgnoreCase)];

    // v3 : Changed ISO 639-2 to RFC 5646 language tags
    // v2 : Added
    // v1 -> v2 : CSV -> HashSet<string>
    [JsonRequired]
    public new HashSet<string> KeepLanguages { get; set; } =
    [with(StringComparer.OrdinalIgnoreCase)];

    // v2 : Added
    // v1 -> v2 : CSV -> List<string>, in order of preference
    [JsonRequired]
    public new List<string> PreferredAudioFormats { get; set; } = [];
}

// v3
public record ProcessOptions3 : ProcessOptions2
{
    protected new const int Version = 3;

    public ProcessOptions3() { }

    public ProcessOptions3(ProcessOptions1 processOptions1)
        : base(processOptions1) { }

    public ProcessOptions3(ProcessOptions2 processOptions2)
        : base(processOptions2) { }

    // v3 : Added
    [JsonRequired]
    public bool KeepOriginalLanguage { get; set; }

    // v3 : Added
    [JsonRequired]
    public bool RemoveClosedCaptions { get; set; }

    // v3 : Added
    [JsonRequired]
    public bool SetIetfLanguageTags { get; set; }

    // v3 : Added
    [JsonRequired]
    public bool SetTrackFlags { get; set; }
}

// v4
public record ProcessOptions4 : ProcessOptions3
{
    protected new const int Version = 4;

    private readonly List<Regex> _fileIgnoreRegExList = [];

    public ProcessOptions4() { }

    public ProcessOptions4(ProcessOptions1 processOptions1)
        : base(processOptions1) => Upgrade(ProcessOptions1.Version);

    public ProcessOptions4(ProcessOptions2 processOptions2)
        : base(processOptions2) => Upgrade(ProcessOptions2.Version);

    public ProcessOptions4(ProcessOptions3 processOptions3)
        : base(processOptions3) => Upgrade(ProcessOptions3.Version);

    // v4 : Added
    [JsonRequired]
    public HashSet<string> FileIgnoreMasks { get; set; } = [with(StringComparer.OrdinalIgnoreCase)];

    // Not required, a settings file without it gets the default list
    public List<string>? BackupAudioFormats { get; set; }

    private void FileIgnoreMaskToRegex()
    {
        foreach (string item in FileIgnoreMasks)
        {
            _fileIgnoreRegExList.Add(MaskToRegex(item));
        }
    }

    public static Regex MaskToRegex(string mask)
    {
        // Convert * and ? wildcards to regex
        string regexString = "^" + Regex.Escape(mask);
        regexString = regexString.Replace("\\*", ".*");
        regexString = regexString.Replace("\\?", ".") + "$";
        return new Regex(regexString, RegexOptions.IgnoreCase);
    }

    public bool IsFileIgnoreMatch(string fileName) =>
        _fileIgnoreRegExList.Any(item => item.IsMatch(fileName));

    protected void Upgrade(int version)
    {
#pragma warning disable CS0618 // Type or member is obsolete
        // v1
        if (version <= ProcessOptions1.Version)
        {
            // Get v1 schema
            ProcessOptions1 processOptions1 = this;

            // Convert the v1 CSV strings to v2 collections
            if (!string.IsNullOrEmpty(processOptions1.KeepExtensions))
            {
                KeepExtensions.UnionWith(processOptions1.KeepExtensions.Split(','));
                processOptions1.KeepExtensions = string.Empty;
            }
            if (!string.IsNullOrEmpty(processOptions1.ReMuxExtensions))
            {
                ReMuxExtensions.UnionWith(processOptions1.ReMuxExtensions.Split(','));
                processOptions1.ReMuxExtensions = string.Empty;
            }
            if (!string.IsNullOrEmpty(processOptions1.ReEncodeAudioFormats))
            {
                ReEncodeAudioFormats.UnionWith(processOptions1.ReEncodeAudioFormats.Split(','));
                processOptions1.ReEncodeAudioFormats = string.Empty;
            }
            if (!string.IsNullOrEmpty(processOptions1.KeepLanguages))
            {
                KeepLanguages.UnionWith(processOptions1.KeepLanguages.Split(','));
                processOptions1.KeepLanguages = string.Empty;
            }
            if (!string.IsNullOrEmpty(processOptions1.PreferredAudioFormats))
            {
                PreferredAudioFormats.AddRange(
                    processOptions1.PreferredAudioFormats.Split(
                        ',',
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                    )
                );
                processOptions1.PreferredAudioFormats = string.Empty;
            }

            // v1 -> v2 : Convert CSV to List<VideoFormat>
            if (
                !string.IsNullOrEmpty(processOptions1.ReEncodeVideoCodecs)
                && !string.IsNullOrEmpty(processOptions1.ReEncodeVideoFormats)
                && !string.IsNullOrEmpty(processOptions1.ReEncodeVideoProfiles)
            )
            {
                List<string> codecList = [.. processOptions1.ReEncodeVideoCodecs.Split(',')];
                List<string> formatList = [.. processOptions1.ReEncodeVideoFormats.Split(',')];
                List<string> profileList = [.. processOptions1.ReEncodeVideoProfiles.Split(',')];
                if (codecList.Count != formatList.Count || formatList.Count != profileList.Count)
                {
                    // The number of arguments has to match
                    throw new ArgumentException("ReEncodeVideo argument count mismatch");
                }

                for (int i = 0; i < codecList.Count; i++)
                {
                    VideoFormat videoFormat = new()
                    {
                        Codec = codecList.ElementAt(i),
                        Format = formatList.ElementAt(i),
                        Profile = profileList.ElementAt(i),
                    };

                    // Convert the * as wildcard to a null as any match
                    if (videoFormat.Codec.Equals("*", StringComparison.OrdinalIgnoreCase))
                    {
                        videoFormat.Codec = string.Empty;
                    }
                    if (videoFormat.Format.Equals("*", StringComparison.OrdinalIgnoreCase))
                    {
                        videoFormat.Format = string.Empty;
                    }
                    if (videoFormat.Profile.Equals("*", StringComparison.OrdinalIgnoreCase))
                    {
                        videoFormat.Profile = string.Empty;
                    }

                    ReEncodeVideo.Add(videoFormat);
                }
            }
            processOptions1.ReEncodeVideoCodecs = string.Empty;
            processOptions1.ReEncodeVideoFormats = string.Empty;
            processOptions1.ReEncodeVideoProfiles = string.Empty;
        }

        // v2
        if (version <= ProcessOptions2.Version)
        {
            // Get v2 schema
            // ProcessOptions2 processOptions2 = this;

            // v2 -> v3 : Convert ISO 639-2 to RFC 5646 language tags
            // TODO: Filter out lookups that fail
            DefaultLanguage = Language.Lookup.GetIetfFromIso(DefaultLanguage);
            List<string> oldList = [.. KeepLanguages];
            KeepLanguages.Clear();
            oldList.ForEach(item => KeepLanguages.Add(Language.Lookup.GetIetfFromIso(item)));

            // v2 -> v3 : Defaults
            KeepOriginalLanguage = true;
            RemoveClosedCaptions = true;
            SetIetfLanguageTags = true;
            SetTrackFlags = true;
        }

        // v3
        if (version <= ProcessOptions3.Version)
        {
            // Get v3 schema
            ProcessOptions3 processOptions3 = this;

            // v3 -> v4 : Convert KeepExtensions to IgnoreFiles
            foreach (string item in processOptions3.KeepExtensions)
            {
                // Convert ext to *.ext
                _ = FileIgnoreMasks.Add($"*{item}");
            }
            processOptions3.KeepExtensions.Clear();
        }
#pragma warning restore CS0618 // Type or member is obsolete

        // v4
    }

    public void SetDefaults()
    {
        DefaultLanguage = Language.English;
        DeInterlace = false;
        DeleteEmptyFolders = true;
        DeleteUnwantedExtensions = true;
        FileIgnoreList.Clear();
        KeepOriginalLanguage = true;
        ReEncode = true;
        RemoveClosedCaptions = true;
        RemoveDuplicateTracks = false;
        RemoveTags = true;
        RemoveUnwantedLanguageTracks = false;
        ReMux = true;
        RestoreFileTimestamp = false;
        SetIetfLanguageTags = true;
        SetTrackFlags = true;
        SetUnknownLanguage = true;
        SidecarUpdateOnToolChange = false;
        UseSidecarFiles = true;
        Verify = true;
        FileIgnoreMasks =
        [
            with(StringComparer.OrdinalIgnoreCase),
            "*.ass",
            "*.fuse_hidden*",
            "*.jpg",
            "*.nfo",
            "*.partial~",
            "*.png",
            "*.sample.*",
            "*.sample",
            "*.smi",
            "*.srt",
            "*.ssa",
            "*.vtt",
        ];
        KeepLanguages =
        [
            with(StringComparer.OrdinalIgnoreCase),
            "af",
            "en",
            "id",
            "ja",
            "ko",
            "zh",
        ];
        ReEncodeVideo =
        [
            new VideoFormat { Format = "h264", Profile = "Constrained Baseline@30" },
            new VideoFormat { Format = "indeo5" },
            new VideoFormat { Format = "mpeg2video" },
            new VideoFormat { Format = "mpeg4", Codec = "dx50" },
            new VideoFormat { Format = "msmpeg4v2", Codec = "mp42" },
            new VideoFormat { Format = "msmpeg4v3", Codec = "div3" },
            new VideoFormat { Format = "msrle" },
            new VideoFormat { Format = "rawvideo" },
            new VideoFormat { Format = "vc1" },
            new VideoFormat { Format = "wmv3" },
        ];
        ReEncodeAudioFormats =
        [
            with(StringComparer.OrdinalIgnoreCase),
            "adpcm_ms",
            "flac",
            "mp2",
            "opus",
            "pcm_s16le",
            "pcm_u8",
            "vorbis",
            "wmapro",
            "wmav2",
        ];
        ReMuxExtensions =
        [
            with(StringComparer.OrdinalIgnoreCase),
            ".asf",
            ".avi",
            ".dv",
            ".m2ts",
            ".m4v",
            ".mp4",
            ".mpg",
            ".mov",
            ".ts",
            ".vob",
            ".wmv",
        ];
        PreferredAudioFormats =
        [
            "truehd atmos",
            "truehd",
            "dts:x",
            "dts-hd master audio",
            "dts-hd high resolution audio",
            "dts",
            "e-ac-3",
            "ac-3",
        ];
        BackupAudioFormats = GetDefaultBackupAudioFormats();
    }

    private static List<string> GetDefaultBackupAudioFormats() => ["ac-3", "e-ac-3", "aac"];

    private static bool CleanFormatList(List<string> formatList, string setting)
    {
        int removed = formatList.RemoveAll(string.IsNullOrWhiteSpace);
        for (int i = 0; i < formatList.Count; i++)
        {
            formatList[i] = formatList[i].Trim();
        }
        if (removed == 0)
        {
            return false;
        }
        Log.Warning(
            "ProcessOptions:{Setting} has blank entries, ignoring : {Count}",
            setting,
            removed
        );
        return true;
    }

    public bool VerifyValues()
    {
        // Some values must be set
        if (string.IsNullOrEmpty(DefaultLanguage))
        {
            Log.Error("ProcessOptions:DefaultLanguage must be set");
            return false;
        }

        // Default to English if language not set
        if (string.IsNullOrEmpty(DefaultLanguage))
        {
            DefaultLanguage = Language.English;
        }

        // Always keep no linguistic content (zxx), undefined (und), and the default language
        _ = KeepLanguages.Add(Language.None);
        _ = KeepLanguages.Add(Language.Undefined);
        _ = KeepLanguages.Add(DefaultLanguage);

        // A removed track cannot be recovered, so only an explicit empty list turns the backup off
        BackupAudioFormats ??= GetDefaultBackupAudioFormats();
        if (
            CleanFormatList(BackupAudioFormats, nameof(BackupAudioFormats))
            && BackupAudioFormats.Count == 0
        )
        {
            BackupAudioFormats = GetDefaultBackupAudioFormats();
            Log.Warning(
                "ProcessOptions:{Setting} has only blank entries, using the default list : {Formats}",
                nameof(BackupAudioFormats),
                BackupAudioFormats
            );
        }
        _ = CleanFormatList(PreferredAudioFormats, nameof(PreferredAudioFormats));

        // Convert wildcards to regex
        FileIgnoreMaskToRegex();

        return true;
    }
}
