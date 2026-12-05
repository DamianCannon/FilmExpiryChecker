using System.Text.Json.Serialization;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Running;
using FilmExpiryChecker.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Discover;

/// <summary>
/// What a Discover film's Letterboxd page said (#110), or that it has none, or that it couldn't be read, and when.
/// </summary>
/// <param name="TrailerId">The YouTube ID of the trailer the page plays.</param>
/// <param name="NoPage">Letterboxd has no page for the film: asked again after 30 days.</param>
/// <param name="Failed">The page didn't load (a fault, or Cloudflare's check): asked again the next day.</param>
/// <param name="AskedByImdb">
/// No page was found by IMDb ID as well as by TMDb ID. A film with no page by TMDb ID alone, from before Letterboxd was
/// also asked by IMDb ID, is asked again at once.
/// </param>
/// <param name="CheckedAt">
/// When a page read was last checked again (#132) and Letterboxd had no page any more: the old facts are kept, and the
/// film waits its full age again from then. Null: checked when read.
/// </param>
/// <param name="FailedAt">When reading a page already read last failed (#132): the old facts are kept, asked again a day later.</param>
public sealed record LetterboxdFacts(
    DateTimeOffset ReadAt, string? Slug = null, double? Rating = null, int? Ratings = null, string? TmdbId = null,
    string? TrailerId = null, bool NoPage = false, bool Failed = false, bool AskedByImdb = false,
    DateTimeOffset? CheckedAt = null, DateTimeOffset? FailedAt = null)
{
    /// <summary>A page was read: the facts have a rating (or too few ratings for one), a link and maybe a trailer.</summary>
    [JsonIgnore]
    public bool HasPage => Slug is not null && !NoPage && !Failed;

    /// <summary>When Letterboxd last answered about the film.</summary>
    [JsonIgnore]
    public DateTimeOffset LastChecked => CheckedAt is { } at && at > ReadAt ? at : ReadAt;
}

/// <summary>Keeps each Discover film's <see cref="LetterboxdFacts"/>, by JustWatch ID.</summary>
public sealed class LetterboxdFactsStore(DataFolder data, ILogger? log = null)
{
    public Dictionary<string, LetterboxdFacts> Load() =>
        JsonFile.Load(data.DiscoverLetterboxdFile, () => new Dictionary<string, LetterboxdFacts>(), log);

    public void Save(Dictionary<string, LetterboxdFacts> facts) => JsonFile.Save(data.DiscoverLetterboxdFile, facts);
}

/// <summary>Which films still to see have their Letterboxd page read next: the best by IMDb first, a batch at a time.</summary>
public static class RatingQueue
{
    public static readonly TimeSpan NoPageAskedAgainAfter = TimeSpan.FromDays(30);
    public static readonly TimeSpan FailedAskedAgainAfter = TimeSpan.FromDays(1);

    /// <summary>A page read is read again after this for a film from this year or last (#132): its average still moves…</summary>
    public static readonly TimeSpan RecentReadAgainAfter = TimeSpan.FromDays(30);

    /// <summary>…and after this for an older film (or one with no year).</summary>
    public static readonly TimeSpan OlderReadAgainAfter = TimeSpan.FromDays(180);

    /// <summary>How long a page read stays fresh: by the film's year against this year where the PC is.</summary>
    public static TimeSpan ReadAgainAfter(CatalogueFilm film, DateTimeOffset now, TimeZoneInfo zone) =>
        film.Year is { } year && year >= TimeZoneInfo.ConvertTime(now, zone).Year - 1 ? RecentReadAgainAfter : OlderReadAgainAfter;

    /// <summary>
    /// Whether a page read is due to be read again (#132): it's older than its age, and no re-read failed in the last
    /// day. Its facts stay on the card meanwhile.
    /// </summary>
    public static bool IsStale(CatalogueFilm film, IReadOnlyDictionary<string, LetterboxdFacts> known, DateTimeOffset now, TimeZoneInfo zone) =>
        known.TryGetValue(film.Id, out var facts)
        && facts.HasPage
        && now - facts.LastChecked >= ReadAgainAfter(film, now, zone)
        && !(facts.FailedAt is { } failed && now - failed < FailedAskedAgainAfter);

