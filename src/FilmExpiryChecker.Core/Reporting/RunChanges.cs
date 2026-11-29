namespace FilmExpiryChecker.Reporting;

/// <summary>A film on my services before that isn't now: what it was on.</summary>
public sealed record LostFilm(FilmResult Before, FilmResult Now);

/// <summary>A film leaving my services both times, whose leaving date moved.</summary>
public sealed record MovedDate(FilmResult Now, DateTime Before);

/// <summary>
/// What changed on my services between two runs (#50). Most departures are never dated in advance, so comparing
/// runs is the only way to see "you've lost these". Only films on the watchlist both times are compared: one
/// just added isn't news about the services.
/// </summary>
public sealed record RunChanges(
    IReadOnlyList<FilmResult> NewlyLeaving,
    IReadOnlyList<LostFilm> Lost,
    IReadOnlyList<FilmResult> Arrived,
    IReadOnlyList<MovedDate> DateMoved)
{
    public bool Any => NewlyLeaving.Count + Lost.Count + Arrived.Count + DateMoved.Count > 0;

    /// <param name="before">The earlier run, grouped as it was when it ran.</param>
    /// <param name="now">The later run, grouped as shown.</param>
    public static RunChanges Between(IEnumerable<FilmResult> before, IEnumerable<FilmResult> now)
    {
        var earlier = before.GroupBy(r => r.Film.FilmId).ToDictionary(g => g.Key, g => g.First());
        var pairs = now.Where(r => earlier.ContainsKey(r.Film.FilmId))
                       .Select(r => (Before: earlier[r.Film.FilmId], Now: r))
                       .ToList();

        static bool OnMine(FilmResult r) => r.Category is FilmCategory.LeavingSoonMyServices or FilmCategory.AvailableMyServices;
        static bool LeavingMine(FilmResult r) => r.Category == FilmCategory.LeavingSoonMyServices;

        return new RunChanges(
            NewlyLeaving: pairs.Where(p => OnMine(p.Before) && !LeavingMine(p.Before) && LeavingMine(p.Now))
                               .Select(p => p.Now).OrderBy(r => r.EarliestExpiry).ToList(),
            Lost: pairs.Where(p => OnMine(p.Before) && !OnMine(p.Now))
                       .Select(p => new LostFilm(p.Before, p.Now)).OrderBy(l => l.Now.Film.Title, StringComparer.OrdinalIgnoreCase).ToList(),
            Arrived: pairs.Where(p => !OnMine(p.Before) && OnMine(p.Now))
                          .Select(p => p.Now).OrderBy(r => r.Film.Title, StringComparer.OrdinalIgnoreCase).ToList(),
            DateMoved: pairs.Where(p => LeavingMine(p.Before) && LeavingMine(p.Now)
                                        && p.Before.EarliestExpiry is { } was && p.Now.EarliestExpiry != was)
                            .Select(p => new MovedDate(p.Now, p.Before.EarliestExpiry!.Value)).OrderBy(m => m.Now.EarliestExpiry).ToList());
    }
}
