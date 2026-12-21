using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class CustomExitCodeTests : IDisposable
{
    private readonly int _threadCount = Program.Options.ThreadCount;

    public CustomExitCodeTests() => Program.Options.ThreadCount = 1;

    public void Dispose() => Program.Options.ThreadCount = _threadCount;

    private sealed class StubPlugin(Func<string, bool> result) : IProcessPlugin
    {
        public string Name => nameof(StubPlugin);

        public bool Initialize(IPluginHost host) => true;

        public Task<bool> ProcessFileAsync(
            string fileName,
            CancellationToken killToken,
            CancellationToken stopToken
        ) => Task.FromResult(result(fileName));
    }

    private static Task<int> RunAsync(Func<string, bool> result) =>
        Program.RunCustomAsync(
            new StubPlugin(result),
            ["a.mkv", "b.mkv", "c.mkv"],
            TestContext.Current.CancellationToken,
            CancellationToken.None
        );

    [Fact]
    public async Task Custom_AllFilesFail_ExitsOne() =>
        _ = (await RunAsync(_ => false)).Should().Be(1);

    [Fact]
    public async Task Custom_SomeFilesFail_ExitsOne() =>
        _ = (await RunAsync(name => name != "b.mkv")).Should().Be(1);

    [Fact]
    public async Task Custom_AllFilesSucceed_ExitsZero() =>
        _ = (await RunAsync(_ => true)).Should().Be(0);

    [Fact]
    public async Task Custom_PluginThrows_ExitsOne() =>
        _ = (await RunAsync(_ => throw new InvalidOperationException("plugin failure")))
            .Should()
            .Be(1);

    [Fact]
    public async Task Custom_StopRequested_ExitsOne()
    {
        using CancellationTokenSource stopSource = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken
        );
        await stopSource.CancelAsync();

        int exitCode = await Program.RunCustomAsync(
            new StubPlugin(_ => true),
            ["a.mkv"],
            stopSource.Token,
            CancellationToken.None
        );

        _ = exitCode.Should().Be(1);
    }

    [Fact]
    public async Task ProcessDriver_FileFails_StillSucceedsWithErrorCount()
    {
        (bool success, int errorCount) = await ProcessDriver.ProcessFilesAsync(
            ["a.mkv", "b.mkv"],
            nameof(ProcessDriver_FileFails_StillSucceedsWithErrorCount),
            false,
            fileName => Task.FromResult(fileName != "a.mkv"),
            TestContext.Current.CancellationToken
        );

        _ = success.Should().BeTrue();
        _ = errorCount.Should().Be(1);
    }
}
