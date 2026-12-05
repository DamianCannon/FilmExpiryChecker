using System.Text.Json;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Web.Settings;

/// <summary>
/// The user's settings, as saved in the data folder, and a signal when they change, so the results on screen can
/// regroup at once when the services or the "leaving soon" threshold change. The parsed file is kept in memory and
/// read again only when it changes on disk (#83): the status bar asks several times a second during a refresh.
/// </summary>
public sealed class CurrentSettings(DataFolder data)
{
    private static readonly JsonSerializerOptions Copy = new();

    private sealed record Read((DateTime WrittenAt, long Length) Stamp, string Json, string? Problem);

    private readonly Lock _gate = new();
    private Read? _read;

    /// <summary>Raised (on the saving thread) after new settings are saved.</summary>
    public event Action? Changed;

    /// <summary>A fresh copy of the saved settings, safe to edit.</summary>
    public AppSettings Load() => JsonSerializer.Deserialize<AppSettings>(Current().Json, Copy)!;

    public bool UsernameSet => !string.IsNullOrWhiteSpace(Load().Letterboxd.Username);

    /// <summary>Why settings.json can't be read (so the defaults are in use), or null.</summary>
    public string? Problem => Current().Problem;

    /// <summary>The settings as last read, read again if the file has changed since (by the app or by hand).</summary>
    private Read Current()
    {
        var file = new FileInfo(data.SettingsFile);
        // The file's lock before our own, as Save takes them (#134), so the two can never wait on each other.
        lock (FileLocks.For(data.SettingsFile))
        lock (_gate)
        {
            var stamp = file.Exists ? (file.LastWriteTimeUtc, file.Length) : (DateTime.MinValue, -1L);
            if (_read is { } read && read.Stamp == stamp) return read;
            var settings = SettingsStore.Load(data.SettingsFile);
            return _read = new Read(stamp, JsonSerializer.Serialize(settings, Copy), SettingsStore.Problem(data.SettingsFile));
        }
    }

    /// <summary>
    /// Saves the settings and says what that means for the results. How the pages were left (<c>Display</c>) is kept as
    /// saved, read under the lock (#134): it changes only through <see cref="Remember"/>, so a filter changed on the
    /// phone while Settings is open isn't lost.
    /// </summary>
    public SettingsEffect Save(AppSettings settings)
    {
        SettingsEffect effect;
        lock (FileLocks.For(data.SettingsFile)) effect = SaveLocked(settings);
        Changed?.Invoke();   // after the lock is let go, so a page reacting to it never waits on it
        return effect;
    }

    private SettingsEffect SaveLocked(AppSettings settings)
    {
        var before = Load();
        var tidy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings, Copy), Copy)!;
        tidy.Letterboxd.Username = tidy.Letterboxd.Username.Trim();
        tidy.JustWatch.MyServices = tidy.JustWatch.MyServices.Distinct().ToList();
        tidy.Display = before.Display;
        // The time box may give seconds ("18:00:00"): kept as "18:00", as the default times are.
        tidy.Cinemas.WeekdaysFrom = FilmExpiryChecker.Cinemas.CinemaPlan.Tidy(tidy.Cinemas.WeekdaysFrom);
        tidy.Cinemas.WeekendsFrom = FilmExpiryChecker.Cinemas.CinemaPlan.Tidy(tidy.Cinemas.WeekendsFrom);

        Write(tidy);
       return SettingsChange.Effect(before, tidy);
    }

    /// <summary>
    /// Remembers how a page was left (#88), changing nothing else. Not announced as a change: nothing else depends on
    /// it, and a page shouldn't reload because its own order was saved.
    /// </summary>
    public void Remember(Action<DisplaySettings> change)
    {
        // Read and written under one lock, so a change from the phone and one from the desktop both count (#113).
        lock (FileLocks.For(data.SettingsFile))
        {
            var settings = Load();
            change(settings.Display);
            Write(settings);
        }
    }

    private void Write(AppSettings settings)
    {
        lock (_gate)
        {
            SettingsStore.Save(data.SettingsFile, settings);
            _read = null;   // read back as written, with its new stamp, next time
        }
    }
}
