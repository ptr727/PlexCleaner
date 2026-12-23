using PlexCleaner;

namespace PlexCleanerTests;

internal static class TestTracks
{
    // Tracks are format:language, then -o for the original language flag or -d for the Default flag
    public static void AddAudio(MediaProps mediaProps, string tracks)
    {
        foreach (string track in tracks.Split(','))
        {
            string[] parts = track.Split(':');
            string language = parts[1];
            mediaProps.Audio.Add(
                new AudioProps(mediaProps)
                {
                    Number = mediaProps.Audio.Count + 1,
                    Format = parts[0],
                    LanguageIetf = language[..2],
                    Flags = language[2..] switch
                    {
                        "" => TrackProps.FlagsType.None,
                        "-o" => TrackProps.FlagsType.Original,
                        "-d" => TrackProps.FlagsType.Default,
                        _ => throw new NotImplementedException(),
                    },
                }
            );
        }
    }
}
