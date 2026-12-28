using System.Buffers;
using System.Text;

namespace PlexCleaner;

internal enum SubtitleEncoding
{
    Utf8,
    Windows1252,
    UndefinedByte,
    Mixed,
}

internal static class SubtitleText
{
    public const string Windows1252CharSet = "WINDOWS-1252";

    private static readonly List<string> s_windows1252Languages =
    [
        "en",
        "fr",
        "de",
        "es",
        "it",
        "pt",
        "nl",
        "sv",
        "da",
        "no",
        "nb",
        "nn",
        "fi",
        "is",
        "ca",
        "gl",
        "eu",
        "af",
    ];

    private static readonly SearchValues<byte> s_undefinedBytes = SearchValues.Create([
        0x81,
        0x8D,
        0x8F,
        0x90,
        0x9D,
    ]);

    public static SubtitleEncoding Classify(ReadOnlySpan<byte> text)
    {
        bool invalid = false;
        bool multiByte = false;
        for (ReadOnlySpan<byte> rest = text; !rest.IsEmpty; )
        {
            OperationStatus status = Rune.DecodeFromUtf8(rest, out _, out int consumed);
            invalid |= status != OperationStatus.Done;
            multiByte |= status == OperationStatus.Done && consumed > 1;
            rest = rest[consumed..];
        }

        // Converting text that is in part UTF-8 would damage that part
        return !invalid ? SubtitleEncoding.Utf8
            : multiByte ? SubtitleEncoding.Mixed
            : text.ContainsAny(s_undefinedBytes) ? SubtitleEncoding.UndefinedByte
            : SubtitleEncoding.Windows1252;
    }

    public static bool HasReplacementCharacter(ReadOnlySpan<byte> text) =>
        text.IndexOf("\uFFFD"u8) >= 0;

    // The tool later sets an undefined language to the default language
    public static bool IsWindows1252Language(string language) =>
        Language.IsMatch(
            Language.IsUndefined(language)
                ? Program.Config.ProcessOptions.DefaultLanguage
                : language,
            s_windows1252Languages
        );
}
