using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;
using Convert = PlexCleaner.Convert;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class StoppedStepLogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ToolsOptions1 _toolsOptions = Program.Config.ToolsOptions;
    private readonly bool _useSidecarFiles = Program.Config.ProcessOptions.UseSidecarFiles;
    private readonly MediaToolInfo _ffProbeInfo = Tools.FfProbe.Info;
    private readonly MediaToolInfo _mkvMergeInfo = Tools.MkvMerge.Info;
    private readonly MediaToolInfo _mediaInfoInfo = Tools.MediaInfo.Info;

    public StoppedStepLogTests()
    {
        _ = Directory.CreateDirectory(_directory);
        Program.Config.ProcessOptions.UseSidecarFiles = true;
        Program.Config.ToolsOptions = new ToolsOptions1
        {
            UseSystem = false,
            RootRelative = false,
            RootPath = _directory,
        };
    }

    public void Dispose()
    {
        Program.Config.ToolsOptions = _toolsOptions;
        Program.Config.ProcessOptions.UseSidecarFiles = _useSidecarFiles;
        Tools.FfProbe.Info = _ffProbeInfo;
        Tools.MkvMerge.Info = _mkvMergeInfo;
        Tools.MediaInfo.Info = _mediaInfoInfo;
        Directory.Delete(_directory, true);
    }

    private static async Task<bool> RunStepAsync(
        string step,
        ProcessFile processFile,
        CancellationToken stopToken
    )
    {
        string fileName = processFile.FileInfo.FullName;
        SelectMediaProps allTracks = new(processFile.MkvMergeProps, true);
        switch (step)
        {
            case "FindClosedCaptions":
                return await processFile.RemoveClosedCaptionsAsync(
                    false,
                    CancellationToken.None,
                    stopToken
                );
            case "RemoveSubtitles":
                processFile.MkvMergeProps.Subtitle.Add(
                    new SubtitleProps(processFile.MkvMergeProps)
                );
                return await processFile.RemoveSubtitlesAsync(CancellationToken.None, stopToken);
            case "ReMux":
                return await Convert.ReMuxAsync(
                    fileName,
                    () => false,
                    CancellationToken.None,
                    stopToken
                );
            case "ReMuxSelected":
                return (
                    await Convert.ReMuxToMkvAsync(
                        fileName,
                        allTracks,
                        () => false,
                        CancellationToken.None,
                        stopToken
                    )
                ).Success;
            case "ReEncode":
                return (
                    await Convert.ConvertToMkvAsync(
                        fileName,
                        new SelectMediaProps(processFile.FfProbeProps, true),
                        processFile.MkvMergeProps,
                        () => false,
                        CancellationToken.None,
                        stopToken
                    )
                ).Success;
            case "RestoreTrackFlags":
                return await Tools.MkvPropEdit.RestoreTrackFlagsAsync(
                    fileName,
                    processFile.MkvMergeProps.GetTrackList(),
                    CancellationToken.None,
                    stopToken
                );
            case "GetMediaProps":
                Program.Config.ProcessOptions.UseSidecarFiles = false;
                return await new ProcessFile(fileName).GetMediaPropsAsync(
                    CancellationToken.None,
                    stopToken
                );
            case "CreateSidecar":
                File.Delete(SidecarFile.GetSidecarName(fileName));
                return await new ProcessFile(fileName).GetMediaPropsAsync(
                    CancellationToken.None,
                    stopToken
                );
            case "InterlaceScan":
                return await processFile.DeInterlaceAsync(false, CancellationToken.None, stopToken);
            default:
                throw new ArgumentOutOfRangeException(nameof(step), step, null);
        }
    }

    [Theory]
    [InlineData("FindClosedCaptions", "Failed to find Closed Captions in video stream")]
    [InlineData("RemoveSubtitles", "Failed to remove subtitles")]
    [InlineData("ReMux", "Failed to remux using MkvMerge")]
    [InlineData("ReMuxSelected", "Failed to remux using MkvMerge")]
    [InlineData("ReEncode", "Failed to reencode using FfMpeg")]
    [InlineData("RestoreTrackFlags", "Failed execution of MkvPropEdit")]
    [InlineData("GetMediaProps", "Failed to get media tool info")]
    [InlineData("CreateSidecar", "Failed to read media properties")]
    [InlineData("InterlaceScan", "Failed to count interlaced frames")]
    public async Task Step_LogsAnError_OnlyWhenNotStopped(string step, string message)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tools are shell scripts");
        ProcessFile processFile = new(FakeTools.CopyUnverifiedSample(_directory));
        _ = (
            await processFile.GetMediaPropsAsync(
                CancellationToken.None,
                TestContext.Current.CancellationToken
            )
        )
            .Should()
            .BeTrue();
        foreach (
            MediaTool tool in new MediaTool[]
            {
                Tools.FfMpeg,
                Tools.FfProbe,
                Tools.MkvMerge,
                Tools.MkvPropEdit,
                Tools.MediaInfo,
            }
        )
        {
            FakeTools.WriteScript(tool.GetToolPath(), "exit 2\n");
        }

        IReadOnlyList<LogEvent> stopped = await LogCapture.CaptureAsync(async () =>
            _ = (await RunStepAsync(step, processFile, new CancellationToken(true)))
                .Should()
                .BeFalse()
        );
        IReadOnlyList<LogEvent> failed = await LogCapture.CaptureAsync(async () =>
            _ = (await RunStepAsync(step, processFile, TestContext.Current.CancellationToken))
                .Should()
                .BeFalse()
        );

        _ = LogCapture.Messages(stopped, LogEventLevel.Error).Should().BeEmpty();
        _ = LogCapture
            .Messages(failed, LogEventLevel.Error)
            .Should()
            .Contain(error => error.StartsWith(message, StringComparison.Ordinal));
    }
}
