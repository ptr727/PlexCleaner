using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using AwesomeAssertions;
using Xunit;
using SystemProcess = System.Diagnostics.Process;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed partial class SignalTests : IDisposable
{
    private const int SigHup = 1;
    private const int SigInt = 2;
    private const int SigKill = 9;
    private const int SigTerm = 15;
    private const int SigAbort = 6;
    private static readonly TimeSpan s_bound = TimeSpan.FromSeconds(60);

    // The app's default, which the command line does not change
    private static readonly TimeSpan s_killBound = TimeSpan.FromSeconds(5);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly string _binDirectory;
    private readonly string _mediaDirectory;
    private readonly string _settingsFile;
    private readonly StringBuilder _standardError = new();
    private SystemProcess? _runner;

    public SignalTests()
    {
        _binDirectory = Path.Combine(_directory, "bin");
        _mediaDirectory = Path.Combine(_directory, "media");
        _settingsFile = Path.Combine(_directory, "settings.json");
        _ = Directory.CreateDirectory(_binDirectory);
        _ = Directory.CreateDirectory(_mediaDirectory);
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            int? toolPid = ReadPid("tool.pid");
            int? appPid = ReadPid("app.pid");
            bool toolAlive = toolPid is { } tool && IsAlive(tool);
            bool appAlive = appPid is { } app && IsAlive(app);
            if (_runner is not null && (!_runner.HasExited || toolAlive || appAlive))
            {
                _ = Kill(-_runner.Id, SigKill);
            }
            if (toolAlive)
            {
                _ = Kill(toolPid!.Value, SigKill);
            }
            if (appAlive)
            {
                _ = Kill(appPid!.Value, SigKill);
            }
        }
        _runner?.Dispose();
        Directory.Delete(_directory, true);
    }

    [Theory]
    [InlineData(SigInt, false)]
    [InlineData(SigTerm, false)]
    [InlineData(SigTerm, true)]
    [InlineData(SigHup, false)]
    [InlineData(SigHup, true)]
    public void App_Signaled_Alone_Dies_By_The_Signal_And_Holds_Nothing(
        int signal,
        bool toolIgnoresStop
    )
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test needs Linux signals and setsid");
        PrepareFixture(toolIgnoresStop);

        StringBuilder output = Start(loop: false);
        WaitForToolRunning();
        int appPid = ReadPid("app.pid")!.Value;
        int toolPid = ReadPid("tool.pid")!.Value;

        _ = Kill(appPid, signal).Should().Be(0);
        WaitForRunnerExit();

        string log = output.ToString();
        string signalName = SignalName(signal);
        _ = log.Should().Contain($"Operation interrupted : {signalName}");
        _ = log.Should().Contain($"Exit Code : {128 + signal}");
        _ = log.Should().Contain($"status={128 + signal}");
        if (signal == SigTerm)
        {
            _ = _standardError.ToString().Should().Contain("Terminated");
        }
        WaitFor(() => !IsAlive(toolPid), "the tool to end");
        AssertMediaDirectoryHoldsOnlyTheMedia();
        if (!toolIgnoresStop)
        {
            _ = File.ReadAllText(Path.Combine(_directory, "signals")).Should().NotBeEmpty();
        }
    }

    [Theory]
    [InlineData(SigHup, SigHup)]
    [InlineData(SigHup, SigInt)]
    [InlineData(SigHup, SigTerm)]
    [InlineData(SigInt, SigHup)]
    [InlineData(SigTerm, SigHup)]
    public void App_Signaled_With_A_Sighup_Lets_The_Tool_Finish_Its_Stop(int first, int second)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test needs Linux signals and setsid");
        PrepareHeldStopFixture();

        StringBuilder output = Start(loop: false);
        WaitForToolRunning();
        int appPid = ReadPid("app.pid")!.Value;

        SendAndWaitForLine(output, appPid, first);
        SendAndWaitForLine(output, appPid, second);
        File.WriteAllText(Path.Combine(_directory, "release"), string.Empty);
        WaitForRunnerExit();

        string log = output.ToString();
        _ = log.Should().NotContain("Operation interrupted again");
        _ = log.Should().Contain($"status={128 + first}");
        _ = File.Exists(Path.Combine(_directory, "finished")).Should().BeTrue();
        AssertMediaDirectoryHoldsOnlyTheMedia();
    }

    [Theory]
    [InlineData(SigInt)]
    [InlineData(SigTerm)]
    public void App_Signaled_Twice_After_A_Sighup_Ends_The_Tool(int signal)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test needs Linux signals and setsid");
        PrepareHeldStopFixture();

        StringBuilder output = Start(loop: false);
        WaitForToolRunning();
        int appPid = ReadPid("app.pid")!.Value;
        int toolPid = ReadPid("tool.pid")!.Value;

        // The SIGHUP arms the kill bound, so a tool that ends sooner than that was ended by the last signal
        long hangup = Stopwatch.GetTimestamp();
        SendAndWaitForLine(output, appPid, SigHup);
        SendAndWaitForLine(output, appPid, signal);
        _ = Snapshot(output).Should().NotContain("Operation interrupted again");
        SendAndWaitForLine(output, appPid, signal);
        WaitFor(() => !IsAlive(toolPid), "the tool to end");
        _ = Stopwatch.GetElapsedTime(hangup).Should().BeLessThan(s_killBound);
        WaitForRunnerExit();

        string log = output.ToString();
        _ = log.Should().Contain($"Operation interrupted again : {SignalName(signal)}");
        _ = log.Should().Contain($"status={128 + SigHup}");
        _ = File.Exists(Path.Combine(_directory, "finished")).Should().BeFalse();
        AssertMediaDirectoryHoldsOnlyTheMedia();
    }

    [Fact]
    public void App_Started_With_Sighup_Ignored_Runs_On_After_A_Sighup()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test needs Linux signals and setsid");
        PrepareFixture(toolIgnoresStop: false);

        StringBuilder output = Start(loop: false, ignoreHangup: true);
        WaitForToolRunning();
        int appPid = ReadPid("app.pid")!.Value;

        _ = Kill(appPid, SigHup).Should().Be(0);
        _ = _runner!.WaitForExit(TimeSpan.FromSeconds(2)).Should().BeFalse("SIGHUP is ignored");
        _ = Kill(appPid, SigTerm).Should().Be(0);
        WaitForRunnerExit();

        string log = output.ToString();
        _ = log.Should().NotContain("SIGHUP");
        _ = log.Should().Contain("Operation interrupted : SIGTERM");
        _ = log.Should().Contain($"status={128 + SigTerm}");
    }

    [Fact]
    public void App_Signaled_In_Its_Process_Group_Stops_The_Calling_Loop_And_Leaves_No_Tool()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test needs Linux signals and setsid");
        PrepareFixture(toolIgnoresStop: false);

        StringBuilder output = Start(loop: true);
        WaitForToolRunning();
        int toolPid = ReadPid("tool.pid")!.Value;

        _ = Kill(-_runner!.Id, SigInt).Should().Be(0);
        WaitForRunnerExit();

        string log = output.ToString();
        _ = log.Should().Contain("Operation interrupted : SIGINT");
        _ = log.Should().NotContain("iteration-1");
        _ = log.Should().NotContain("loop-completed");
        _ = File.Exists(Path.Combine(_directory, "app2.pid")).Should().BeFalse();
        WaitFor(() => !IsAlive(toolPid), "the tool to end");
        AssertMediaDirectoryHoldsOnlyTheMedia();
    }

    [Theory]
    [InlineData(SigInt, false)]
    [InlineData(SigTerm, false)]
    [InlineData(SigTerm, true)]
    public void App_Signaled_While_Remuxing_A_File_Keeps_The_Source_And_Leaves_No_Partial_Output(
        int signal,
        bool toolIgnoresStop
    )
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test needs Linux signals and setsid");
        PrepareRemuxFixture(toolIgnoresStop);

        StringBuilder output = Start(loop: false);
        WaitForToolRunning();
        int toolPid = ReadPid("tool.pid")!.Value;
        _ = File.Exists(Path.Combine(_mediaDirectory, "a.tmp2")).Should().BeTrue();

        _ = Kill(ReadPid("app.pid")!.Value, signal).Should().Be(0);
        WaitForRunnerExit();

        string log = output.ToString();
        string signalName = SignalName(signal);
        _ = log.Should().Contain("Remux using MkvMerge");
        _ = log.Should().Contain($"Operation interrupted : {signalName}");
        _ = log.Should().NotContain("Remux using FfMpeg");
        _ = log.Should().Contain("Total files : 1");
        _ = log.Should().Contain($"Exit Code : {128 + signal}");
        _ = log.Should().Contain($"status={128 + signal}");
        WaitFor(() => !IsAlive(toolPid), "the tool to end");
        AssertMediaDirectoryHoldsOnlyTheMedia("a.mp4");
        _ = File.ReadAllText(Path.Combine(_mediaDirectory, "a.mp4")).Should().Be("source");
    }

    [Fact]
    public void App_With_An_Unhandled_Exception_Dies_By_The_Abort_And_Holds_Nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test needs Linux signals and setsid");
        PrepareFixture(toolIgnoresStop: false);

        StringBuilder output = Start(loop: false, hook: StartupHook.ThrowFileVariable);
        WaitForToolRunning();
        int toolPid = ReadPid("tool.pid")!.Value;

        ThrowInApp();

        AssertDiedByTheAbort(output);
        WaitFor(() => !IsAlive(toolPid), "the tool to end");
        AssertMediaDirectoryHoldsOnlyTheMedia();
    }

    // A tool that ignores the stop ends only by the kill, which the partial output removal waits on
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void App_With_An_Unhandled_Exception_While_Remuxing_Changes_No_Later_File(
        bool toolIgnoresStop
    )
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test needs Linux signals and setsid");
        PrepareRemuxFixture(toolIgnoresStop);
        string source = Path.Combine(_mediaDirectory, "a.mp4");
        // Processing renames this extension to lowercase without running a tool
        string later = Path.Combine(_mediaDirectory, "b.MKV");
        File.WriteAllText(later, "later");

        StringBuilder output = Start(loop: false, StartupHook.ThrowFileVariable, [source, later]);
        WaitForToolRunning();
        int toolPid = ReadPid("tool.pid")!.Value;

        ThrowInApp();

        AssertDiedByTheAbort(output);
        WaitFor(() => !IsAlive(toolPid), "the tool to end");
        _ = Directory
            .GetFileSystemEntries(_mediaDirectory)
            .Should()
            .BeEquivalentTo([source, later]);
        _ = File.ReadAllText(source).Should().Be("source");
    }

    [Fact]
    public void App_With_An_Unhandled_Exception_Waits_For_The_Kill_Before_It_Aborts()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test needs Linux signals and setsid");
        PrepareFixture(toolIgnoresStop: false);

        StringBuilder output = Start(loop: false, hook: StartupHook.ThrowDuringKillVariable);

        AssertDiedByTheAbort(output);
        _ = _standardError.ToString().Should().Contain(StartupHook.KillFinished);
    }

    // The startup hook in the app throws once this file exists
    private void ThrowInApp() => File.WriteAllText(Path.Combine(_directory, "throw"), string.Empty);

    private void AssertDiedByTheAbort(StringBuilder output)
    {
        WaitForRunnerExit();

        _ = _standardError
            .ToString()
            .Should()
            .Contain("Unhandled exception: ")
            .And.Contain(StartupHook.Message);
        _ = output.ToString().Should().Contain($"status={128 + SigAbort}");
    }

    private void AssertMediaDirectoryHoldsOnlyTheMedia(string name = "a.mkv") =>
        _ = Directory
            .GetFileSystemEntries(_mediaDirectory)
            .Should()
            .Equal(Path.Combine(_mediaDirectory, name));

    private void PrepareFixture(bool toolIgnoresStop)
    {
        PlexCleaner.ConfigFileJsonSchema4.WriteDefaultsToFile(_settingsFile);
        File.WriteAllBytes(Path.Combine(_mediaDirectory, "a.mkv"), []);
        WriteTool("ffmpeg", WaitScript(toolIgnoresStop));
    }

    private void PrepareRemuxFixture(bool toolIgnoresStop)
    {
        PlexCleaner.ConfigFileJsonSchema4.WriteDefaultsToFile(_settingsFile);
        File.WriteAllText(Path.Combine(_mediaDirectory, "a.mp4"), "source");
        WriteTool("ffmpeg", "echo 'ffmpeg version 99.0'\n");
        WriteTool("ffprobe", "echo 'ffprobe version 99.0'\n");
        WriteTool("HandBrakeCLI", "echo 'HandBrake 99.0.0'\n");
        WriteTool("mediainfo", "echo 'MediaInfo Command line,'\necho 'MediaInfoLib - v99.0'\n");
        WriteTool("mkvpropedit", "echo \"mkvpropedit v99.0 ('Test') 64-bit\"\n");
        WriteTool("7z", "echo '7-Zip 99.00 (x64) : Copyright'\n");
        WriteTool(
            "mkvmerge",
            "if [ \"$1\" = --version ]; then echo \"mkvmerge v99.0 ('Test') 64-bit\"; exit 0; fi\n"
                + "echo partial > \"$FIXTURE/media/a.tmp2\"\n"
                + WaitScript(toolIgnoresStop)
        );
    }

    // The tool stays in its stop until the release file exists, so a kill leaves no finished file
    private void PrepareHeldStopFixture()
    {
        PlexCleaner.ConfigFileJsonSchema4.WriteDefaultsToFile(_settingsFile);
        File.WriteAllBytes(Path.Combine(_mediaDirectory, "a.mkv"), []);
        WriteTool(
            "ffmpeg",
            "trap 'while [ ! -f \"$FIXTURE/release\" ]; do sleep 0.05; done; echo > \"$FIXTURE/finished\"; exit 0' INT TERM\n"
                + "echo $$ > \"$FIXTURE/tool.pid\"\nwhile :; do sleep 0.2; done\n"
        );
    }

    // Waiting for the line keeps the kernel from merging two signals into one
    private static void SendAndWaitForLine(StringBuilder output, int appPid, int signal)
    {
        string line = $": {SignalName(signal)}";
        int seen = Snapshot(output).Split(line).Length;
        _ = Kill(appPid, signal).Should().Be(0);
        WaitFor(() => Snapshot(output).Split(line).Length > seen, $"the {SignalName(signal)} line");
    }

    private static string Snapshot(StringBuilder output)
    {
        lock (output)
        {
            return output.ToString();
        }
    }

    private static string SignalName(int signal) =>
        signal switch
        {
            SigHup => "SIGHUP",
            SigInt => "SIGINT",
            _ => "SIGTERM",
        };

    private static string WaitScript(bool ignoresStop)
    {
        string trap = ignoresStop
            ? "trap '' INT TERM"
            : "trap 'echo INT >> \"$FIXTURE/signals\"; exit 0' INT\ntrap 'echo TERM >> \"$FIXTURE/signals\"; exit 0' TERM";
        return $"{trap}\necho $$ > \"$FIXTURE/tool.pid\"\nwhile :; do sleep 0.2; done\n";
    }

    private void WriteTool(string name, string body)
    {
        string path = Path.Combine(_binDirectory, name);
        File.WriteAllText(path, $"#!/bin/sh\n{body}");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            );
        }
    }

    private StringBuilder Start(
        bool loop,
        string? hook = null,
        string[]? mediaFiles = null,
        bool ignoreHangup = false
    )
    {
        string dotnet = Path.GetFullPath(
            Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet")
        );
        string app = Path.Combine(AppContext.BaseDirectory, "PlexCleaner.dll");

        string recorder = "sh -c 'echo $$ > \"$FIXTURE/app$1.pid\"; shift; exec \"$@\"' sh";
        string signals = ignoreHangup
            ? "--default-signal=INT,QUIT --ignore-signal=HUP"
            : "--default-signal=INT,QUIT,HUP";
        string script = loop
            ? $"for i in 1 2; do {recorder} $i env {signals} \"$@\"; echo \"iteration-$i status=$?\"; done; echo loop-completed"
            : $"{recorder} \"\" env {signals} \"$@\"; echo \"status=$?\"";
        if (hook is not null)
        {
            // The abort is expected, so it leaves no core dump behind
            script = $"ulimit -c 0; {script}";
        }
        SystemProcess runner = new()
        {
            StartInfo = new ProcessStartInfo("env")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };
        foreach (
            string argument in (string[])
                [
                    "--default-signal=INT,QUIT",
                    "setsid",
                    "bash",
                    "-c",
                    script,
                    "bash",
                    dotnet,
                    app,
                    "process",
                    "--settingsfile",
                    _settingsFile,
                    .. (mediaFiles ?? [_mediaDirectory]).SelectMany(path =>
                        (string[])["--mediafiles", path]
                    ),
                ]
        )
        {
            runner.StartInfo.ArgumentList.Add(argument);
        }
        if (hook is not null)
        {
            runner.StartInfo.Environment["DOTNET_STARTUP_HOOKS"] = typeof(StartupHook)
                .Assembly
                .Location;
            // The kill mode reads only that its variable is set
            runner.StartInfo.Environment[hook] = Path.Combine(_directory, "throw");
        }
        runner.StartInfo.Environment["FIXTURE"] = _directory;
        runner.StartInfo.Environment["PATH"] =
            _binDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        StringBuilder output = new();
        runner.OutputDataReceived += (_, e) =>
        {
            lock (output)
            {
                _ = output.AppendLine(e.Data);
            }
        };
        runner.ErrorDataReceived += (_, e) =>
        {
            lock (_standardError)
            {
                _ = _standardError.AppendLine(e.Data);
            }
        };
        _ = runner.Start();
        _runner = runner;
        runner.BeginOutputReadLine();
        runner.BeginErrorReadLine();
        return output;
    }

    private void WaitForToolRunning() =>
        WaitFor(() => ReadPid("tool.pid") is not null, "the tool to start");

    private void WaitForRunnerExit()
    {
        _ = _runner!.WaitForExit(s_bound).Should().BeTrue("the run should end within the bound");

        _runner.WaitForExit();
    }

    private int? ReadPid(string name)
    {
        string path = Path.Combine(_directory, name);
        return
            File.Exists(path)
            && int.TryParse(
                File.ReadAllText(path).Trim(),
                CultureInfo.InvariantCulture,
                out int pid
            )
            ? pid
            : null;
    }

    private static void WaitFor(Func<bool> condition, string description)
    {
        long start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            if (Stopwatch.GetElapsedTime(start) > s_bound)
            {
                Assert.Fail($"Gave up waiting for {description}");
            }
            Thread.Sleep(50);
        }
    }

    private static bool IsAlive(int pid)
    {
        if (Kill(pid, 0) != 0)
        {
            return false;
        }

        try
        {
            return !File.ReadAllText($"/proc/{pid}/stat").Contains(") Z", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return !File.Exists("/proc/self/stat");
        }
    }

    [LibraryImport("libc", EntryPoint = "kill")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Kill(int processId, int signalNumber);
}
