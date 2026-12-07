using System.Globalization;
using FilmExpiryChecker.Config;

namespace FilmExpiryChecker.Cinemas;

/// <summary>How In cinemas orders its films (#59).</summary>
public enum CinemaOrder
{
    /// <summary>Best rated first: Letterboxd's average, then IMDb's.</summary>
    Rating,

    /// <summary>The soonest showing that suits first, then by title: the usual order (as on Results).</summary>
    Soonest,
}

/// <summary>A showing that suits, and the calendar event it already is, if it's in the family calendar (#60, #147).</summary>
public sealed record PlannedShowing(Screening Screening, BusyTime? Clash = null);

/// <summary>One film worth seeing, with the showings that suit, by day.</summary>
public sealed record PlannedFilm(CinemaFilm Film, IReadOnlyList<(DateOnly Day, IReadOnlyList<PlannedShowing> Showings)> Days)
{
    /// <summary>The first showing without a clash (or the first, if all clash).</summary>
    public Screening First => Days.SelectMany(d => d.Showings).Select(s => s.Clash is null ? s.Screening : null).FirstOrDefault(s => s is not null)
                              ?? Days[0].Showings[0].Screening;
}

/// <summary>What In cinemas shows: the films worth seeing that have a showing at a time that suits. Pure (#59).</summary>
public static class CinemaPlan
{
    /// <summary>Whether a showing starts at a time that suits: on a weekday from one time, at a weekend from another.</summary>
    public static bool Suits(Screening showing, CinemaSettings settings)
    {
        var local = showing.Start;   // already the cinema's local time
        var weekend = local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var from = Parse(weekend ? settings.WeekendsFrom : settings.WeekdaysFrom);
        return TimeOnly.FromTimeSpan(local.TimeOfDay) >= from;
    }

    /// <param name="busy">The family calendar's busy times: a showing already in it is left out, or greyed (#60, #147).</param>
    public static IReadOnlyList<PlannedFilm> For(IEnumerable<CinemaFilm> worth, CinemaSettings settings, CinemaOrder order,
        IReadOnlyList<BusyTime>? busy = null)
    {
        var planned = worth
            .Select(film => new PlannedFilm(film, film.Screenings.Where(s => Suits(s, settings))
                .Select(s => new PlannedShowing(s, busy is null ? null : BusyTimes.BookingOf(s, busy, film.Title, film.Details?.LetterboxdName)))
                .Where(s => s.Clash is null || settings.Clashes == ClashDisplay.Grey)
                .OrderBy(s => s.Screening.Start)
                .GroupBy(s => DateOnly.FromDateTime(s.Screening.Start.DateTime))
                .Select(g => (g.Key, (IReadOnlyList<PlannedShowing>)g.ToList()))
                .ToList()))
            .Where(p => p.Days.Count > 0);
        return (order == CinemaOrder.Soonest
                ? planned.OrderBy(p => p.First.Start).ThenBy(p => p.Film.Title, StringComparer.OrdinalIgnoreCase)
                : planned.OrderByDescending(p => p.Film.Details?.LetterboxdRating ?? -1)
                         .ThenByDescending(p => p.Film.Details?.ImdbScore ?? -1)
                         .ThenBy(p => p.First.Start))
            .ToList();
    }

    /// <summary>
    /// "19:00" → 19:00; anything unreadable counts as any time, never as never. Seconds are allowed: the app window's
    /// time box gives "19:00:00", and that once made every time count as any time.
    /// </summary>
    public static TimeOnly Parse(string time) =>
        TimeOnly.TryParseExact(time?.Trim(), ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : TimeOnly.MinValue;

    /// <summary>"19:00:00" → "19:00": a time as it's saved and shown; one that can't be read is "00:00", any time.</summary>
    public static string Tidy(string time) => Parse(time).ToString("HH:mm", CultureInfo.InvariantCulture);
}
