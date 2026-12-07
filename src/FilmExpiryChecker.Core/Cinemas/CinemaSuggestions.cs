using FilmExpiryChecker.Config;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;
using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Cinemas;

/// <summary>The week's films at the cinemas nearby, sorted into what's worth seeing, with any cinema not read.</summary>
/// <param name="Busy">The family calendar's busy times over the same days; empty with no calendar, or one not read.</param>
public sealed record CinemaSuggestionsResult(WorthSeeingResult Films, IReadOnlyList<CinemaProblem> Problems, IReadOnlyList<BusyTime>? Busy = null)
{
    public IReadOnlyList<BusyTime> BusyOrNone => Busy ?? [];
}

/// <summary>
/// In cinemas, end to end (#58): read the cinemas, group the screenings into films, look up the ones that could be
/// suggested (older, identified films) on Letterboxd and JustWatch, and sort out the films already seen.
/// </summary>
public sealed class CinemaSuggestions(HttpClient http, DataFolder data, TimeProvider? time = null, ILoggerFactory? loggers = null,
    IEnumerable<ICinemaListings>? cinemas = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<CinemaSuggestionsResult> ReadAsync(AppSettings settings, CancellationToken ct = default)
    {
        var week = await new CinemaListings(cinemas ?? CinemaListings.Nearby(http), data, _time, loggers?.CreateLogger<CinemaListings>()).ReadAsync(ct);
        var seen = new SeenFilmStore(data, loggers?.CreateLogger<SeenFilmStore>()).Snapshot();
        var months = settings.Cinemas.CurrentReleaseMonths;

        // First without details: only the films that could be suggested are worth looking up.
        var films = WorthSeeing.Films(week.Screenings);
        // The watchlist as of the latest streaming refresh, whose films come first (#87).
        var watchlist = new WatchlistFilms(new RunStore(data).Latest()?.Films.Select(f => f.Film) ?? []);
        var first = WorthSeeing.Sort(films, seen.Has, months, seen.HasTmdb, watchlist);
        var candidates = first.Worth.Concat(first.WatchlistOrNone).Select(f => f with { WatchlistId = null }).ToHashSet();
        var justWatch = new JustWatchClient(http, settings.JustWatch.Region,
            new JustWatchCache(data.JustWatchCacheFile, settings.Cache.ExpiryDays, time: _time, region: settings.JustWatch.Region), time: _time);
        var lookup = new FilmDetailsLookup(new LetterboxdScraper(http, settings.Letterboxd.Username, time: _time), justWatch, data, _time,
            loggers?.CreateLogger<FilmDetailsLookup>());
        var detailed = await lookup.AddDetailsAsync(films.Where(candidates.Contains), ct);

        // Again with Letterboxd's own names, which the list of films seen uses.
        var all = detailed.Concat(films.Where(f => !candidates.Contains(f)));
        var (busy, calendarProblem) = await ReadCalendarAsync(settings.Cinemas.CalendarAddress, ct);
        return new CinemaSuggestionsResult(WorthSeeing.Sort(all, seen.Has, months, seen.HasTmdb, watchlist),
            calendarProblem is null ? week.Problems : [.. week.Problems, calendarProblem], busy);
    }

    /// <summary>
    /// The family calendar's busy times (#60). Its address is a secret: never logged, never in a message. A calendar
    /// that can't be read is said so, and showings already in it aren't left out.
    /// </summary>
    private async Task<(IReadOnlyList<BusyTime> Busy, CinemaProblem? Problem)> ReadCalendarAsync(string address, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(address)) return ([], null);
        var read = await new FamilyCalendar(http, _time, loggers?.CreateLogger<FamilyCalendar>()).ReadAsync(address, ct);
        return read.Problem is { } reason
            ? ([], new CinemaProblem("Calendar", $"Your calendar couldn't be read ({reason}), so showings already in it aren't left out. Check its address in Settings."))
            : (read.Busy, null);
    }
}
