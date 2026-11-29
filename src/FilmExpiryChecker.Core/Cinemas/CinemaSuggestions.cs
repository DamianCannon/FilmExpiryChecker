using FilmExpiryChecker.Config;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;
using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Cinemas;

/// <summary>The week's films at the cinemas nearby, sorted into what's worth seeing, with any cinema not read.</summary>
public sealed record CinemaSuggestionsResult(WorthSeeingResult Films, IReadOnlyList<CinemaProblem> Problems);

/// <summary>
/// In cinemas, end to end (#58): read the five cinemas, group the screenings into films, look up the ones that could be
/// suggested (older, identified films) on Letterboxd and JustWatch, and sort out the films already seen.
/// </summary>
public sealed class CinemaSuggestions(HttpClient http, DataFolder data, TimeProvider? time = null, ILoggerFactory? loggers = null,
    IEnumerable<ICinemaListings>? cinemas = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<CinemaSuggestionsResult> ReadAsync(AppSettings settings, CancellationToken ct = default)
    {
        var week = await new CinemaListings(cinemas ?? CinemaListings.Nearby(http), data, _time, loggers?.CreateLogger<CinemaListings>()).ReadAsync(ct);
        var seen = new SeenFilmStore(data);
        var months = settings.Cinemas.CurrentReleaseMonths;

        // First without details: only the films that could be suggested are worth looking up.
        var films = WorthSeeing.Films(week.Screenings);
        var first = WorthSeeing.Sort(films, seen.HasSeen, months);
        var candidates = first.Worth.ToHashSet();
        var justWatch = new JustWatchClient(http, settings.JustWatch.Region,
            new JustWatchCache(data.JustWatchCacheFile, settings.Cache.ExpiryDays, time: _time, region: settings.JustWatch.Region), time: _time);
        var lookup = new FilmDetailsLookup(new LetterboxdScraper(http, settings.Letterboxd.Username, time: _time), justWatch, data, _time);
        var detailed = await lookup.AddDetailsAsync(films.Where(candidates.Contains), ct);

        // Again with Letterboxd's own names, which the list of films seen uses.
        var all = detailed.Concat(films.Where(f => !candidates.Contains(f)));
        return new CinemaSuggestionsResult(WorthSeeing.Sort(all, seen.HasSeen, months), week.Problems);
    }
}
