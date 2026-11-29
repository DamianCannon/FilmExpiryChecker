namespace FilmExpiryChecker.Reporting;

/// <summary>How films are ordered within each group (#52).</summary>
public enum FilmOrder
{
    /// <summary>Leaving groups soonest first (last chances first), the rest by title.</summary>
    Usual,

    /// <summary>Highest IMDb rating first.</summary>
    Imdb,

    /// <summary>Highest Letterboxd average first.</summary>
    Letterboxd,
}

public static class FilmOrders
{
    /// <summary>
    /// The same groups in the same order, each group's films reordered. By a rating, the highest come first and
    /// films with no rating go last; ties keep the usual order.
    /// </summary>
    public static List<FilmResult> Within(IEnumerable<FilmResult> results, FilmOrder by)
    {
        Func<FilmResult, double?>? rating = by switch
        {
            FilmOrder.Imdb => r => r.ImdbScore,
            FilmOrder.Letterboxd => r => r.LetterboxdRating,
            _ => null,
        };
        var list = results.ToList();
        if (rating is null) return list;
        return list.Select((r, i) => (Result: r, Usual: i))
            .OrderBy(x => x.Result.Category)
            .ThenBy(x => rating(x.Result) is null ? 1 : 0)
            .ThenByDescending(x => rating(x.Result))
            .ThenBy(x => x.Usual)
            .Select(x => x.Result)
            .ToList();
    }
}
