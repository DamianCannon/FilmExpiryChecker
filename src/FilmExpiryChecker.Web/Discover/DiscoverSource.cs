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

        var cards = DiscoverList.Build(
            StillToSee.From(catalogue, new SeenFilmStore(data).Films),
            new LetterboxdFactsStore(data, log).Load(),
            skipped.Select(s => s.Id).ToHashSet(),
            onWatchlist,
            names,
            now, time.LocalTimeZone, current.JustWatch.ExpiringSoonDays,
            notNow.ToDictionary(f => f.Id, f => f.Until),
            new PinnedFilmStore(data, log).Ids(),
            // The services ticked now, not when the catalogue was fetched (#131): unticking one takes it off at once.
            current.JustWatch.MyServices.Select(s => int.TryParse(s, CultureInfo.InvariantCulture, out var id) ? id : (int?)null).OfType<int>().ToHashSet());
        var services = cards.SelectMany(c => c.Services).DistinctBy(s => s.PackageId)
            .Select(s => (s.PackageId, s.Name)).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        // A film put off that's back early (leaving soon) has its card again, so it's not listed as put off.
        var shown = cards.Select(c => c.Film.Id).ToHashSet();
        return new DiscoverView(cards, services, skipped.OrderByDescending(s => s.SkippedAt).ToList(), catalogue.Films.Count > 0,
            notNow.Where(f => !shown.Contains(f.Id)).ToList());
    }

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