    /// <summary>Whether Letterboxd can be asked for the film's page at all: it goes by TMDb or IMDb ID.</summary>
    public static bool CanAsk(CatalogueFilm film) => int.TryParse(film.TmdbId, out _) || !string.IsNullOrEmpty(film.ImdbId);

    /// <summary>Whether the film has its answer: its page read, or no page within the last 30 days.</summary>
    public static bool IsAnswered(CatalogueFilm film, IReadOnlyDictionary<string, LetterboxdFacts> known, DateTimeOffset now) =>
        known.TryGetValue(film.Id, out var facts)
        && !facts.Failed
        && (!facts.NoPage || (now - facts.ReadAt < NoPageAskedAgainAfter && (facts.AskedByImdb || !HasBothIds(film))));

    /// <summary>Whether Letterboxd is asked by TMDb ID first, and so can be asked by IMDb ID after.</summary>
    public static bool HasBothIds(CatalogueFilm film) => int.TryParse(film.TmdbId, out _) && !string.IsNullOrEmpty(film.ImdbId);

    // A film whose page failed waits a day, so a few that always fail can't stop every batch at the top of the queue.
    private static bool IsWaiting(CatalogueFilm film, IReadOnlyDictionary<string, LetterboxdFacts> known, DateTimeOffset now) =>
        IsAnswered(film, known, now)
        || (known.TryGetValue(film.Id, out var facts) && facts.Failed && now - facts.ReadAt < FailedAskedAgainAfter);

    /// <summary>
    /// The next films to read, at most <paramref name="size"/>: those still unread first, highest IMDb score first (most
    /// votes breaking a tie); then, with room left, pages read long enough ago to read again (#132), the longest ago first.
    /// </summary>
    /// <param name="zone">Where the PC is, for this year: UTC if not given.</param>
    public static List<CatalogueFilm> Next(IEnumerable<CatalogueFilm> stillToSee, IReadOnlyDictionary<string, LetterboxdFacts> known,
        DateTimeOffset now, int size, TimeZoneInfo? zone = null)
    {
        var askable = stillToSee.Where(CanAsk).ToList();
        var unread = askable
            .Where(f => !IsWaiting(f, known, now))
            .OrderByDescending(f => f.ImdbScore ?? 0)
            .ThenByDescending(f => f.ImdbVotes ?? 0)
            .ThenBy(f => f.Id, StringComparer.Ordinal);
        var stale = askable
            .Where(f => IsStale(f, known, now, zone ?? TimeZoneInfo.Utc))
            .OrderBy(f => known[f.Id].LastChecked)
            .ThenBy(f => f.Id, StringComparer.Ordinal);
        return unread.Concat(stale).Take(Math.Max(size, 0)).ToList();
    }

    /// <summary>
    /// How far through all the films still to see the reading has got: "450 of 1,572". A page read once counts, however
    /// old (#132), so reading pages again never makes it go backwards.
    /// </summary>
    public static (int Done, int Total) Progress(IEnumerable<CatalogueFilm> stillToSee, IReadOnlyDictionary<string, LetterboxdFacts> known,
        DateTimeOffset now)
    {
        var askable = stillToSee.Where(CanAsk).ToList();
        return (askable.Count(f => IsAnswered(f, known, now)), askable.Count);
    }
}

/// <summary>What one batch did.</summary>
public sealed record RatingBatch(int Read, int NoPage, int Failed, bool StoppedEarly, int Done, int Total);

/// <summary>
/// Reads one batch of Discover films' Letterboxd pages (#110), politely, a pause before each, by TMDb ID where the
/// film has one (Letterboxd sends <c>/tmdb/&lt;id&gt;/</c> on to the film), else by IMDb ID. Each page gives the
/// average, the TMDb ID and the trailer; the average also goes into the film-page cache, for a film later added to
/// the watchlist. Three failures in a row stop the batch: Letterboxd is down, or checking for bots.
/// </summary>
public sealed class DiscoverRatings(LetterboxdScraper scraper, DataFolder data, FilmPageCache? pages, TimeProvider time, ILogger? log = null)
{
    public const int StopAfterFailuresInARow = 3;

