using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Discover;

/// <summary>
/// Which catalogue films the owner has seen (#111), so Discover never suggests them and never reads a rating for one.
/// <list type="bullet">
/// <item>A film is seen when its TMDb ID is a seen film's.</item>
/// <item>Otherwise its title must match a seen film's, on letters and digits only (so case, accents, dashes, spaces of
/// any kind and "K-Pop"/"KPop" don't matter), unless both have TMDb IDs and they differ. The export gives no TMDb ID;
/// the RSS feed does.</item>
/// <item>The year must be the same, or one out: Letterboxd and JustWatch often differ by a year ("V for Vendetta",
/// 2005 or 2006). One out counts only if no catalogue film has the seen film's own title and year, so having seen
/// "Prey (2022)" doesn't hide "Prey (2021)".</item>
/// </list>
/// </summary>
public sealed class SeenCheck
{
    private readonly HashSet<string> _tmdb;
    private readonly Dictionary<string, List<int?>> _byTitle;
    private readonly HashSet<string> _inCatalogue;

    /// <param name="catalogue">The catalogue the films come from, for the one-year-out rule; none means no film
    /// stands in the way.</param>
    public SeenCheck(IEnumerable<SeenFilm> seen, IEnumerable<CatalogueFilm>? catalogue = null)
    {
        var films = seen.ToList();
        _tmdb = films.Where(f => f.TmdbId is not null).Select(f => f.TmdbId!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
        _byTitle = films.GroupBy(f => Key(f.Title, f.Year)).ToDictionary(g => g.Key, g => g.Select(f => f.TmdbId).ToList());
        _inCatalogue = (catalogue ?? []).Where(f => f.Year is not null).Select(f => Key(f.Title, f.Year)).ToHashSet();
    }

    public bool HasSeen(CatalogueFilm film)
    {
        if (!string.IsNullOrEmpty(film.TmdbId) && _tmdb.Contains(film.TmdbId)) return true;
        if (film.Year is not { } year) return false;
        if (Matches(film, Key(film.Title, year))) return true;
        return new[] { year - 1, year + 1 }.Select(y => Key(film.Title, y)).Any(key => !_inCatalogue.Contains(key) && Matches(film, key));
    }

    /// <summary>A seen film has this title and year, and no TMDb ID says it's another film.</summary>
    private bool Matches(CatalogueFilm film, string key) =>
        _byTitle.TryGetValue(key, out var tmdbIds) && (string.IsNullOrEmpty(film.TmdbId) || tmdbIds.Any(id => id is null));

    private static string Key(string title, int? year) =>
        $"{new string(Titles.ForSearch(title).Where(char.IsLetterOrDigit).ToArray())}|{year}";
}

/// <summary>The catalogue films the owner hasn't seen, as they stand now: what Discover shows and rates (#111).</summary>
public static class StillToSee
{
    public static List<CatalogueFilm> From(Catalogue catalogue, IEnumerable<SeenFilm> seen)
    {
        var check = new SeenCheck(seen, catalogue.Films);
        return catalogue.Films.Where(f => !check.HasSeen(f)).ToList();
    }

    /// <summary>From the saved catalogue and seen films, each read now, so a film seen since the catalogue was fetched
    /// is left out at once.</summary>
    public static List<CatalogueFilm> In(DataFolder data) => From(new CatalogueStore(data).Load(), new SeenFilmStore(data).Films);
}
