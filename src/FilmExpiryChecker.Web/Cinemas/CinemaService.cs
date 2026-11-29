using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;

namespace FilmExpiryChecker.Web.Cinemas;

/// <summary>
/// The In cinemas suggestions for the pages (#59): read when the page opens (if not read in the last hour) and after
/// each daily refresh. Cheap to repeat: listings and film details are kept on disk.
/// </summary>
public sealed class CinemaService
{
    public static readonly TimeSpan FreshFor = TimeSpan.FromHours(1);

    private readonly Func<AppSettings, CancellationToken, Task<CinemaSuggestionsResult>> _read;
    private readonly CurrentSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<CinemaService> _log;
    private readonly SemaphoreSlim _one = new(1, 1);

    public CinemaService(Func<AppSettings, CancellationToken, Task<CinemaSuggestionsResult>> read, CurrentSettings settings,
        LatestResults latest, TimeProvider time, ILogger<CinemaService> log)
    {
        (_read, _settings, _time, _log) = (read, settings, time, log);
        // The streaming refresh is the daily one: cinemas follow it.
        latest.Changed += () => _ = ReadAsync(force: true);
    }

    public CinemaSuggestionsResult? Latest { get; private set; }

    public DateTimeOffset? ReadAt { get; private set; }

    public bool Reading { get; private set; }

    /// <summary>Why the last read failed altogether (not one cinema: those are in <see cref="Latest"/>'s problems).</summary>
    public string? Failure { get; private set; }

    public event Action? Changed;

    /// <summary>Reads, unless read within the last hour (or one is under way). Returns when done.</summary>
    public async Task ReadAsync(bool force = false, CancellationToken ct = default)
    {
        if (!force && ReadAt is { } at && _time.GetUtcNow() - at < FreshFor) return;
        if (!await _one.WaitAsync(0, ct)) return;
        try
        {
            Reading = true;
            Changed?.Invoke();
            Latest = await _read(_settings.Load(), ct);
            ReadAt = _time.GetUtcNow();
            Failure = null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Couldn't read the cinemas' listings.");
            Failure = "The cinemas' listings couldn't be read. Try again later.";
        }
        finally
        {
            Reading = false;
            _one.Release();
            Changed?.Invoke();
        }
    }
}
