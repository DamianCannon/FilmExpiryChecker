using System.Globalization;
using FilmExpiryChecker.Config;

namespace FilmExpiryChecker.Cinemas;

/// <summary>How In cinemas orders its films (#59).</summary>
public enum CinemaOrder
{
    /// <summary>Best rated first: Letterboxd's average, then IMDb's.</summary>
    Rating,

    /// <summary>The soonest showing that suits first.</summary>
    Soonest,
}

/// <summary>One film worth seeing, with the showings that suit, by day.</summary>
public sealed record PlannedFilm(CinemaFilm Film, IReadOnlyList<(DateOnly Day, IReadOnlyList<Screening> Showings)> Days)
{
    public Screening First => Days[0].Showings[0];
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

    public static IReadOnlyList<PlannedFilm> For(IEnumerable<CinemaFilm> worth, CinemaSettings settings, CinemaOrder order)
    {
        var planned = worth
            .Select(film => new PlannedFilm(film, film.Screenings.Where(s => Suits(s, settings))
                .OrderBy(s => s.Start)
                .GroupBy(s => DateOnly.FromDateTime(s.Start.DateTime))
                .Select(g => (g.Key, (IReadOnlyList<Screening>)g.ToList()))
                .ToList()))
            .Where(p => p.Days.Count > 0);
        return (order == CinemaOrder.Soonest
                ? planned.OrderBy(p => p.First.Start)
                : planned.OrderByDescending(p => p.Film.Details?.LetterboxdRating ?? -1)
                         .ThenByDescending(p => p.Film.Details?.ImdbScore ?? -1)
                         .ThenBy(p => p.First.Start))
            .ToList();
    }

    /// <summary>"19:00" → 19:00; anything unreadable counts as any time, never as never.</summary>
    private static TimeOnly Parse(string time) =>
        TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : TimeOnly.MinValue;
}