    private readonly ILogger _log = log ?? NullLogger.Instance;

    public async Task<RatingBatch> ReadBatchAsync(int size, IProgress<RunProgress>? progress, CancellationToken ct)
    {
        var stillToSee = StillToSee.In(data);
        var store = new LetterboxdFactsStore(data, _log);
        var known = store.Load();
        var batch = RatingQueue.Next(stillToSee, known, time.GetUtcNow(), size, time.LocalTimeZone);
        var (done, total) = RatingQueue.Progress(stillToSee, known, time.GetUtcNow());
        if (batch.Count == 0) return new RatingBatch(0, 0, 0, false, done, total);

        progress?.Report(new RunProgress(RunStep.ReadingDiscoverRatings, done, total));
        int read = 0, noPage = 0, failed = 0, failedInARow = 0;
        try
        {
            foreach (var film in batch)
            {
                if (failedInARow >= StopAfterFailuresInARow) break;
                await Task.Delay(TimeSpan.FromMilliseconds(300), time, ct);
                var page = int.TryParse(film.TmdbId, out var tmdb)
                    ? await scraper.TryFetchFilmPageByTmdbAsync(tmdb, ct)
                    : await scraper.TryFetchFilmPageByImdbAsync(film.ImdbId!, ct);
                // Letterboxd's own TMDb ID for a film can differ from JustWatch's (One Piece Fan Letter): by IMDb ID
                // it's often found after all.
                var askedByImdb = false;
                if (page.Answered && (page.NotFound || page.Slug is null) && RatingQueue.HasBothIds(film))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(300), time, ct);
                    page = await scraper.TryFetchFilmPageByImdbAsync(film.ImdbId!, ct);
                    askedByImdb = true;
                }
                var now = time.GetUtcNow();
                // A page read before, being read again (#132): what it said stays unless the page is read anew.
                var before = known.GetValueOrDefault(film.Id) is { HasPage: true } had ? had : null;
                if (!page.Answered)
                {
                    known[film.Id] = before is not null ? before with { FailedAt = now } : new LetterboxdFacts(now, Failed: true);
                    failed++;
                    failedInARow++;
                    continue;
                }
                failedInARow = 0;
                // Letterboxd answers a TMDb film it doesn't have with a 200 "Film not found" page, not a 404: with
                // no film's own name and address on it, that's no page too.
                if (page.NotFound || page.Slug is null)
                {
                    known[film.Id] = before is not null
                        ? before with { CheckedAt = now, FailedAt = null }
                        : new LetterboxdFacts(now, NoPage: true, AskedByImdb: askedByImdb);
                    noPage++;
                }
                else
                {
                    known[film.Id] = new LetterboxdFacts(now, page.Slug, page.Rating, page.Ratings, page.TmdbId ?? film.TmdbId, page.TrailerId);
                    if (page.Slug is not null) pages?.Set(page.Slug, page.ImdbId, page.Rating, page.Ratings, now);
                    read++;
                }
                // Read again, it was already counted: the count is of films read at least once.
                if (before is null) done++;
                progress?.Report(new RunProgress(RunStep.ReadingDiscoverRatings, done, total));
            }
        }
        finally
        {
            store.Save(known);
            pages?.SaveIfChanged();
        }

        var stoppedEarly = failedInARow >= StopAfterFailuresInARow;
        if (stoppedEarly)
            _log.LogWarning("Letterboxd didn't answer three times in a row; Discover's ratings carry on next time.");
        _log.LogInformation("Discover: read {Read} Letterboxd pages ({NoPage} with none, {Failed} failed); {Done:N0} of {Total:N0} films done.",
            read, noPage, failed, done, total);
        return new RatingBatch(read, noPage, failed, stoppedEarly, done, total);
    }
}
