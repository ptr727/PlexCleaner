namespace PlexCleaner;

internal static class Extensions
{
    extension(ILogger logger)
    {
        public bool LogAndPropagate(
            Exception exception,
            [System.Runtime.CompilerServices.CallerMemberName] string function = "unknown"
        )
        {
            logger.Error(exception, "{Function}", function);
            return false;
        }

        public bool LogAndHandle(
            Exception exception,
            [System.Runtime.CompilerServices.CallerMemberName] string function = "unknown"
        )
        {
            logger.Error(exception, "{Function}", function);
            return true;
        }

        // A stopped tool run already logs that it was cancelled, so its caller logs no failure
        public void LogErrorUnlessStopped(
            string messageTemplate,
            string fileName,
            CancellationToken stopToken
        )
        {
            if (!stopToken.IsCancellationRequested)
            {
                logger.Error(messageTemplate, fileName);
            }
        }

        public ILogger LogOverrideContext() => logger.ForContext<LogOverride>();
    }

    internal class LogOverride;
}
