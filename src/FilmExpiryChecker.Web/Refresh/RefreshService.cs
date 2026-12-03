using FilmExpiryChecker.Running;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Web.Refresh;

/// <summary>
/// Owns the one refresh: runs a check in the background, off the pages, so they stay usable; reports its progress
/// as it goes; never runs two at once. Shutting the app down cancels a refresh under way, which keeps the films
/// already checked (the run saves its cache when cancelled) and waits for it to stop.
/// </summary>
public sealed class RefreshService : BackgroundService, IRefreshStatus
{
    private readonly HttpClient _http;
    private readonly DataFolder _data;
    private readonly LatestResults _latest;
    private readonly ILoggerFactory _loggers;
    private readonly TimeProvider _time;
    private readonly ILogger<RefreshService> _log;
    private readonly SemaphoreSlim _requested = new(0);
    private int _busy;
    private int _again;
    private RefreshState _state;

    public RefreshService(
        HttpClient http, DataFolder data, LatestResults latest, ILoggerFactory loggers, TimeProvider time)
    {
        _http = http;
        _data = data;
        _latest = latest;
        _loggers = loggers;
        _time = time;
        _log = loggers.CreateLogger<RefreshService>();
        _state = new RefreshState.Idle(null);
    }

    /// <summary>What the refresh is doing now.</summary>
    public RefreshState State => Volatile.Read(ref _state);

    /// <summary>Raised (on a background thread) each time the state changes, including every bit of progress.</summary>
    public event Action<RefreshState>? Changed;

    /// <summary>
    /// Starts a refresh unless one is already running. Returns whether it started one. Asked with
    /// <paramref name="afterCurrent"/> while one runs, another follows it (only one ever waits).
    /// </summary>
    public bool RequestRefresh(bool afterCurrent = false)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            if (afterCurrent) Volatile.Write(ref _again, 1);
            // Noted for a batch, which is only extra: a refresh asked for while one runs follows it, whoever asked.
            Volatile.Write(ref _askedWhileBusy, 1);
            return false;
        }
        Volatile.Write(ref _askedWhileBusy, 0);

        Interlocked.Increment(ref _runsStarted);
        SetState(new RefreshState.Running(RunStep.ReadingWatchlist, 0, null, _time.GetUtcNow(), State.LastSuccess));
        _requested.Release();
        return true;
    }

    private int _runsStarted;

    /// <summary>1 from a batch being asked for until it has finished: what the one running is.</summary>
    private int _batch;

    /// <summary>1 once a refresh was asked for while busy: a batch then hands over to one.</summary>
    private int _askedWhileBusy;

    public bool RequestDiscoverBatch()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false;
        Volatile.Write(ref _askedWhileBusy, 0);
        Volatile.Write(ref _batch, 1);
        _requested.Release();
        return true;
    }

    /// <summary>How many refreshes have started since the app did: so a spec can tell that no more started (#85).</summary>
    public int RunsStarted => Volatile.Read(ref _runsStarted);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        SetState(new RefreshState.Idle(_latest.Run?.RanAt));
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        try
        {
            while (true)
            {
                await _requested.WaitAsync(stopping);
                if (Volatile.Read(ref _batch) == 1) await BatchOnceAsync(stopping);
                else await RefreshOnceAsync(stopping);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    private async Task RefreshOnceAsync(CancellationToken stopping)
    {
        var lastSuccess = State.LastSuccess;
        var startedAt = State is RefreshState.Running r ? r.StartedAt : _time.GetUtcNow();
        RefreshState outcome;
        try
        {
            var settings = SettingsStore.Load(_data.SettingsFile);
            if (string.IsNullOrWhiteSpace(settings.Letterboxd.Username))
            {
                outcome = Failed("No Letterboxd username is set yet. Add yours in Settings.", lastSuccess, fixInSettings: true);
            }
            else
            {
                var progress = new Relay<RunProgress>(p =>
                    SetState(new RefreshState.Running(p.Step, p.Done, p.Total, startedAt, lastSuccess)));
                var result = await new CheckRunner(_http, _data, _loggers, _time).RunAsync(settings, progress, stopping);

                if (result.Outcome == RunOutcome.EmptyWatchlist)
                {
                    outcome = Failed(
                        $"Letterboxd shows no films on {settings.Letterboxd.Username}'s watchlist. " +
                        "Check the username in Settings, and that the watchlist is public.", lastSuccess, fixInSettings: true);
                }
                else
                {
                    _latest.Replace(result.Run!);
                    outcome = new RefreshState.Idle(result.Run!.RanAt);
                    _log.LogInformation("Refresh finished: {Films} films, saved as {Id}.", result.Films.Count, result.Run.Id);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            _log.LogInformation("Refresh stopped because the app is closing; the films checked so far are kept.");
            outcome = new RefreshState.Idle(lastSuccess);
        }
        catch (RunFailedException failed)
        {
            _log.LogWarning(failed.InnerException, "Refresh failed: {Reason}", failed.Message);
            outcome = Failed(failed.Message, lastSuccess);
        }
        catch (Exception unexpected)
        {
            _log.LogError(unexpected, "Refresh failed unexpectedly.");
            outcome = Failed("Something went wrong while refreshing. The details are in the log.", lastSuccess);
        }

        SetState(outcome);
        Volatile.Write(ref _busy, 0);

        // One asked for while this ran (settings changed under it) starts now. Checked after clearing _busy, so a
        // request arriving at any moment is either seen here or starts a refresh itself: never lost, never two.
        if (Interlocked.Exchange(ref _again, 0) == 1 && !stopping.IsCancellationRequested)
            RequestRefresh();
    }

    /// <summary>
    /// One batch of Discover's ratings (#110). Its progress shows as running, then the state it had before comes
    /// back: a batch isn't a refresh, so it changes neither when the last one succeeded nor whether it failed.
    /// </summary>
    private async Task BatchOnceAsync(CancellationToken stopping)
    {
        var before = State;
        var shown = false;
        var startedAt = _time.GetUtcNow();
        try
        {
            var progress = new Relay<RunProgress>(p =>
            {
                shown = true;
                SetState(new RefreshState.Running(p.Step, p.Done, p.Total, startedAt, before.LastSuccess));
            });
            await new CheckRunner(_http, _data, _loggers, _time)
                .ReadDiscoverRatingsAsync(SettingsStore.Load(_data.SettingsFile), progress, stopping);
        }
        catch (Exception unexpected)
        {
            _log.LogError(unexpected, "Discover's ratings failed unexpectedly.");
        }

        if (shown) SetState(before);
        Volatile.Write(ref _batch, 0);
        Volatile.Write(ref _busy, 0);
        // Both cleared (no short cut): a refresh asked for at any moment of the batch follows it, never lost.
        var asked = (Interlocked.Exchange(ref _again, 0) | Interlocked.Exchange(ref _askedWhileBusy, 0)) == 1;
        if (asked && !stopping.IsCancellationRequested)
            RequestRefresh();
    }

    private RefreshState.Failed Failed(string reason, DateTimeOffset? lastSuccess, bool fixInSettings = false) =>
        new(reason, _time.GetUtcNow(), lastSuccess, fixInSettings);

    private void SetState(RefreshState state)
    {
        Volatile.Write(ref _state, state);
        Changed?.Invoke(state);
    }

    public override void Dispose()
    {
        _requested.Dispose();
        base.Dispose();
    }

    /// <summary>Passes progress on synchronously, so it arrives in order.</summary>
}
