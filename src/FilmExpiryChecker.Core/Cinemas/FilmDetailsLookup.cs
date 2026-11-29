using System.Text.Json;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Cinemas;

/// <summary>
/// Looks films up on Letterboxd (by TMDB ID: name, page, average, IMDb ID) and JustWatch (IMDb rating), kept for 30
/// days by TMDB ID, or by title and year for a film without one (#58, #86). A limited number are looked up at a time, politely; the rest follow next time.
/// </summary>
public sealed class FilmDetailsLookup(LetterboxdScraper letterboxd, JustWatchClient justWatch, DataFolder data, TimeProvider? time = null)
{
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);
    public const int MaxPerRead = 40;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private sealed record Kept(DateTimeOffset ReadAt, FilmDetails Details);

    private string Path => System.IO.Path.Combine(data.CacheFolder, "cinema-films.json");

    /// <summary>The films, each with its details when known (from the cache, or looked up now).</summary>
    public async Task<List<CinemaFilm>> AddDetailsAsync(IEnumerable<CinemaFilm> films, CancellationToken ct = default)
    {
        var kept = Load();
        var now = _time.GetUtcNow();
        var lookedUp = 0;
        var result = new List<CinemaFilm>();
        foreach (var film in films)
        {
            if (KeyOf(film) is not { } key) { result.Add(film); continue; }
            if (kept.TryGetValue(key, out var k) && now - k.ReadAt < KeptFor)
            {
                result.Add(With(film, k.Details));
                continue;
            }
            if (lookedUp >= MaxPerRead) { result.Add(k is null ? film : With(film, k.Details)); continue; }

            lookedUp++;
            await Task.Delay(TimeSpan.FromMilliseconds(300), _time, ct);
            var details = film.TmdbId is { } id ? await ByTmdbAsync(film, id, ct) : await ByTitleAsync(film, ct);
            if (details is null) { result.Add(k is null ? film : With(film, k.Details)); continue; }   // not answered: next time
            kept[key] = new Kept(now, details);
            result.Add(With(film, details));
        }
        if (lookedUp > 0) SafeFile.WriteAllText(Path, JsonSerializer.Serialize(kept));
        return result;
    }

    /// <summary>The cache key: its TMDB ID, or (for a film the cinema gave without one, #86) its title and year.</summary>
    private static string? KeyOf(CinemaFilm film) =>
        film.TmdbId is { } id ? id.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : film.Year is { } year ? $"title:{Titles.Normalise(film.Title)}|{year}"
        : null;

    /// <summary>Details with nothing found in them mean "looked, not found": kept, so it isn't searched for again, but not shown.</summary>
    private static CinemaFilm With(CinemaFilm film, FilmDetails details) =>
        details.Slug is null && details.ImdbId is null ? film : film with { Details = details };

    /// <summary>Letterboxd by TMDB ID (name, page, average, IMDb ID), then JustWatch for the IMDb rating (#58).</summary>
    private async Task<FilmDetails?> ByTmdbAsync(CinemaFilm film, int id, CancellationToken ct)
    {
        var page = await letterboxd.TryFetchFilmPageByTmdbAsync(id, ct);
        if (!page.Answered) return null;
        var imdb = page.ImdbId is { } imdbId ? await justWatch.ImdbRatingAsync(page.Name ?? film.Title, imdbId, ct) : null;
        return new FilmDetails(page.Name, page.Slug, page.Rating, page.Ratings, page.ImdbId, imdb?.Score, imdb?.Votes);
    }

    /// <summary>
    /// For a film with no TMDB ID (the Phoenix's own page gives none, #86): JustWatch by exact title and year for its
    /// IMDb ID and rating, then Letterboxd by that IMDb ID. No exact match, no details: a near one could be another film.
    /// </summary>
    private async Task<FilmDetails?> ByTitleAsync(CinemaFilm film, CancellationToken ct)
    {
        var match = await justWatch.FindExactAsync(film.Title, film.Year!.Value, ct);
        if (match?.ImdbId is not { } imdbId) return new FilmDetails(null, null, null, null, null, null, null);
        var page = await letterboxd.TryFetchFilmPageByImdbAsync(imdbId, ct);
        return new FilmDetails(page.Name, page.Slug, page.Rating, page.Ratings, imdbId, match.ImdbScore, match.ImdbVotes);
    }

    private Dictionary<string, Kept> Load()
    {
        SafeFile.DiscardLeftover(Path);
        if (!File.Exists(Path)) return new();
        try { return JsonSerializer.Deserialize<Dictionary<string, Kept>>(File.ReadAllText(Path)) ?? new(); }
        catch (JsonException) { return new(); }
    }
}
