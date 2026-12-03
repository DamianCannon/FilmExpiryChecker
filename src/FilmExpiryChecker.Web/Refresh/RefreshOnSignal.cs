namespace FilmExpiryChecker.Web.Refresh;

/// <summary>
/// "Refresh now" from the launcher's notification-area menu (#114). The launcher names a Windows event when it starts
/// the app (<c>--RefreshEvent &lt;name&gt;</c>) and sets it from the menu; this waits on it and asks for a refresh.
/// A named event, not a web address: nothing a web page could reach, and nothing for the phone view (#113) to block.
/// Without the setting (the app started some other way) it does nothing.
/// </summary>
public sealed class RefreshOnSignal(IConfiguration configuration, IRefreshStatus refresh, ILogger<RefreshOnSignal> log) : BackgroundService
{
    public const string Setting = "RefreshEvent";

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var name = configuration[Setting];
        if (string.IsNullOrWhiteSpace(name) || !OperatingSystem.IsWindows()) return Task.CompletedTask;

        // A thread of its own, as a wait on a Windows event blocks.
        return Task.Factory.StartNew(() =>
        {
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name);
            while (WaitHandle.WaitAny([signal, stoppingToken.WaitHandle]) == 0)
            {
                var started = refresh.RequestRefresh();
                log.LogInformation(started ? "Refresh asked for from the notification area: started." : "Refresh asked for from the notification area: one is already running.");
            }
        }, stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
}
