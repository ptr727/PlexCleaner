using System.Globalization;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace PlexCleanerTests;

internal static class LogCapture
{
    private sealed class CapturingSink(Action<LogEvent>? onEvent = null) : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent)
        {
            Events.Add(logEvent);
            onEvent?.Invoke(logEvent);
        }
    }

    // Swaps the global Log.Logger, so every caller joins the Sequential collection
    public static IReadOnlyList<LogEvent> Capture(Action action, Action<LogEvent>? onEvent = null)
    {
        CapturingSink sink = new(onEvent);
        using LoggerSwap swap = new(sink);
        action();
        return sink.Events;
    }

    public static async Task<IReadOnlyList<LogEvent>> CaptureAsync(
        Func<Task> action,
        Action<LogEvent>? onEvent = null,
        ILogEventFilter? filter = null
    )
    {
        CapturingSink sink = new(onEvent);
        using LoggerSwap swap = new(sink, filter);
        await action();
        return sink.Events;
    }

    private sealed class LoggerSwap : IDisposable
    {
        private readonly ILogger _original = Log.Logger;
        private readonly Logger _capture;

        public LoggerSwap(ILogEventSink sink, ILogEventFilter? filter = null)
        {
            LoggerConfiguration configuration = new LoggerConfiguration()
                .MinimumLevel.Verbose()
                .WriteTo.Sink(sink);
            if (filter != null)
            {
                _ = configuration.Filter.With(filter);
            }
            _capture = configuration.CreateLogger();
            Log.Logger = _capture;
        }

        public void Dispose()
        {
            Log.Logger = _original;
            _capture.Dispose();
        }
    }

    public static List<string> Messages(IReadOnlyList<LogEvent> events, LogEventLevel level) =>
        [
            .. events
                .Where(e => e.Level == level)
                .Select(e => e.RenderMessage(CultureInfo.InvariantCulture)),
        ];
}
