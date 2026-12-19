using System.Globalization;
using FilmExpiryChecker.Discover;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;

namespace FilmExpiryChecker.Web.Discover;

/// <summary>What the Discover page shows: its cards, and the services it can be narrowed to.</summary>
public sealed record DiscoverView(IReadOnlyList<DiscoverCard> Cards, IReadOnlyList<(int PackageId, string Name)> Services,
    IReadOnlyList<SkippedFilm> Skipped, bool HasCatalogue, IReadOnlyList<NotNowFilm> NotNow);

/// <summary>
/// Discover's films (#112), built from the saved catalogue, the films seen, Letterboxd's ratings, the films skipped
/// and the latest run (for the watchlist and the services' names). The catalogue, a few MB, is read again only when
/// its file changes; the rest is small and read each time, so a skip, a film seen or a batch of ratings shows at once.
/// </summary>
public sealed class DiscoverSource(DataFolder data, LatestResults latest, CurrentSettings settings, TimeProvider time,
    ILogger<DiscoverSource> log)
{
    private readonly Lock _gate = new();
    private (DateTime WrittenAt, long Length) _stamp;
    private Catalogue? _catalogue;

    public DiscoverView Load()
    {
        var catalogue = Catalogue();
        var run = latest.Run;
        var names = (run?.Services ?? []).DistinctBy(s => s.PackageId).ToDictionary(s => s.PackageId, s => s.ClearName);
        var onWatchlist = (run?.Films ?? []).Select(f => f.Match?.JustWatchId).OfType<string>().ToHashSet();
        var skipped = new SkippedFilmStore(data, log).All();
        var now = time.GetUtcNow();
        var notNow = new NotNowFilmStore(data, log).Active(now);
        var current = settings.Load();
        var ticked = Ticked(current);
        var seen = new SeenFilmStore(data).Films;

        var cards = DiscoverList.Build(
            StillToSee.From(catalogue, seen),
            new LetterboxdFactsStore(data, log).Load(),
            skipped.Select(s => s.Id).ToHashSet(),
            onWatchlist,
            names,
            now, time.LocalTimeZone, current.JustWatch.ExpiringSoonDays,
            notNow.ToDictionary(f => f.Id, f => f.Until),
            new PinnedFilmStore(data, log).Ids(),
            // The services ticked now, not when the catalogue was fetched (#131): unticking one takes it off at once.
            ticked);
        var services = ServicesOf(catalogue, names, ticked);
        // A film put off that's back early (leaving soon) has its card again, so it's not listed as put off.
        var shown = cards.Select(c => c.Film.Id).ToHashSet();
        return new DiscoverView(cards, services, StillListed(skipped, catalogue, seen), catalogue.Films.Count > 0,
            notNow.Where(f => !shown.Contains(f.Id)).ToList());
    }

    /// <summary>
    /// The films marked Never, latest first, less those since logged on Letterboxd: seen hides them anyway, so
    /// listing them only clutters the list. They stay in the file, so a Never still holds if the films seen are
    /// imported again without them. A film no longer on a service is checked by its saved title and year.
    /// </summary>
    private static List<SkippedFilm> StillListed(List<SkippedFilm> skipped, Catalogue catalogue, IReadOnlyList<SeenFilm> seen)
    {
        var check = new SeenCheck(seen, catalogue.Films);
        var byId = catalogue.Films.ToDictionary(f => f.Id);
        return skipped
            .Where(s => !check.HasSeen(byId.GetValueOrDefault(s.Id) ?? new CatalogueFilm { Id = s.Id, Title = s.Title, Year = s.Year }))
            .OrderByDescending(s => s.SkippedAt).ToList();
    }

    /// <summary>
    /// The services Discover can be narrowed to, without building its cards (#138): for checking a filter the phone
    /// posts. The same list <see cref="Load"/> gives.
    /// </summary>
    public IReadOnlyList<(int PackageId, string Name)> Services()
    {
        var names = (latest.Run?.Services ?? []).DistinctBy(s => s.PackageId).ToDictionary(s => s.PackageId, s => s.ClearName);
        return ServicesOf(Catalogue(), names, Ticked(settings.Load()));
    }

    /// <summary>The ticked services the catalogue has films on, by name, named as the cards name them.</summary>
    private static List<(int PackageId, string Name)> ServicesOf(Catalogue catalogue, IReadOnlyDictionary<int, string> names, IReadOnlySet<int> ticked) =>
        catalogue.Films.SelectMany(f => f.Services).Where(ticked.Contains).Distinct()
            .Select(id => (id, names.GetValueOrDefault(id) ?? $"Service {id}"))
            .OrderBy(s => s.Item2, StringComparer.OrdinalIgnoreCase).ToList();

    private static HashSet<int> Ticked(FilmExpiryChecker.Config.AppSettings current) =>
        current.JustWatch.MyServices.Select(s => int.TryParse(s, CultureInfo.InvariantCulture, out var id) ? id : (int?)null).OfType<int>().ToHashSet();

    /// <summary>The saved catalogue, read again only when the file has changed. Not to be changed: it's shared.</summary>
    private Catalogue Catalogue()
    {
        var file = new FileInfo(data.CatalogueFile);
        var stamp = file.Exists ? (file.LastWriteTimeUtc, file.Length) : (DateTime.MinValue, -1L);
        lock (_gate)
        {
            if (_catalogue is null || stamp != _stamp)
            {
                _catalogue = new CatalogueStore(data, log).Load();
                _stamp = stamp;
            }
            return _catalogue;
        }
    }
}
