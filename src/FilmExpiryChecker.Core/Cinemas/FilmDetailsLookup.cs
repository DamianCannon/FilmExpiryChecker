using System.Text.Json;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Cinemas;

/// <summary>
/// Looks films up on Letterboxd (by TMDB ID: name, page, average, IMDb ID) and JustWatch (IMDb rating), kept for 30
/// days by TMDB ID (#58). A limited number are looked up at a time, politely; the rest follow next time.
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
            if (film.TmdbId is not { } id) { result.Add(film); continue; }
            var key = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (kept.TryGetValue(key, out var k) && now - k.ReadAt < KeptFor)
            {
                result.Add(film with { Details = k.Details });
                continue;
            }
            if (lookedUp >= MaxPerRead) { result.Add(k is null ? film : film with { Details = k.Details }); continue; }

            lookedUp++;
            await Task.Delay(TimeSpan.FromMilliseconds(300), _time, ct);
            var page = await letterboxd.TryFetchFilmPageByTmdbAsync(id, ct);
            if (!page.Answered) { result.Add(k is null ? film : film with { Details = k.Details }); continue; }

            var imdb = page.ImdbId is { } imdbId ? await justWatch.ImdbRatingAsync(page.Name ?? film.Title, imdbId, ct) : null;
            var details = new FilmDetails(page.Name, page.Slug, page.Rating, page.Ratings, page.ImdbId, imdb?.Score, imdb?.Votes);
            kept[key] = new Kept(now, details);
            result.Add(film with { Details = details });
        }
        if (lookedUp > 0) SafeFile.WriteAllText(Path, JsonSerializer.Serialize(kept));
        return result;
    }

    private Dictionary<string, Kept> Load()
    {
        SafeFile.DiscardLeftover(Path);
        if (!File.Exists(Path)) return new();
        try { return JsonSerializer.Deserialize<Dictionary<string, Kept>>(File.ReadAllText(Path)) ?? new(); }
        catch (JsonException) { return new(); }
    }
}
