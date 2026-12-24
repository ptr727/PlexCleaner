using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using PlexCleaner;
using PlexCleanerTests;
using ptr727.Utilities;
using Serilog;
using Serilog.Debugging;
using Serilog.Events;
using Serilog.Sinks.SystemConsole.Themes;
using Xunit;
using ConfigFileJsonSchema = PlexCleaner.ConfigFileJsonSchema4;

[assembly: AssemblyFixture(typeof(PlexCleanerFixture))]

namespace PlexCleanerTests;

// Tests that mutate global static state (e.g. swap the Serilog Log.Logger) join this collection so
// they run sequentially and are not parallelized with the rest of the suite
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Maintainability",
    "CA1515:Consider making public types internal",
    Justification = "xUnit requires a public collection definition"
)]
[CollectionDefinition("Sequential", DisableParallelization = true)]
public sealed class SequentialCollectionDefinition;

// One instance for all tests in the assembly
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Maintainability",
    "CA1515:Consider making public types internal",
    Justification = "Public test classes take it as a constructor parameter"
)]
public sealed class PlexCleanerFixture : IDisposable
{
    internal static string GetSamplesAbsoluteDirectory() =>
        Path.Combine(GetRepoAbsoluteDirectory(), "Samples", "PlexCleaner");

    internal static string GetRepoAbsoluteDirectory()
    {
        const string repoDirectory = "../../../..";

        // Get absolute path
        Assembly entryAssembly = Assembly.GetEntryAssembly()!;
        Debug.Assert(entryAssembly != null);
        string assemblyDirectory = Path.GetDirectoryName(entryAssembly.Location)!;
        Debug.Assert(!string.IsNullOrEmpty(assemblyDirectory));
        return Path.GetFullPath(Path.Combine(assemblyDirectory, repoDirectory));
    }

    public PlexCleanerFixture()
    {
        // Create default commandline options and config
        Program.Options = new CommandLineOptions();
        Program.Config = new ConfigFileJsonSchema();
        Program.Config.SetDefaults();

        // Create default logger
        SelfLog.Enable(Console.Error);
        Log.Logger = new LoggerConfiguration()
            .Enrich.WithThreadId()
            .WriteTo.Console(
                theme: AnsiConsoleTheme.Code,
                restrictedToMinimumLevel: LogEventLevel.Debug,
                outputTemplate: "{Timestamp:HH:mm:ss} [{Level:u3}] <{ThreadId}> {Message}{NewLine}{Exception}",
                formatProvider: CultureInfo.InvariantCulture
            )
            .CreateLogger();
        _loggerFactory = LoggerFactory.CreateLoggerFactory(Log.Logger);
        LogOptions.LoggerFactory = _loggerFactory;

        // Get the Samples directory
        GetSamplesDirectory = GetSamplesAbsoluteDirectory();
    }

    private readonly Microsoft.Extensions.Logging.ILoggerFactory _loggerFactory;

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        Log.CloseAndFlush();
        _loggerFactory.Dispose();
    }

    /// <summary>
    /// Gets the path to a sample file in the read-only samples directory.
    /// Use this only when files will not be modified.
    /// </summary>
    public string GetSampleFilePath(string fileName) =>
        Path.GetFullPath(Path.Combine(GetSamplesDirectory, fileName));

    public string GetSamplesDirectory { get; }
}

// One instance per test and copy of samples in temp directory
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1063:Implement IDisposable Correctly",
    Justification = "Test fixture does not need the full IDisposable pattern"
)]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1031:Do not catch general exception types",
    Justification = "Test fixture cleanup must not throw"
)]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Maintainability",
    "CA1515:Consider making public types internal",
    Justification = "Public test classes derive from it"
)]
public class SamplesFixture : IDisposable
{
    public SamplesFixture()
    {
        GetSamplesDirectory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        CopySamples();
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try
        {
            if (Directory.Exists(GetSamplesDirectory))
            {
                Directory.Delete(GetSamplesDirectory, recursive: true);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(
                "Failed to delete temp samples directory {TempDirectory}: {Exception}",
                GetSamplesDirectory,
                ex
            );
        }
    }

    private void CopySamples()
    {
        string sourceSamplesDirectory = PlexCleanerFixture.GetSamplesAbsoluteDirectory();
        _ = Directory.CreateDirectory(GetSamplesDirectory);
        try
        {
            foreach (
                string sourceFilePath in Directory.EnumerateFiles(
                    sourceSamplesDirectory,
                    "*",
                    SearchOption.AllDirectories
                )
            )
            {
                string relativePath = Path.GetRelativePath(sourceSamplesDirectory, sourceFilePath);
                string destFilePath = Path.Combine(GetSamplesDirectory, relativePath);
                string destDirPath = Path.GetDirectoryName(destFilePath)!;

                if (!string.IsNullOrEmpty(destDirPath) && !Directory.Exists(destDirPath))
                {
                    _ = Directory.CreateDirectory(destDirPath);
                }

                File.Copy(sourceFilePath, destFilePath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            try
            {
                if (Directory.Exists(GetSamplesDirectory))
                {
                    Directory.Delete(GetSamplesDirectory, recursive: true);
                }
            }
            catch (Exception cleanupEx)
            {
                Log.Warning(
                    "Failed to cleanup temp directory during exception handling: {Exception}",
                    cleanupEx
                );
            }

            Log.Error("Failed to copy samples to temp directory: {Exception}", ex);
            throw;
        }
    }

    /// <summary>
    /// Gets the path to a sample file in the temp samples directory.
    /// </summary>
    public string GetSampleFilePath(string fileName) =>
        Path.GetFullPath(Path.Combine(GetSamplesDirectory, fileName));

    public string GetSamplesDirectory { get; }
}
