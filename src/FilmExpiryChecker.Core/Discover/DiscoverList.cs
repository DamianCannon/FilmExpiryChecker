using System.Globalization;
using FilmExpiryChecker.Reporting;

namespace FilmExpiryChecker.Discover;

/// <summary>One score out of 10 for ranking Discover (#112).</summary>
public static class DiscoverScore
{
    /// <summary>
    /// The mean of the IMDb score and twice the Letterboxd average (out of 5), so both count alike; either alone when
    /// the other is missing; null with neither. IMDb 8.0 and Letterboxd 3.5 give 7.5.
    /// </summary>
    public static double? Of(double? imdb, double? letterboxd) => (imdb, letterboxd) switch
    {
        ({ } i, { } l) => (i + 2 * l) / 2,
        ({ } i, null) => i,
        (null, { } l) => 2 * l,
        _ => null,
    };
}

/// <summary>What a Discover card's edge says about the film. Its name, lower-cased, is the card's CSS modifier.</summary>
public enum CardEdge { Plain, Watchlist, Pinned, Leaving }

/// <summary>A service a Discover film is on, and when it leaves it, if JustWatch says.</summary>
/// <param name="LeavingSoon">It leaves within the "leaving soon" days, as on Results.</param>
/// <param name="Url">The film's page on the service, if JustWatch gives one (#124).</param>
public sealed record DiscoverService(int PackageId, string Name, DateTime? Leaves, bool LeavingSoon, string? Url = null);

/// <summary>One film on Discover: one card, however many of the owner's services it's on.</summary>
/// <param name="LetterboxdRead">Its Letterboxd page has been read (or Letterboxd has none): its score is as good as it gets.</param>
public sealed record DiscoverCard(
    CatalogueFilm Film,
    double? Score,
    double? LetterboxdRating,
    string? LetterboxdSlug,
    string? TrailerId,
    IReadOnlyList<DiscoverService> Services,
    bool OnWatchlist,
    IReadOnlyList<string> Genres,
    bool Pinned = false,
    bool LetterboxdRead = false)
{
    public bool LeavingSoon => Services.Any(s => s.LeavingSoon);

    /// <summary>
    /// The colour down the card's left edge, the same on the desktop and the phone: amber leaving soon, else red
    /// pinned, else blue on the watchlist, else grey. Leaving comes first: a pin already shows on the score.
    /// </summary>
    public CardEdge Edge => LeavingSoon ? CardEdge.Leaving : Pinned ? CardEdge.Pinned : OnWatchlist ? CardEdge.Watchlist : CardEdge.Plain;

    /// <summary>The trailer's page on YouTube, if the film has one.</summary>
    public string? TrailerUrl => TrailerId is null ? null : $"https://www.youtube.com/watch?v={TrailerId}";

    /// <summary>The poster from JustWatch's image server, at the size a card shows it.</summary>
    public string? PosterUrl => Film.Poster is { Length: > 0 } p
        ? "https://images.justwatch.com" + p.Replace("{profile}", "s166", StringComparison.Ordinal).Replace("{format}", "jpg", StringComparison.Ordinal)
        : null;

    /// <summary>
    /// Where the title goes (#124): the film on the first of its services that has a page for it, else its JustWatch
    /// page, else Letterboxd.
    /// </summary>
    public string WatchUrl =>
        Services.Select(s => s.Url).FirstOrDefault(u => u is not null)
        ?? (Film.Path is { Length: > 0 } path ? $"https://www.justwatch.com{path}" : LetterboxdUrl);

    /// <summary>
    /// The film on Letterboxd (#124): its page when the slug is known, else Letterboxd's TMDb or IMDb address (which
    /// it redirects to the film's page), else a search for the title.
    /// </summary>
    public string LetterboxdUrl =>
        LetterboxdSlug is { Length: > 0 } slug ? $"https://letterboxd.com/film/{Uri.EscapeDataString(slug)}/"
        : Film.TmdbId is { Length: > 0 } tmdb ? $"https://letterboxd.com/tmdb/{Uri.EscapeDataString(tmdb)}/"
        : Film.ImdbId is { Length: > 0 } imdb ? $"https://letterboxd.com/imdb/{Uri.EscapeDataString(imdb)}/"
        : $"https://letterboxd.com/search/films/{Uri.EscapeDataString(Film.Title)}/";

    /// <summary>The service a filter picks it by, and whether it's that one.</summary>
    public bool IsOn(int packageId) => Services.Any(s => s.PackageId == packageId);
}

/// <summary>
/// What Discover is narrowed to (#112). Each null means "any"; <paramref name="PinnedOnly"/> keeps only pinned films (#122),
/// and <paramref name="LeavingOnly"/> only those leaving one of your services soon (#144);
/// <paramref name="Shorts"/> (SP) and <paramref name="Features"/> (LP) keep films under, and from, an hour (#123).
/// </summary>
public sealed record DiscoverFilters(int? Service = null, int? MaxMinutes = null, double? MinScore = null, bool PinnedOnly = false,
    bool Shorts = true, bool Features = true, bool LeavingOnly = false)
{
    /// <summary>SP is under this; LP is this or longer.</summary>
    public const int FeatureMinutes = 60;

    /// <summary>
    /// Whether a film of this running time passes SP/LP. One with no running time counts as LP: nearly every catalogue
    /// film is a feature.
    /// </summary>
    public bool KeepsLength(int? runtime) => runtime is { } m && m < FeatureMinutes ? Shorts : Features;
}

