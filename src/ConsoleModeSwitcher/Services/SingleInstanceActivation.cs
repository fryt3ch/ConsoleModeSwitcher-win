namespace ConsoleModeSwitcher.Services;

internal static class SingleInstanceActivation
{
    public const string EventName = @"Local\ConsoleModeSwitcher.ActivateSettings";

    public static bool TrySignal()
    {
        if (!EventWaitHandle.TryOpenExisting(EventName, out var handle))
        {
            return false;
        }

        try
        {
            return handle.Set();
        }
        finally
        {
            handle.Dispose();
        }
    }
}
