using FilmExpiryChecker.Config;
using FilmExpiryChecker.Discover;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Running;

/// <summary>The steps of a check, in the order they happen.</summary>
public enum RunStep
{
    /// <summary>Reading the Letterboxd watchlist. <c>Done</c> = pages read, <c>Films</c> = films found so far.</summary>
    ReadingWatchlist,

    /// <summary>Fetching the list of streaming services from JustWatch.</summary>
    FetchingServices,

    /// <summary>Looking each film up on JustWatch. <c>Done</c> of <c>Total</c> films.</summary>
    CheckingFilms,

    /// <summary>Reading Letterboxd averages that are new or old. <c>Done</c> of <c>Total</c> (#52).</summary>
    ReadingRatings,

    /// <summary>Listing every film on the owner's services, for Discover, at most once a day. <c>Done</c> of <c>Total</c>
    /// services (#109).</summary>
    FetchingCatalogue,

    /// <summary>Saving the cache.</summary>
    Saving,

    /// <summary>Reading a batch of Letterboxd pages for Discover's films, after the run is saved (#110). <c>Done</c> of
    /// <c>Total</c> counts all the films still to see, not just this batch: "450 of 1,572".</summary>
    ReadingDiscoverRatings,
}

/// <summary>Where a run has got to. <c>Total</c> is null where it isn't known yet.</summary>
public sealed record RunProgress(RunStep Step, int Done = 0, int? Total = null, int Films = 0);

public enum RunOutcome
{
    Completed,

    /// <summary>No films were read: the username is wrong, or the watchlist is private or empty.</summary>
    EmptyWatchlist,
}

public sealed class RunResult
{
    public required RunOutcome Outcome { get; init; }

    /// <summary>Every watchlist film, grouped and ordered. Empty unless the run completed.</summary>
    public required List<FilmResult> Films { get; init; }

    public int ServiceCount { get; init; }

    /// <summary>The run as saved in the data folder. Null unless the run completed.</summary>
    public SavedRun? Run { get; init; }
}