/// <summary>Discover's cards: the films still to see, best first, without those skipped or put off.</summary>
public static class DiscoverList
{
    /// <param name="skipped">Films hidden with Never: never shown.</param>
    /// <param name="pinned">Films pinned (#122): they come first.</param>
    /// <param name="ticked">
    /// The services ticked in Settings now (#131): a card shows only these, and a film on none of them has no card. The
    /// catalogue is as the last refresh fetched it, so a service unticked since is left out here, with nothing deleted.
    /// </param>
    /// <param name="notNow">
    /// Films hidden with Not Now (#121), and when each comes back: hidden until then, unless it's leaving one of the
    /// services within the "leaving soon" days, so it isn't missed.
    /// </param>
    public static List<DiscoverCard> Build(
        IEnumerable<CatalogueFilm> stillToSee,
        IReadOnlyDictionary<string, LetterboxdFacts> letterboxd,
        IReadOnlySet<string> skipped,
        IReadOnlySet<string> onWatchlist,
        IReadOnlyDictionary<int, string> serviceNames,
        DateTimeOffset now, TimeZoneInfo zone, int leavingSoonDays,
        IReadOnlyDictionary<string, DateTimeOffset>? notNow = null,
        IReadOnlySet<string>? pinned = null,
        IReadOnlySet<int>? ticked = null) =>
        stillToSee
            .Where(f => !skipped.Contains(f.Id))
            .Where(f => ticked is null || f.Services.Any(ticked.Contains))
            .DistinctBy(f => f.Id)
            .Select(f =>
            {
                var facts = letterboxd.GetValueOrDefault(f.Id);
                return new DiscoverCard(
                    f,
                    DiscoverScore.Of(f.ImdbScore, facts?.Rating),
                    facts?.Rating,
                    facts?.Slug,
                    facts?.TrailerId,
                    f.Services.Distinct().Where(id => ticked is null || ticked.Contains(id)).Select(id => Service(f, id, serviceNames, now, zone, leavingSoonDays)).ToList(),
                    onWatchlist.Contains(f.Id),
                    f.Genres.Select(Genre.Name).ToList(),
                    pinned?.Contains(f.Id) == true,
                    RatingQueue.IsAnswered(f, letterboxd, now));
            })
            .Where(c => notNow is null || !notNow.TryGetValue(c.Film.Id, out var until) || now >= until || c.LeavingSoon)
            // Pinned films first (#122), in score order among themselves.
            .OrderByDescending(c => c.Pinned)
            .ThenByDescending(c => c.Score ?? -1)
            .ThenByDescending(c => c.Film.ImdbVotes ?? 0)
            .ThenBy(c => c.Film.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static DiscoverService Service(CatalogueFilm film, int id, IReadOnlyDictionary<int, string> names, DateTimeOffset now,
        TimeZoneInfo zone, int leavingSoonDays)
    {
        DateTime? leaves = film.Leaving.TryGetValue(id, out var day) ? day : null;
        var days = leaves is { } d ? Dates.DaysUntil(d, now, zone) : (int?)null;
        return new DiscoverService(id, names.GetValueOrDefault(id) ?? $"Service {id}", leaves, days is >= 0 && days <= leavingSoonDays,
            film.Links.GetValueOrDefault(id));
    }

    /// <summary>
    /// The cards that pass every filter. A film with no running time passes a running-time filter (it can't be ruled
    /// out); one with no score doesn't pass a score filter (it can't be ruled in).
    /// </summary>
    public static List<DiscoverCard> Filter(IEnumerable<DiscoverCard> cards, DiscoverFilters filters) =>
        cards.Where(c => filters.Service is not { } service || c.IsOn(service))
            .Where(c => filters.MaxMinutes is not { } most || c.Film.Runtime is not { } minutes || minutes <= most)
            .Where(c => filters.MinScore is not { } least || c.Score >= least)
            .Where(c => !filters.PinnedOnly || c.Pinned)
            .Where(c => !filters.LeavingOnly || c.LeavingSoon)
            .Where(c => filters.KeepsLength(c.Film.Runtime))
            .ToList();

    /// <summary>"1h 52m", "45m": a running time as a card says it.</summary>
    public static string Length(int minutes) => minutes >= 60 ? $"{minutes / 60}h {minutes % 60:00}m" : $"{minutes}m";

    /// <summary>"Netflix · leaves 10 Dec": a service as a card says it.</summary>
    public static string Say(DiscoverService service) =>
        service.Leaves is { } d ? $"{service.Name} · leaves {d.ToString("d MMM", CultureInfo.InvariantCulture)}" : service.Name;
}

/// <summary>JustWatch's genre codes in words.</summary>
public static class Genre
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["act"] = "Action & Adventure", ["ani"] = "Animation", ["cmy"] = "Comedy", ["crm"] = "Crime",
        ["doc"] = "Documentary", ["drm"] = "Drama", ["eur"] = "Made in Europe", ["fml"] = "Kids & Family",
        ["fnt"] = "Fantasy", ["hrr"] = "Horror", ["hst"] = "History", ["msc"] = "Music & Musical",
        ["rly"] = "Reality TV", ["rma"] = "Romance", ["scf"] = "Science-Fiction", ["spt"] = "Sport",
        ["trl"] = "Mystery & Thriller", ["war"] = "War & Military", ["wsn"] = "Western",
    };

    /// <summary>The genre's name, or the code itself for one JustWatch has added since.</summary>
    public static string Name(string code) => Names.GetValueOrDefault(code) ?? code;
}
