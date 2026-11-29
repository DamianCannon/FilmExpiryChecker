using System.Text.Json;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;

namespace FilmExpiryChecker.Web.Cinemas;

/// <summary>
/// The In cinemas suggestions for the pages (#59): read when the page opens (if not read in the last hour), after each
/// daily refresh, and at once when the In cinemas settings or the films seen change (#77). Cheap to repeat: listings
/// are kept on disk for a day and film details for a month, so a re-read mostly redoes the sorting and the calendar.
/// </summary>
public sealed class CinemaService
{
    public static readonly TimeSpan FreshFor = TimeSpan.FromHours(1);

    private readonly Func<AppSettings, CancellationToken, Task<CinemaSuggestionsResult>> _read;
    private readonly CurrentSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<CinemaService> _log;

    private readonly Lock _gate = new();
    private bool _running;
    private bool _again;

    /// <summary>The In cinemas settings the latest read used, to tell whether a settings change matters.</summary>
    private string? _readWith;

    public CinemaService(Func<AppSettings, CancellationToken, Task<CinemaSuggestionsResult>> read, CurrentSettings settings,
        LatestResults latest, TimeProvider time, ILogger<CinemaService> log)
    {
        (_read, _settings, _time, _log) = (read, settings, time, log);
        // The streaming refresh is the daily one: cinemas follow it.
        latest.Changed += () => _ = ReadAsync(force: true);
        settings.Changed += () =>
        {
            if (_readWith is not null && _readWith != CinemaSettingsOf(settings.Load())) _ = ReadAsync(force: true);
        };
    }

    public CinemaSuggestionsResult? Latest { get; private set; }

    public DateTimeOffset? ReadAt { get; private set; }

    public bool Reading { get; private set; }

    /// <summary>Why the last read failed altogether (not one cinema: those are in <see cref="Latest"/>'s problems).</summary>
    public string? Failure { get; private set; }

    public event Action? Changed;

    /// <summary>The films seen have changed (an export was imported): sort again with them.</summary>
    public Task SeenFilmsChangedAsync() => ReadAsync(force: true);

    /// <summary>
    /// Reads, unless read within the last hour. If a read is under way, returns at once; a forced read asked for
    /// meanwhile then runs once that one ends, so a change made during a read isn't lost.
    /// </summary>
    public async Task ReadAsync(bool force = false, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!force && ReadAt is { } at && _time.GetUtcNow() - at < FreshFor) return;
            if (_running)
            {
                _again |= force;
                return;
            }
            _running = true;
        }
        try
        {
            while (true)
            {
                await ReadOnceAsync(ct);
                lock (_gate)
                {
                    if (!_again) break;
                    _again = false;
                }
            }
        }
        finally
        {
            lock (_gate) _running = false;
            Reading = false;
            Changed?.Invoke();
        }
    }

    private async Task ReadOnceAsync(CancellationToken ct)
    {
        Reading = true;
        Changed?.Invoke();
        try
        {
            var settings = _settings.Load();
            _readWith = CinemaSettingsOf(settings);
            Latest = await _read(settings, ct);
            ReadAt = _time.GetUtcNow();
            Failure = null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Couldn't read the cinemas' listings.");
            Failure = "The cinemas' listings couldn't be read. Try again later.";
        }
    }

    private static string CinemaSettingsOf(AppSettings settings) => JsonSerializer.Serialize(settings.Cinemas);
}
