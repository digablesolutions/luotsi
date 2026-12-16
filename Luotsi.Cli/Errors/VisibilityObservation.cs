namespace Luotsi.Cli.Errors;

// Preserve the public TimeoutException type while distinguishing a completed
// UI observation from a transport timeout or a run of unreadable hierarchies.
internal static class VisibilityObservation
{
    private static readonly object Key = new();

    public static TimeoutException TimedOut(string message, bool observed)
    {
        var timeout = new TimeoutException(message);
        if (observed) timeout.Data[Key] = true;
        return timeout;
    }

    public static bool IsWitnessedTimeout(Exception? exception) =>
        exception is TimeoutException && exception.Data[Key] is true;
}
