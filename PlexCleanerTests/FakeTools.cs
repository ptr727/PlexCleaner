using System.Text.Json.Nodes;
using PlexCleaner;
using ptr727.Utilities;

namespace PlexCleanerTests;

internal static class FakeTools
{
    public static void WriteScript(string fileName, string body, bool executable = true)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(fileName)!);
        File.WriteAllText(fileName, "#!/bin/sh\n" + body);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                fileName,
                UnixFileMode.UserRead
                    | UnixFileMode.UserWrite
                    | (executable ? UnixFileMode.UserExecute : UnixFileMode.None)
            );
        }
    }

    // Prefixes a FfMpeg script that counts its runs, so every track reads as damaged without a counted run
    public const string EveryTrackDamaged =
        "case \"$*\" in *-xerror*\"-map 0:\"[0-9]*) exit 1 ;; esac\n";

    // A verify that fails runs twice, so the second run fails like the counted step without a count of its own
    public static string RepeatFailedVerify(int step = 1) =>
        $"if [ \"$(cat \"$0.step\" 2>/dev/null)\" = {step} ] && [ ! -e \"$0.again\" ]; then touch \"$0.again\"; exit 183; fi\n";

    // The sample sidecar supplies the media props, so only the step under test needs a tool
    public static string CopyUnverifiedSample(
        string directory,
        SidecarFile.StatesType state = SidecarFile.StatesType.None
    )
    {
        Tools.FfProbe.Info = new MediaToolInfo(Tools.FfProbe) { Version = "8.0.1" };
        Tools.MkvMerge.Info = new MediaToolInfo(Tools.MkvMerge) { Version = "96.0" };
        Tools.MediaInfo.Info = new MediaToolInfo(Tools.MediaInfo) { Version = "25.10" };

        string mediaFile = Path.Combine(directory, "name.mkv");
        File.Copy(
            Path.Combine(PlexCleanerFixture.GetSamplesAbsoluteDirectory(), "Sidecar.v5.mkv"),
            mediaFile
        );

        JsonNode sidecar = ReadSampleSidecar();
        sidecar["State"] = (int)state;
        File.WriteAllText(Path.Combine(directory, "name.PlexCleaner"), sidecar.ToJsonString());
        return mediaFile;
    }

    public static string WritePackets(
        string directory,
        string name,
        IEnumerable<(string CodecType, long StreamIndex, double Dts, long Size)> packets
    )
    {
        JsonArray array = [];
        foreach ((string codecType, long streamIndex, double dts, long size) in packets)
        {
            array.Add(
                new JsonObject
                {
                    ["codec_type"] = codecType,
                    ["stream_index"] = streamIndex,
                    ["pts_time"] = dts,
                    ["dts_time"] = dts,
                    ["duration_time"] = 0.5,
                    ["size"] = size,
                }
            );
        }
        string fileName = Path.Combine(directory, name + ".json");
        File.WriteAllText(fileName, new JsonObject { ["packets"] = array }.ToJsonString());
        return fileName;
    }

    public static int ReadSidecarState(string sidecarPath) =>
        JsonNode.Parse(File.ReadAllText(sidecarPath))!["State"]!.GetValue<int>();

    // A shell case answering an identify with the sample tracks, so a rewrite can restore the language tags
    public static string SampleIdentifyCase(string directory)
    {
        string json = Path.Combine(directory, "MkvMergeInfoData.json");
        File.WriteAllText(
            json,
            StringCompression.Decompress(
                ReadSampleSidecar()["MkvMergeInfoData"]!.GetValue<string>()
            )
        );
        return $"case \"$*\" in *--identify*) cat \"{json}\"; exit 0 ;; esac\n";
    }

    private static JsonNode ReadSampleSidecar() =>
        JsonNode.Parse(
            File.ReadAllText(
                Path.Combine(
                    PlexCleanerFixture.GetSamplesAbsoluteDirectory(),
                    "Sidecar.v5.PlexCleaner"
                )
            )
        )!;

    // A test reads the sample identify, changes what it tests, and writes it where its fake answers from
    public static string WriteChangedIdentify(
        string directory,
        string name,
        Action<JsonNode> change
    )
    {
        string json = Path.Combine(directory, name);
        JsonNode identify = JsonNode.Parse(
            File.ReadAllText(Path.Combine(directory, "MkvMergeInfoData.json"))
        )!;
        change(identify);
        File.WriteAllText(json, identify.ToJsonString());
        return json;
    }

    // The tools return the stored sample data, so a media refresh after a replace can run
    public static void WriteSampleToolData(string directory, string identifyCase = "")
    {
        JsonNode stored = ReadSampleSidecar();
        foreach (string key in new[] { "MediaInfoData", "FfProbeInfoData" })
        {
            File.WriteAllText(
                Path.Combine(directory, key + ".json"),
                StringCompression.Decompress(stored[key]!.GetValue<string>())
            );
        }
        WriteScript(
            Tools.MediaInfo.GetToolPath(),
            $"cat \"{Path.Combine(directory, "MediaInfoData.json")}\"\n"
        );
        WriteScript(
            Tools.FfProbe.GetToolPath(),
            $"cat \"{Path.Combine(directory, "FfProbeInfoData.json")}\"\n"
        );

        // A remux writes its tool name into each temp output
        WriteScript(
            Tools.MkvMerge.GetToolPath(),
            identifyCase
                + SampleIdentifyCase(directory)
                + "for a; do case $a in *.tmp*) echo mkvmerge > \"$a\" ;; esac; done\n"
        );
    }
}
