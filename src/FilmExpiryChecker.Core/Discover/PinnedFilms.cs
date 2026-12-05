using FilmExpiryChecker.Storage;
using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Discover;

/// <summary>A film pinned to the top of Discover (#122), named so the file reads on its own.</summary>
public sealed record PinnedFilm(string Id, string Title, int? Year, DateTimeOffset PinnedAt);

/// <summary>The films pinned on Discover, kept in the data folder: the owner's choices, not a cache.</summary>
public sealed class PinnedFilmStore(DataFolder data, ILogger? log = null)
{
    public List<PinnedFilm> All() =>
        JsonFile.Load(data.PinnedFilmsFile, () => new List<PinnedFilm>(), log);

    public IReadOnlySet<string> Ids() => All().Select(f => f.Id).ToHashSet();

    public void Pin(CatalogueFilm film, DateTimeOffset now) =>
        JsonFile.Change(data.PinnedFilmsFile, () => new List<PinnedFilm>(), all =>
        {
            if (all.Any(f => f.Id == film.Id)) return false;
            all.Add(new PinnedFilm(film.Id, film.Title, film.Year, now));
            return true;
        }, log);

    public void Unpin(string id) =>
        JsonFile.Change(data.PinnedFilmsFile, () => new List<PinnedFilm>(), all => all.RemoveAll(f => f.Id == id) > 0, log);
}
