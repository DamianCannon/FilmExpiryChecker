using FilmExpiryChecker.Storage;
using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Discover;

/// <summary>A film skipped on Discover (#112), named, so the Skipped list can show it even once it has left the services.</summary>
public sealed record SkippedFilm(string Id, string Title, int? Year, DateTimeOffset SkippedAt);

/// <summary>The films skipped on Discover, kept in the data folder: the owner's choices, not a cache.</summary>
public sealed class SkippedFilmStore(DataFolder data, ILogger? log = null)
{
    public List<SkippedFilm> All() =>
        JsonFile.Load(data.SkippedFilmsFile, () => new List<SkippedFilm>(), log);

    public IReadOnlySet<string> Ids() => All().Select(f => f.Id).ToHashSet();

    /// <summary>Hides the film for good.</summary>
    public void Skip(CatalogueFilm film, DateTimeOffset now)
    {
        var all = All();
        if (all.Any(f => f.Id == film.Id)) return;
        all.Add(new SkippedFilm(film.Id, film.Title, film.Year, now));
        JsonFile.Save(data.SkippedFilmsFile, all);
    }

    /// <summary>Brings a skipped film back.</summary>
    public void BringBack(string id)
    {
        var all = All();
        if (all.RemoveAll(f => f.Id == id) > 0) JsonFile.Save(data.SkippedFilmsFile, all);
    }
}
