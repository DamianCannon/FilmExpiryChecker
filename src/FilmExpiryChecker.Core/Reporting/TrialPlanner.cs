namespace FilmExpiryChecker.Reporting;

/// <summary>A watchlist film a trial would unlock, with when it leaves that service (if it does).</summary>
public sealed record TrialFilm(FilmResult Film, DateTime? LeavesThere);

/// <summary>What a trial of one service I don't have would unlock (#51).</summary>
/// <param name="Leaving">Films leaving it soon, soonest first: the reason to start now.</param>
/// <param name="OnlyHere">Films not leaving, that no other service streams.</param>
/// <param name="AlsoElsewhere">Films not leaving, that other services I don't have stream too.</param>
/// <param name="StartBy">The last day a trial started still covers every leaving film: the first one's last day.</param>
public sealed record TrialOption(
    int PackageId,
    string Service,
    IReadOnlyList<TrialFilm> Leaving,
    IReadOnlyList<TrialFilm> OnlyHere,
    IReadOnlyList<TrialFilm> AlsoElsewhere,
    DateTime? StartBy)
{
    public int Films => Leaving.Count + OnlyHere.Count + AlsoElsewhere.Count;

    /// <summary>E.g. "A trial started by 03 Dec 2026 covers 4 leaving films and 19 others." The service is the heading,
    /// so it isn't repeated (and "a HBO Max" or "an HBO Max" never needs choosing).</summary>
    public string Summary
    {
        get
        {
            var others = OnlyHere.Count + AlsoElsewhere.Count;
            var othersText = others == 1 ? "1 other" : $"{others} others";
            return StartBy is { } by
                ? $"A trial started by {Dates.Day(by)} covers {Count(Leaving.Count, "leaving film")}{(others > 0 ? $" and {othersText}" : "")}."
                : $"A trial covers {Count(others, "film")}, none of them leaving soon.";
        }
    }

    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
}

/// <summary>
/// Which one trial of a service I don't have unlocks the most, and by when (#51). The owner's words: if a film
/// is leaving a service I don't have, I could always get a trial. Films on any of my services (free ones too)
/// aren't counted: there's no need for a trial to see them.
/// </summary>
public static class TrialPlanner
{
    /// <param name="results">The watchlist, grouped with the current settings.</param>
    /// <param name="today">Today where the user is.</param>
    /// <param name="expiringSoonDays">How many days ahead counts as leaving soon.</param>
    public static IReadOnlyList<TrialOption> Plan(IEnumerable<FilmResult> results, DateTime today, int expiringSoonDays)
    {
        var lastSoonDay = today.Date.AddDays(expiringSoonDays);
        var notMine = results.Where(r => r.Category is FilmCategory.LeavingSoonOtherServices or FilmCategory.AvailableOtherServices).ToList();

        return notMine
            .SelectMany(r => r.OtherServiceOffers.Select(o => (Film: r, Offer: o)))
            .GroupBy(x => x.Offer.PackageId)
            .Select(g =>
            {
                var leaving = g.Where(x => x.Offer.ExpiryDate is { } until && until.Date <= lastSoonDay)
                               .Select(x => new TrialFilm(x.Film, x.Offer.ExpiryDate))
                               .OrderBy(f => f.LeavesThere).ThenBy(f => f.Film.Film.Title, StringComparer.OrdinalIgnoreCase).ToList();
                var staying = g.Where(x => x.Offer.ExpiryDate is not { } until || until.Date > lastSoonDay).ToList();
                TrialFilm Film((FilmResult Film, ServiceOffer Offer) x) => new(x.Film, x.Offer.ExpiryDate);
                var byTitle = StringComparer.OrdinalIgnoreCase;
                return new TrialOption(
                    g.Key,
                    g.First().Offer.ServiceName,
                    leaving,
                    staying.Where(x => x.Film.OtherServiceOffers.Count == 1).Select(Film).OrderBy(f => f.Film.Film.Title, byTitle).ToList(),
                    staying.Where(x => x.Film.OtherServiceOffers.Count > 1).Select(Film).OrderBy(f => f.Film.Film.Title, byTitle).ToList(),
                    leaving.Count > 0 ? leaving[0].LeavesThere!.Value.Date : null);
            })
            .OrderByDescending(t => t.Leaving.Count)
            .ThenByDescending(t => t.Films)
            .ThenBy(t => t.StartBy ?? DateTime.MaxValue)
            .ThenBy(t => t.Service, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
