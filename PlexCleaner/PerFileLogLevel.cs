using Serilog.Core;
using Serilog.Events;

namespace PlexCleaner;

internal static class PerFileLogLevel
{
    private static readonly AsyncLocal<Session?> s_current = new();

    public static IDisposable BeginScope(LogEventLevel floor)
    {
        Session? previous = s_current.Value;
        s_current.Value = new Session { Effective = floor };
        return new Scope(previous);
    }

    public static void Elevate()
    {
        Session? session = s_current.Value;
        if (session is not null && !session.Elevated)
        {
            // Only lower the floor toward Information; if the configured level is already more verbose
            // (Debug or Verbose) it must not be raised, so elevation never hides sub-Information output
            if (session.Effective > LogEventLevel.Information)
            {
                session.Effective = LogEventLevel.Information;
            }
            session.Elevated = true;
        }
    }

    // Keeps the Information events the filter drops, so a step can log them after the warning they explain
    public static HeldEvents Hold() => new();

    internal sealed class Filter(LogEventLevel floor) : ILogEventFilter
    {
        private readonly string _overrideContext = typeof(Extensions.LogOverride).FullName!;

        public bool IsEnabled(LogEvent logEvent)
        {
            // LogOverride context bypasses the floor
            if (
                logEvent.Properties.TryGetValue(
                    Constants.SourceContextPropertyName,
                    out LogEventPropertyValue? source
                )
                && source is ScalarValue { Value: string context }
                && context == _overrideContext
            )
            {
                return true;
            }

            // No session default evaluation
            Session? session = s_current.Value;
            if (session is null)
            {
                return logEvent.Level >= floor;
            }

            // A warning or error at or above the configured floor reveals the file's context by
            // elevating to Information. The trigger is never below the floor, so a floor above Warning
            // (--loglevel Error/Fatal) does not leak lower-level warnings.
            LogEventLevel trigger = floor > LogEventLevel.Warning ? floor : LogEventLevel.Warning;
            if (logEvent.Level >= trigger)
            {
                Elevate();
                return true;
            }

            // Default evaluation
            if (logEvent.Level >= session.Effective)
            {
                return true;
            }
            if (logEvent.Level >= LogEventLevel.Information)
            {
                session.Held?.Add(logEvent);
            }
            return false;
        }
    }

    private sealed class Session
    {
        public LogEventLevel Effective { get; set; }
        public bool Elevated { get; set; }
        public List<LogEvent>? Held { get; set; }
    }

    internal sealed class HeldEvents : IDisposable
    {
        private readonly Session? _session = s_current.Value;

        internal HeldEvents() => _session?.Held = [];

        // The events pass the filter again, so they stay dropped unless the file is elevated
        public void Write()
        {
            List<LogEvent> held = _session?.Held ?? [];
            _session?.Held = null;
            held.ForEach(Log.Write);
        }

        public void Dispose() => Write();
    }

    private sealed class Scope(Session? previous) : IDisposable
    {
        public void Dispose() => s_current.Value = previous;
    }
}
