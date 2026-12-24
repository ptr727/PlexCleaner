using ptr727.LanguageTags;

namespace PlexCleaner;

internal class Language
{
    public const string Undefined = "und";
    public const string None = "zxx";
    public const string English = "en";

    public static readonly LanguageLookup Lookup = new();
    private static readonly Rfc5646Data s_rfc5646Data = Rfc5646Data.Create();

    public static bool IsUndefined(string language) =>
        string.IsNullOrEmpty(language)
        || language.Equals(Undefined, StringComparison.OrdinalIgnoreCase);

    public static bool IsMatch(string language, IEnumerable<string> prefixList) =>
        // Match language with any of the prefixes
        prefixList.Any(prefix => Lookup.IsMatch(prefix, language));

    // A plain "zh" can be Simplified or Traditional, a plain "en" is always Latin
    public static bool IsScriptUnknown(string language) =>
        LanguageTag.TryParse(language, out LanguageTag? tag)
        && string.IsNullOrEmpty(tag.Script)
        && s_rfc5646Data.Find(tag.Language, false)
            is {
                Type: Rfc5646Record.RecordType.Language,
                Scope: not Rfc5646Record.RecordScope.Special
            } record
        && string.IsNullOrEmpty(record.SuppressScript);

    public static List<string> GetLanguageList(IEnumerable<TrackProps> tracks)
    {
        // Create case insensitive set
        HashSet<string> languages = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (TrackProps item in tracks)
        {
            _ = languages.Add(item.LanguageIetf);
        }
        return [.. languages];
    }
}