/// <summary>
/// One whole check: read the watchlist, look each film up on JustWatch, and group the results.
/// Writes no reports; the caller decides what to do with the results.
/// </summary>
public sealed class CheckRunner(
    HttpClient http, DataFolder data, ILoggerFactory? loggerFactory = null, TimeProvider? time = null)
{
    private readonly ILoggerFactory _loggers = loggerFactory ?? NullLoggerFactory.Instance;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The cache is saved after every this many films.</summary>
    public const int SaveEvery = 25;

    /// <summary>At most this many Letterboxd film pages are read for ratings in one refresh: the rest follow later.</summary>
    public const int RatingsPerRun = 150;

    /// <summary>A run gives up after this many JustWatch searches fail in a row.</summary>
    public const int GiveUpAfterSearchErrors = 5;

    public async Task<RunResult> RunAsync(
        AppSettings settings, IProgress<RunProgress>? progress = null, CancellationToken ct = default)
    {
        var log = _loggers.CreateLogger<CheckRunner>();
        var scraper = new LetterboxdScraper(http, settings.Letterboxd.Username, _loggers.CreateLogger<LetterboxdScraper>(), _time);
        // What each film page said: IMDb IDs, for films whose titles differ on JustWatch, and averages (#52, #83).
        var pages = new FilmPages(scraper, new FilmPageCache(data, _loggers.CreateLogger<FilmPageCache>()), _time);
        var cache = new JustWatchCache(data.JustWatchCacheFile, settings.Cache.ExpiryDays, _loggers.CreateLogger<JustWatchCache>(),
            _time, settings.JustWatch.MyServices, settings.JustWatch.Region);
        var client = new JustWatchClient(http, settings.JustWatch.Region, cache, pages.ResolveImdbIdAsync,
            _loggers.CreateLogger<JustWatchClient>(), _time);

        // 1. The watchlist, and films logged lately (#54)
        var watchlist = await ReadWatchlistAsync(scraper, progress, log, ct);
        if (watchlist.Count == 0) return new RunResult { Outcome = RunOutcome.EmptyWatchlist, Films = new() };
        await AddRecentlySeen(scraper, settings.Letterboxd.Username, log, ct);

        // 2. The streaming services, for their names
        var services = await ReadServicesAsync(client, progress, log, ct);

        // 3. Each film's offers
        var checkedFilms = await CheckFilmsAsync(watchlist, client, cache, pages.Cache, progress, log, ct);

        // 4. Letterboxd averages: the ones never read first, then the oldest, a limited number each time (#52)
        await ReadRatingsAsync(watchlist, pages, progress, log, ct);

        // 4b. Every film on the owner's services, for Discover, at most once a day (#109)
        await RefreshCatalogueAsync(settings, client, services, progress, log, ct);

        // 5. Save what was fetched, and check it looks right before it can replace the latest (#45)
        progress?.Report(new RunProgress(RunStep.Saving));
        cache.Save();
        pages.Cache.SaveIfChanged();
        log.LogInformation("Cache saved.");
        CheckPlausible(settings, watchlist.Count, checkedFilms.LookedUp, checkedFilms.Offers, log);

        // 6. Keep the run itself, raw offers and all, so it can be shown and regrouped later
        var run = SaveRun(settings, watchlist, services, checkedFilms, pages.Cache, log);

        // 7. A batch of Discover's Letterboxd ratings (#110): after the run is saved, so it can't hold up or lose it
        await ReadDiscoverRatingsAsync(settings, scraper, pages.Cache, progress, log, ct);
        return new RunResult { Outcome = RunOutcome.Completed, Films = run.Group(_time), ServiceCount = services.Count, Run = run };
    }

    /// <summary>Reads Letterboxd film pages, politely, remembering what each said (only a page that loaded, #45).</summary>
    private sealed class FilmPages(LetterboxdScraper scraper, FilmPageCache cache, TimeProvider time)
    {
        public FilmPageCache Cache => cache;

        public async Task<FilmPage> ReadAsync(string slug, CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300), time, ct);
            var page = await scraper.TryFetchFilmPageAsync(slug, ct);
            // Only a page that loaded is an answer: a passing fault mustn't be remembered as "no IMDb ID" (#45).
            if (page.Answered) cache.Set(slug, page.ImdbId, page.Rating, page.Ratings, time.GetUtcNow());
            return page;
        }

        public async Task<string?> ResolveImdbIdAsync(string slug, CancellationToken ct) =>
            cache.TryGetImdbId(slug, out var known) ? known : (await ReadAsync(slug, ct)).ImdbId;
    }

    /// <summary>What step 3 found: each film's offers and JustWatch match, and which films were asked this time.</summary>
    private sealed record CheckedFilms(Dictionary<string, List<Offer>?> Offers, Dictionary<string, TitleMatch?> Matches, List<string> LookedUp);

    private static async Task<List<WatchlistFilm>> ReadWatchlistAsync(
        LetterboxdScraper scraper, IProgress<RunProgress>? progress, ILogger log, CancellationToken ct)
    {
        progress?.Report(new RunProgress(RunStep.ReadingWatchlist));
        var watchlist = await scraper.GetWatchlistAsync(
            new Relay<WatchlistPage>(p => progress?.Report(new RunProgress(RunStep.ReadingWatchlist, p.Page, null, p.FilmsSoFar))), ct);
        // A film added while the pages are read shifts them, so one film can end one page and start the next.
        watchlist = watchlist.DistinctBy(f => f.FilmId).ToList();
        if (watchlist.Count > 0) log.LogInformation("Total films in watchlist: {Count}", watchlist.Count);
        return watchlist;
    }

    private static async Task<List<Package>> ReadServicesAsync(
        JustWatchClient client, IProgress<RunProgress>? progress, ILogger log, CancellationToken ct)
    {
        progress?.Report(new RunProgress(RunStep.FetchingServices));
        var services = await client.GetProvidersAsync(ct);
        if (services.Count == 0)
            throw new RunFailedException("Couldn't reach JustWatch to get the list of streaming services. Try again later.");
        log.LogInformation("{Count} providers loaded.", services.Count);
        return services;
    }

    private static async Task<CheckedFilms> CheckFilmsAsync(List<WatchlistFilm> watchlist, JustWatchClient client, JustWatchCache cache,
        FilmPageCache pages, IProgress<RunProgress>? progress, ILogger log, CancellationToken ct)
    {
        log.LogInformation("Cache: {Count} entries, {Expired} expired.", cache.Count, cache.ExpiredCount);
        progress?.Report(new RunProgress(RunStep.CheckingFilms, 0, watchlist.Count));
        var found = new CheckedFilms(new(), new(), new());   // LookedUp: asked of JustWatch this time, not answered from the cache
        try
        {
            for (var i = 0; i < watchlist.Count; i++)
            {
                var film = watchlist[i];
                var fetchedBefore = client.Fetched;
                var lookup = await client.LookUpAsync(film, ct);
                found.Offers[film.FilmId] = lookup.Offers;
                found.Matches[film.FilmId] = lookup.Match;
                if (client.Fetched > fetchedBefore) found.LookedUp.Add(film.FilmId);

                // Failed searches look like "not found": a run of them, or too many overall, means JustWatch is
                // down or has changed, not the films.
                if (client.ConsecutiveSearchErrors >= GiveUpAfterSearchErrors
                    || (client.SearchErrors >= 10 && client.SearchErrors * 10 > client.Searches * 3))
                    throw new RunFailedException(
                        "JustWatch stopped answering properly part-way through. Your earlier results are kept; try again later.");

                // Saved as it goes, so a run that is killed outright still keeps most of its work. (The film-page
                // cache is saved once, at the end or on stopping (#83), not at every step.)
                if ((i + 1) % SaveEvery == 0)
                    cache.Save();

                progress?.Report(new RunProgress(RunStep.CheckingFilms, i + 1, watchlist.Count));
            }
        }
        catch
        {
            // Cancelled or failed part-way: keep every film fetched so far, so the next run needn't fetch it again.
            cache.Save();
            pages.SaveIfChanged();
            log.LogInformation("Stopped part-way; the cache keeps the films checked so far.");
            throw;
        }

        // Offers of a kind not known are ignored in grouping; say so once each, in case JustWatch adds one.
        foreach (var type in found.Offers.Values.SelectMany(o => o ?? []).Select(o => o.MonetizationType)
                     .Where(t => OfferKinds.Of(t) == OfferKind.Unknown).Distinct(StringComparer.OrdinalIgnoreCase))
            log.LogWarning("JustWatch offered films as \"{Type}\", which isn't a known kind; those offers are ignored.", type);
        return found;
    }

    private async Task ReadRatingsAsync(List<WatchlistFilm> watchlist, FilmPages pages, IProgress<RunProgress>? progress, ILogger log,
        CancellationToken ct)
    {
        var due = watchlist.Where(f => !string.IsNullOrEmpty(f.Slug) && pages.Cache.IsRatingDue(f.Slug, _time.GetUtcNow()))
            .OrderBy(f => pages.Cache.Rating(f.Slug)?.ReadAt ?? DateTimeOffset.MinValue)
            .Take(RatingsPerRun)
            .ToList();
        if (due.Count == 0) return;

        progress?.Report(new RunProgress(RunStep.ReadingRatings, 0, due.Count));
        var failedInARow = 0;
        try
        {
            for (var i = 0; i < due.Count && failedInARow < 3; i++)
            {
                // Ratings are extra: Letterboxd not answering leaves them blank, never fails the run.
                failedInARow = (await pages.ReadAsync(due[i].Slug, ct)).Answered ? 0 : failedInARow + 1;
                progress?.Report(new RunProgress(RunStep.ReadingRatings, i + 1, due.Count));
            }
        }
        finally
        {
            pages.Cache.SaveIfChanged();
        }
        if (failedInARow >= 3)
            log.LogWarning("Letterboxd didn't answer for ratings three times in a row; the rest wait for the next refresh.");
    }

    /// <summary>
    /// Lists every film on the owner's services, unless today's list for the same services, country and vote threshold
    /// is already saved. Discover is extra: JustWatch not answering keeps the last list and never fails the run.
    /// </summary>
    private async Task RefreshCatalogueAsync(AppSettings settings, JustWatchClient client, List<Package> services,
        IProgress<RunProgress>? progress, ILogger log, CancellationToken ct)
    {
        var myIds = settings.JustWatch.MyServices;
        var mine = services.Where(s => myIds.Contains(s.PackageId.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToList();
        if (!mine.Any(s => s.ShortName.Length > 0)) return;

        var store = new CatalogueStore(data, log);
        var minVotes = settings.Discover.MinImdbVotes;
        if (store.Load().IsCurrent(settings.JustWatch.Region, myIds, minVotes, _time)) return;

        progress?.Report(new RunProgress(RunStep.FetchingCatalogue, 0, mine.Count));
        try
        {
            var catalogue = await client.GetCatalogueAsync(mine, minVotes,
                new Relay<int>(done => progress?.Report(new RunProgress(RunStep.FetchingCatalogue, done, mine.Count))), ct);
            catalogue.FetchedAt = _time.GetUtcNow();
            catalogue.Services = myIds.ToList();
            store.Save(catalogue);
            log.LogInformation("Discover: {Count} films on your services ({PerService}).", catalogue.Films.Count,
                string.Join(", ", catalogue.PerService.OrderByDescending(s => s.Value).Select(s => $"{s.Key} {s.Value:N0}")));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Couldn't list the films on your services for Discover ({Message}); the last list is kept.", ex.Message);
        }
    }

    /// <summary>
    /// One batch of Discover's Letterboxd ratings on its own, as the hourly check runs it (#110). Like the batch at
    /// the end of a refresh, it never fails: what it couldn't read waits for the next one.
    /// </summary>
    public async Task<RatingBatch?> ReadDiscoverRatingsAsync(AppSettings settings, IProgress<RunProgress>? progress = null,
        CancellationToken ct = default)
    {
        var log = _loggers.CreateLogger<CheckRunner>();
        var scraper = new LetterboxdScraper(http, settings.Letterboxd.Username, _loggers.CreateLogger<LetterboxdScraper>(), _time);
        return await ReadDiscoverRatingsAsync(settings, scraper, new FilmPageCache(data, _loggers.CreateLogger<FilmPageCache>()),
            progress, log, ct);
    }

    private async Task<RatingBatch?> ReadDiscoverRatingsAsync(AppSettings settings, LetterboxdScraper scraper, FilmPageCache pages,
        IProgress<RunProgress>? progress, ILogger log, CancellationToken ct)
    {
        try
        {
            return await new DiscoverRatings(scraper, data, pages, _time, _loggers.CreateLogger<DiscoverRatings>())
                .ReadBatchAsync(Math.Clamp(settings.Discover.RatingsPerBatch, 1, 200), progress, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopping: what was read is saved; the rest waits. The refresh itself is already saved and stands.
            log.LogInformation("Discover's ratings stopped part-way; the rest are read next time.");
        }
        catch (Exception ex)
        {
            log.LogWarning("Couldn't read Discover's Letterboxd ratings ({Message}); they're tried again next time.", ex.Message);
        }
        return null;
    }

    private SavedRun SaveRun(AppSettings settings, List<WatchlistFilm> watchlist, List<Package> services, CheckedFilms found,
        FilmPageCache pages, ILogger log)
    {
        var run = new RunStore(data).Save(new SavedRun
        {
            RanAt = _time.GetUtcNow(),
            Username = settings.Letterboxd.Username,
            Region = settings.JustWatch.Region,
            MyServices = settings.JustWatch.MyServices.ToList(),
            ExpiringSoonDays = settings.JustWatch.ExpiringSoonDays,
            Services = services,
            Films = watchlist.Select(f => new SavedFilm
            {
                Film = f,
                Offers = found.Offers.GetValueOrDefault(f.FilmId),
                Match = found.Matches.GetValueOrDefault(f.FilmId),
                LetterboxdRating = pages.Rating(f.Slug)?.Rating,
                LetterboxdRatings = pages.Rating(f.Slug)?.Ratings,
            }).ToList(),
        });
        log.LogInformation("Run saved as {Id}.", run.Id);

        // Earlier weeks keep only their latest run; this week keeps them all (#42).
        var pruned = new RunStore(data).Prune(_time.GetUtcNow(), _time.LocalTimeZone);
        if (pruned.Count > 0)
            log.LogInformation("Tidied {Count} older runs, keeping the latest of each earlier week.", pruned.Count);
        return run;
    }
    private async Task AddRecentlySeen(LetterboxdScraper scraper, string username, ILogger log, CancellationToken ct)
    {
        var xml = await scraper.TryFetchFeedAsync(ct);
        if (xml is null)
        {
            log.LogWarning("Couldn't read the Letterboxd RSS feed; films seen lately are added next time.");
            return;
        }
        try
        {
            var added = new SeenFilmStore(data).AddFromFeed(LetterboxdFeed.Read(xml), username, _time.GetUtcNow());
            if (added > 0) log.LogInformation("{Count} films seen lately added from the Letterboxd RSS feed.", added);
        }
        catch (System.Xml.XmlException ex)
        {
            log.LogWarning("The Letterboxd RSS feed couldn't be read: {Message}", ex.Message);
        }
    }

    /// <summary>
    /// Refuses a run that would quietly replace good results with wrong ones: one where JustWatch no longer finds
    /// films it found before (it has probably changed), or where the watchlist came back much smaller than last
    /// time. A genuine clear-out of the watchlist is accepted when the next refresh sees the same count.
    /// </summary>
    private void CheckPlausible(AppSettings settings, int watchlistCount, List<string> lookedUp,
        Dictionary<string, List<Offer>?> offers, ILogger log)
    {
        var store = new RunStore(data);
        var previous = store.Latest();
        var sameUser = previous is not null
            && string.Equals(previous.Username, settings.Letterboxd.Username, StringComparison.OrdinalIgnoreCase);

        // Films not found are never cached, so they're asked again every time while found ones mostly come from the
        // cache: judging by everything asked would fail every ordinary refresh. With a previous run, judge by the
        // films it found that were asked again; without one, everything was asked fresh, so judge by all of them.
        var foundBefore = sameUser
            ? previous!.Films.Where(f => f.Offers is not null).Select(f => f.Film.FilmId).ToHashSet()
            : null;
        var judged = foundBefore is { Count: > 0 } ? lookedUp.Where(foundBefore.Contains).ToList() : lookedUp;
        var missing = judged.Count(id => offers.GetValueOrDefault(id) is null);
        if (judged.Count >= (foundBefore is { Count: > 0 } ? 10 : 20) && missing * 10 > judged.Count * 3)
            throw new RunFailedException(
                $"JustWatch found only {judged.Count - missing} of the {judged.Count} films it was asked about" +
                (foundBefore is { Count: > 0 } ? " that it found last time" : "") +
                ", so it may have changed. Your earlier results are kept; try again later.");
        var mark = Path.Combine(data.Root, "watchlist-shrank.txt");
        var shrankSharply = sameUser && previous!.Films.Count >= 20 && watchlistCount * 10 < previous.Films.Count * 7;

        if (!shrankSharply)
        {
            if (File.Exists(mark)) File.Delete(mark);
            return;
        }

        // Seen once already with the same count: it really is that size now.
        if (File.Exists(mark) && int.TryParse(File.ReadAllText(mark), out var seenBefore) && Math.Abs(seenBefore - watchlistCount) <= 2)
        {
            File.Delete(mark);
            log.LogInformation("The watchlist is still {Count} films, down from {Previous}: accepted.", watchlistCount, previous!.Films.Count);
            return;
        }

        SafeFile.WriteAllText(mark, watchlistCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        throw new RunFailedException(
            $"Your Letterboxd watchlist came back with {watchlistCount} films, down from {previous!.Films.Count} last time, " +
            "so in case something went wrong these results weren't kept. If you did remove them, refresh again and they will be.");
    }

    /// <summary>Passes each report straight on, on the same thread, so progress arrives in order.</summary>
}
