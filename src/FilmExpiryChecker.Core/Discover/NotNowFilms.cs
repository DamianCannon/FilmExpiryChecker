using FilmExpiryChecker.Storage;
using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Discover;

/// <summary>A film put off on Discover with Not Now (#121), named, so the "Not now" list can show it.</summary>
public sealed record NotNowFilm(string Id, string Title, int? Year, DateTimeOffset PutOffAt)
{
    /// <summary>How long Not Now hides a film.</summary>
    public static readonly TimeSpan For = TimeSpan.FromDays(7);

    /// <summary>When it comes back by itself.</summary>
    public DateTimeOffset Until => PutOffAt + For;

    public bool IsHidden(DateTimeOffset now) => now < Until;
}

/// <summary>The films put off with Not Now, kept in the data folder: the owner's choices, not a cache.</summary>
public sealed class NotNowFilmStore(DataFolder data, ILogger? log = null)
{
    public List<NotNowFilm> All() =>
        JsonFile.Load(data.NotNowFilmsFile, () => new List<NotNowFilm>(), log);

    /// <summary>Those still hidden now, soonest back first.</summary>
    public List<NotNowFilm> Active(DateTimeOffset now) =>
        All().Where(f => f.IsHidden(now)).OrderBy(f => f.Until).ToList();

    /// <summary>Hides the film for <see cref="NotNowFilm.For"/>, from now. Those already back are dropped from the file.</summary>
    public void PutOff(CatalogueFilm film, DateTimeOffset now) =>
        JsonFile.Change(data.NotNowFilmsFile, () => new List<NotNowFilm>(), all =>
        {
            all.RemoveAll(f => f.Id == film.Id || !f.IsHidden(now));
            all.Add(new NotNowFilm(film.Id, film.Title, film.Year, now));
            return true;
        }, log);

    /// <summary>Brings a film put off back at once.</summary>
    public void BringBack(string id) =>
        JsonFile.Change(data.NotNowFilmsFile, () => new List<NotNowFilm>(), all => all.RemoveAll(f => f.Id == id) > 0, log);
}
