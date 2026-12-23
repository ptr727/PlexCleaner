using AwesomeAssertions;
using PlexCleaner;
using Serilog.Events;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public class PluginLoaderTests
{
    private static string ExamplePluginPath =>
        Path.Combine(AppContext.BaseDirectory, "MatroskaHeaderCleanup.dll");

    [Fact]
    public void Load_ExamplePlugin_ReturnsInitializedPlugin()
    {
        IProcessPlugin? plugin = PluginLoader.Load(new FileInfo(ExamplePluginPath));

        // A non-null typed return proves the loaded type satisfies the host's IProcessPlugin
        // (single shared type identity) and that Initialize accepted the host
        _ = plugin.Should().NotBeNull();
        IProcessPlugin loaded = plugin;
        _ = loaded.Name.Should().Be("MatroskaHeaderCleanup");
        _ = loaded.GetType().Assembly.GetName().Name.Should().Be("MatroskaHeaderCleanup");
    }

    [Fact]
    public void Load_DtsTimestampRepairPlugin_ReturnsInitializedPlugin()
    {
        IProcessPlugin? plugin = PluginLoader.Load(
            new FileInfo(Path.Combine(AppContext.BaseDirectory, "DtsTimestampRepair.dll"))
        );

        _ = plugin.Should().NotBeNull();
        IProcessPlugin loaded = plugin;
        _ = loaded.Name.Should().Be("DtsTimestampRepair");
        _ = loaded.GetType().Assembly.GetName().Name.Should().Be("DtsTimestampRepair");
    }

    [Fact]
    public void Load_MissingAssembly_ReturnsNull()
    {
        IProcessPlugin? plugin = PluginLoader.Load(
            new FileInfo(Path.Combine(AppContext.BaseDirectory, "DoesNotExist.dll"))
        );

        _ = plugin.Should().BeNull();
    }

    [Fact]
    public void Load_AssemblyWithoutPlugin_ReturnsNull()
    {
        IProcessPlugin? plugin = null;

        IReadOnlyList<LogEvent> events = LogCapture.Capture(() =>
            plugin = PluginLoader.Load(
                new FileInfo(Path.Combine(AppContext.BaseDirectory, "AwesomeAssertions.dll"))
            )
        );

        _ = plugin.Should().BeNull();
        _ = LogCapture
            .Messages(events, LogEventLevel.Error)
            .Should()
            .ContainSingle()
            .Which.Should()
            .StartWith("Plugin assembly must contain exactly one IProcessPlugin implementation");
    }

    [Theory]
    [InlineData("MatroskaHeaderCleanup.dll")]
    [InlineData("DtsTimestampRepair.dll")]
    public void Initialize_OtherPluginApiVersion_IsRefused(string assembly)
    {
        IProcessPlugin? plugin = PluginLoader.Load(
            new FileInfo(Path.Combine(AppContext.BaseDirectory, assembly))
        );

        _ = plugin.Should().NotBeNull();
        _ = plugin.Initialize(new OtherVersionHost()).Should().BeFalse();
    }

    private sealed class OtherVersionHost : IPluginHost
    {
        public int PluginApiVersion => PluginApi.Version + 1;
        public string ApplicationVersion => "1.0";
        public string OperatingSystem => "test";
        public string Runtime => "test";
        public Serilog.ILogger Logger => Serilog.Core.Logger.None;
    }
}
