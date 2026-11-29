using FilmExpiryChecker.Web.Refresh;

namespace FilmExpiryChecker.Tests;

/// <summary>
/// Waiting for the app without sleeping (#85): each wait completes on the event that makes it true, and gives up
/// with a clear message if that never comes. A slow machine only makes these slower, never wrong.
/// </summary>
internal static class Awaits
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    /// <summary>Completes once <paramref name="condition"/> holds: checked now and at every change of the refresh's state.</summary>
    public static async Task Until(IRefreshStatus refresh, Func<bool> condition, string what)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(RefreshState _)
        {
            if (condition()) done.TrySetResult();
        }
        refresh.Changed += OnChanged;
        try
        {
            if (condition()) done.TrySetResult();
            await done.Task.WaitAsync(Patience);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"Timed out waiting for {what}.");
        }
        finally
        {
            refresh.Changed -= OnChanged;
        }
    }

    /// <summary>Completes once no refresh is running.</summary>
    public static Task Finished(IRefreshStatus refresh) =>
        Until(refresh, () => refresh.State is not RefreshState.Running, "the refresh to finish");

    /// <summary>Completes when <paramref name="signal"/> does, or fails saying what didn't happen.</summary>
    public static async Task For(Task signal, string what)
    {
        try
        {
            await signal.WaitAsync(Patience);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"Timed out waiting for {what}.");
        }
    }
}
