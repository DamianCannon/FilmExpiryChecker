namespace FilmExpiryChecker.Cinemas;

/// <summary>One film showing nearby, with its screenings, and what's known of it.</summary>
/// <param name="Details">Its Letterboxd page and ratings, once looked up (null until then, or if it couldn't be).</param>
public sealed record CinemaFilm(string Title, int? Year, DateOnly? Released, int? TmdbId, IReadOnlyList<Screening> Screenings,
    FilmDetails? Details = null)
{
    public string Kind => Screenings[0].Kind;
}

/// <summary>What Letterboxd and JustWatch say about a film (#58).</summary>
public sealed record FilmDetails(string? LetterboxdName, string? Slug, double? LetterboxdRating, int? LetterboxdRatings,
    string? ImdbId, double? ImdbScore, int? ImdbVotes);

/// <summary>The films showing nearby, sorted by whether they're worth suggesting (#58).</summary>
/// <param name="Worth">Unseen, and not a current release: the suggestions.</param>
/// <param name="Unidentified">Films whose release isn't known: listed apart, not dropped.</param>
public sealed record WorthSeeingResult(
    IReadOnlyList<CinemaFilm> Worth,
    IReadOnlyList<CinemaFilm> Seen,
    IReadOnlyList<CinemaFilm> Current,
    IReadOnlyList<CinemaFilm> Stage,
    IReadOnlyList<CinemaFilm> Unidentified);

/// <summary>
/// Which films showing nearby are worth suggesting (#58): not seen (every film seen is logged on Letterboxd), and not a
/// current release (released fewer than N months before it's shown). Pure, so every rule can be specified.
/// </summary>
public static class WorthSeeing
{
    /// <summary>The screenings as films: by TMDB ID when known, otherwise by title and year.</summary>
    public static List<CinemaFilm> Films(IEnumerable<Screening> screenings) =>
        screenings
            .GroupBy(s => s.TmdbId is { } id ? $"tmdb:{id}" : $"{Titles.Normalise(s.Title)}|{s.Year}")
            .Select(g =>
            {
                var first = g.First();
                return new CinemaFilm(first.Title, first.Year, first.Released, first.TmdbId, g.OrderBy(s => s.Start).ToList());
            })
            .ToList();

    /// <param name="hasSeen">Whether the owner has seen a film, by title and year.</param>
    /// <param name="hasSeenTmdb">Whether the owner has seen the film with this TMDB ID, where that's known (#77).</param>
    public static WorthSeeingResult Sort(IEnumerable<CinemaFilm> films, Func<string, int?, bool> hasSeen, int currentReleaseMonths,
        Func<int, bool>? hasSeenTmdb = null)
    {
        List<CinemaFilm> worth = [], seen = [], current = [], stage = [], unidentified = [];
        foreach (var film in films)
        {
            if (film.Kind == "Stage") stage.Add(film);
            else if (film.TmdbId is { } id && hasSeenTmdb?.Invoke(id) == true) seen.Add(film);
            else if (film.Year is null) unidentified.Add(film);
            else if (Seen(film, hasSeen)) seen.Add(film);
            else if (IsCurrent(film, currentReleaseMonths)) current.Add(film);
            else worth.Add(film);
        }
        return new WorthSeeingResult(worth, seen, current, stage, unidentified);
    }

    /// <summary>Seen under the title the cinema gave, or under Letterboxd's own name for it (which the export uses).</summary>
    private static bool Seen(CinemaFilm film, Func<string, int?, bool> hasSeen) =>
        hasSeen(film.Title, film.Year) || (film.Details?.LetterboxdName is { } name && hasSeen(name, film.Year));

    /// <summary>Released fewer than <paramref name="months"/> months before its first screening here. With only a year
    /// known, the film counts as released on 1 January of it.</summary>
    public static bool IsCurrent(CinemaFilm film, int months)
    {
        var released = film.Released ?? new DateOnly(film.Year!.Value, 1, 1);
        var shown = DateOnly.FromDateTime(film.Screenings[0].Start.DateTime);
        return released > shown.AddMonths(-months);
    }
}
