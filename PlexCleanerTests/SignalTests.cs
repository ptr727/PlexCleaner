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
    private const int SigInt = 2;
    private const int SigKill = 9;
    private const int SigTerm = 15;
    private static readonly TimeSpan s_bound = TimeSpan.FromSeconds(60);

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
        string signalName = signal == SigInt ? "SIGINT" : "SIGTERM";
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

    private void AssertMediaDirectoryHoldsOnlyTheMedia() =>
        _ = Directory
            .GetFileSystemEntries(_mediaDirectory)
            .Should()
            .Equal(Path.Combine(_mediaDirectory, "a.mkv"));

    private void PrepareFixture(bool toolIgnoresStop)
    {
        PlexCleaner.ConfigFileJsonSchema4.WriteDefaultsToFile(_settingsFile);
        File.WriteAllBytes(Path.Combine(_mediaDirectory, "a.mkv"), []);
        string trap = toolIgnoresStop
            ? "trap '' INT TERM"
            : "trap 'echo INT >> \"$FIXTURE/signals\"; exit 0' INT\ntrap 'echo TERM >> \"$FIXTURE/signals\"; exit 0' TERM";
        string script =
            $"#!/bin/sh\n{trap}\necho $$ > \"$FIXTURE/tool.pid\"\nwhile :; do sleep 0.2; done\n";
        string path = Path.Combine(_binDirectory, "ffmpeg");
        File.WriteAllText(path, script);
        File.SetUnixFileMode(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        );
    }

    private StringBuilder Start(bool loop)
    {
        string dotnet = Path.GetFullPath(
            Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet")
        );
        string app = Path.Combine(AppContext.BaseDirectory, "PlexCleaner.dll");

        string recorder = "sh -c 'echo $$ > \"$FIXTURE/app$1.pid\"; shift; exec \"$@\"' sh";
        string script = loop
            ? $"for i in 1 2; do {recorder} $i env --default-signal=INT,QUIT \"$@\"; echo \"iteration-$i status=$?\"; done; echo loop-completed"
            : $"{recorder} \"\" env --default-signal=INT,QUIT \"$@\"; echo \"status=$?\"";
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
                    "--mediafiles",
                    _mediaDirectory,
                ]
        )
        {
            runner.StartInfo.ArgumentList.Add(argument);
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

        _ = _runner.WaitForExit(s_bound).Should().BeTrue("the output should reach its end");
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

        string stat = $"/proc/{pid}/stat";
        if (!File.Exists(stat))
        {
            return !File.Exists("/proc/self/stat");
        }
        string text = File.ReadAllText(stat);
        return !text.Contains(") Z", StringComparison.Ordinal);
    }

    [LibraryImport("libc", EntryPoint = "kill")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Kill(int processId, int signalNumber);
}
