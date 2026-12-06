using FilmExpiryChecker.Config;
using FilmExpiryChecker.Discover;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Web.Discover;

/// <summary>
/// What a Discover card's buttons do, the same from the desktop page and the phone pages (#113): each change is saved
/// under its file's lock, and announced, so a page open elsewhere shows it at once.
/// </summary>
public sealed class DiscoverActions(DataFolder data, TimeProvider time, ILogger<DiscoverActions> log)
{
    /// <summary>Raised (on the changing thread) after a film is pinned, hidden or brought back.</summary>
    public event Action? Changed;

    /// <summary>Hides the film for good (#121), and unpins it (#122).</summary>
    public void Never(CatalogueFilm film)
    {
        new SkippedFilmStore(data, log).Skip(film, time.GetUtcNow());
        new PinnedFilmStore(data, log).Unpin(film.Id);
        Changed?.Invoke();
    }

    /// <summary>Hides the film for a week (#121), and unpins it (#122).</summary>
    public void NotNow(CatalogueFilm film)
    {
        new NotNowFilmStore(data, log).PutOff(film, time.GetUtcNow());
        new PinnedFilmStore(data, log).Unpin(film.Id);
        Changed?.Invoke();
    }

    public void Pin(CatalogueFilm film)
    {
        new PinnedFilmStore(data, log).Pin(film, time.GetUtcNow());
        Changed?.Invoke();
    }

    public void Unpin(string id)
    {
        new PinnedFilmStore(data, log).Unpin(id);
        Changed?.Invoke();
    }

    /// <summary>Brings back a film hidden with Never.</summary>
    public void BringBack(string id)
    {
        new SkippedFilmStore(data, log).BringBack(id);
        Changed?.Invoke();
    }

    /// <summary>Brings back a film put off with Not Now.</summary>
    public void BringBackNow(string id)
    {
        new NotNowFilmStore(data, log).BringBack(id);
        Changed?.Invoke();
    }
}

/// <summary>Discover's filters as remembered (#112, #122, #123), with the same rules wherever they're read.</summary>
public static class DiscoverChoices
{
    public static readonly int[] MinuteChoices = [90, 100, 120, 150];
    public static readonly double[] ScoreChoices = [6.0, 6.5, 7.0, 7.5, 8.0];

    // The words both pages use (#135), so the desktop and the phone say the same.
    public const string AllServices = "All services";
    public const string AnyLength = "Any length";
    public const string AnyScore = "Any score";
    // Short, as the owner asked (#144): the toggle's title says it shows only those films.
    public const string PinnedOnly = "📌 Pinned";
    public const string LeavingOnly = "⏳ Leaving";
    public const string NotNow = "Not now";
    public const string Never = "Never";
    public const string NothingPinned = "Nothing pinned yet. Tap or click a film's score to pin it to the top.";
    public const string NoneMatch = "No films match these filters.";
    public const string NothingLeaving = "Nothing on your services is leaving soon.";

    /// <summary>
    /// Why no film shows: nothing pinned, nothing leaving, or the filters together (#144). The same on both pages.
    /// </summary>
    public static string WhyNone(DiscoverFilters filters, IReadOnlyList<DiscoverCard> cards) =>
        filters.PinnedOnly && !cards.Any(c => c.Pinned) ? NothingPinned
        : filters.LeavingOnly && !cards.Any(c => c.LeavingSoon) ? NothingLeaving
        : NoneMatch;

    /// <summary>"Up to 2h 00m": a "Longest" choice.</summary>
    public static string MinutesLabel(int minutes) => $"Up to {DiscoverList.Length(minutes)}";

    /// <summary>"7.0+": a "Lowest score" choice.</summary>
    public static string ScoreLabel(double score) => $"{score.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}+";

    /// <summary>
    /// "8.7, pin Heat": the score button's name, starting with what it shows (#135), then what pressing it does.
    /// </summary>
    public static string PinLabel(DiscoverCard card) =>
        $"{card.Score?.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) ?? "No score"}, {(card.Pinned ? "unpin" : "pin")} {card.Film.Title}";

    /// <summary>
    /// The remembered filters. A service that's no longer one of <paramref name="services"/> is all of them, and SP and
    /// LP both off (a settings file edited by hand) is both on.
    /// </summary>
    public static DiscoverFilters From(DisplaySettings display, IReadOnlyList<(int PackageId, string Name)> services)
    {
        var service = display.DiscoverService is { } id && services.Any(s => s.PackageId == id) ? id : (int?)null;
        var shorts = !display.DiscoverHideShorts;
        var features = !display.DiscoverHideFeatures;
        if (!shorts && !features) shorts = features = true;
        return new DiscoverFilters(service, display.DiscoverMaxMinutes, display.DiscoverMinScore, display.DiscoverPinnedOnly, shorts, features,
            display.DiscoverLeavingOnly);
    }

    /// <summary>Remembers <paramref name="filters"/> as Discover's, on the desktop and the phone alike.</summary>
    public static void Remember(DisplaySettings display, DiscoverFilters filters)
    {
        display.DiscoverService = filters.Service;
        display.DiscoverMaxMinutes = filters.MaxMinutes;
        display.DiscoverMinScore = filters.MinScore;
        display.DiscoverPinnedOnly = filters.PinnedOnly;
        display.DiscoverLeavingOnly = filters.LeavingOnly;
        display.DiscoverHideShorts = !filters.Shorts;
        display.DiscoverHideFeatures = !filters.Features;
    }

    /// <summary>SP, LP, Pinned or Leaving turned over; the last of SP and LP lit stays lit (#123).</summary>
    public static DiscoverFilters Toggle(DiscoverFilters filters, string which) => which switch
    {
        "sp" when !(filters.Shorts && !filters.Features) => filters with { Shorts = !filters.Shorts },
        "lp" when !(filters.Features && !filters.Shorts) => filters with { Features = !filters.Features },
        "pinned" => filters with { PinnedOnly = !filters.PinnedOnly },
        "leaving" => filters with { LeavingOnly = !filters.LeavingOnly },
        _ => filters,
    };
}
