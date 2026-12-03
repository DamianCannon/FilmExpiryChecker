using HtmlAgilityPack;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Letterboxd;

/// <summary>One watchlist page read: its number, the films on it, and the films found so far.</summary>
public readonly record struct WatchlistPage(int Page, int FilmsOnPage, int FilmsSoFar);

/// <summary>What a quick look at a user's watchlist found, for checking a username before it's saved.</summary>
public enum WatchlistCheck
{
    /// <summary>A public watchlist with films on it.</summary>
    Found,

    /// <summary>No such user (Letterboxd answers 403 or 404).</summary>
    NoSuchUser,

    /// <summary>The user exists but no films show: the watchlist is private or empty.</summary>
    EmptyOrPrivate,

    /// <summary>Letterboxd couldn't be reached, or answered with an error.</summary>
    Unreachable,
}

public class LetterboxdScraper
{
    private readonly HttpClient _http;
    private readonly string _username;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    public LetterboxdScraper(HttpClient http, string username, ILogger? logger = null, TimeProvider? time = null)
    {
        _http = http;
        _username = username;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
    }

    public async Task<List<WatchlistFilm>> GetWatchlistAsync(
        IProgress<WatchlistPage>? progress = null, CancellationToken ct = default)
    {
        var films = new List<WatchlistFilm>();
        var page = 1;

        while (true)
        {
            // Null only when page 1 is missing (no such user, or not public); every other failure throws.
            var html = await FetchWatchlistPageAsync(page, ct);
            if (html is null) break;

            var pageFilms = ParseFilmsFromPage(html);

            if (pageFilms.Count == 0)
            {
                _logger.LogInformation("Watchlist page {Page} has no films; done.", page);
                break;
            }

            films.AddRange(pageFilms);
            progress?.Report(new WatchlistPage(page, pageFilms.Count, films.Count));

            // Check for a next page link rather than relying on film count
            if (!HasNextPage(html))
                break;

            page++;
            await Task.Delay(TimeSpan.FromMilliseconds(300), _time, ct);
        }

        return films;
    }

    /// <summary>Looks at the first page of the watchlist only, to check the username is right before saving it.</summary>
    public async Task<WatchlistCheck> CheckWatchlistAsync(CancellationToken ct = default)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.GetAsync($"https://letterboxd.com/{_username}/watchlist/page/1/", ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Checking {User}'s watchlist: {Message}", _username, ex.Message);
            return WatchlistCheck.Unreachable;
        }

        if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)
            return WatchlistCheck.NoSuchUser;
        if (!response.IsSuccessStatusCode)
            return WatchlistCheck.Unreachable;

        var html = await response.Content.ReadAsStringAsync(ct);
        return ParseFilmsFromPage(html).Count > 0 ? WatchlistCheck.Found : WatchlistCheck.EmptyOrPrivate;
    }

    private static bool HasNextPage(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        // Letterboxd pagination has a <a class="next" href="..."> link when there are more pages
        var nextLink = doc.DocumentNode
            .SelectSingleNode("//a[contains(@class,'next')]");

        return nextLink is not null;
    }
    
    public async Task<string?> FetchImdbIdAsync(string slug, CancellationToken ct = default) =>
        (await TryFetchImdbIdAsync(slug, ct)).ImdbId;

    /// <summary>
    /// The film page's IMDb ID, if it has one. <c>Answered</c> is false when the page couldn't be loaded, so a
    /// passing fault isn't remembered as "this film has no IMDb ID".
    /// </summary>
    public async Task<(bool Answered, string? ImdbId)> TryFetchImdbIdAsync(string slug, CancellationToken ct = default)
    {
        var page = await TryFetchFilmPageAsync(slug, ct);
        return (page.Answered, page.ImdbId);
    }

    /// <summary>The user's public RSS feed (latest diary entries, #54), or null if it couldn't be loaded.</summary>
    public async Task<string?> TryFetchFeedAsync(CancellationToken ct = default)
    {
        var feed = await FetchAsync($"https://letterboxd.com/{_username}/rss/", ct);
        return feed.Outcome == Fetched.Page ? feed.Html : null;
    }

    /// <summary>
    /// What the app reads from a film's Letterboxd page: its IMDb ID and its average rating (#52). The average is
    /// in the page's JSON-LD; Letterboxd leaves it out for a film with too few ratings, so it can be null.
    /// </summary>
    public Task<FilmPage> TryFetchFilmPageAsync(string slug, CancellationToken ct = default) =>
        TryFetchPageAsync($"https://letterboxd.com/film/{slug}/", ct);

    /// <summary>A film's page by its TMDB ID: Letterboxd sends <c>/tmdb/&lt;id&gt;/</c> on to the film (#58).</summary>
    public Task<FilmPage> TryFetchFilmPageByTmdbAsync(int tmdbId, CancellationToken ct = default) =>
        TryFetchPageAsync($"https://letterboxd.com/tmdb/{tmdbId}/", ct);

    /// <summary>A film's page by its IMDb ID: Letterboxd sends <c>/imdb/&lt;id&gt;/</c> on to the film, as it does for TMDB (#86).</summary>
    public Task<FilmPage> TryFetchFilmPageByImdbAsync(string imdbId, CancellationToken ct = default) =>
        TryFetchPageAsync($"https://letterboxd.com/imdb/{Uri.EscapeDataString(imdbId)}/", ct);

    private async Task<FilmPage> TryFetchPageAsync(string url, CancellationToken ct)
    {
        var page = await FetchAsync(url, ct);
        if (page.Outcome == Fetched.Failed) return new FilmPage(false, null, null, null);
        return page.Html is null ? new FilmPage(true, null, null, null) { NotFound = true } : FilmPage.Read(page.Html);
    }

    private enum Fetched { Page, Missing, Failed }

    private readonly record struct FetchResult(Fetched Outcome, string? Html, int? Status, Exception? Error);

    /// <summary>One request: the page, missing (404, or 403 as Letterboxd answers for an unknown user), or failed.</summary>
    /// <summary>Whether a page is Cloudflare's bot check ("Just a moment…") rather than Letterboxd's own.</summary>
    private static bool IsBotCheck(string html) =>
        html.Contains("challenge-platform", StringComparison.Ordinal) || html.Contains("<title>Just a moment", StringComparison.Ordinal);

    private async Task<FetchResult> FetchAsync(string url, CancellationToken ct)
    {
        try
        {
            var response = await _http.GetAsync(url, ct);
            // Cloudflare's "Just a moment…" check also answers 403. It isn't an answer about the page: remembered as
            // "no such page", a film would go without its score and IMDb ID for a month. It's a failure, tried again.
            if (response.StatusCode is System.Net.HttpStatusCode.Forbidden && IsBotCheck(await response.Content.ReadAsStringAsync(ct)))
            {
                _logger.LogWarning("{Url} answered with Cloudflare's check, not the page; it's tried again next time.", url);
                return new(Fetched.Failed, null, (int)response.StatusCode, null);
            }
            if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)
            {
                _logger.LogInformation("{Url} answered {Status}.", url, (int)response.StatusCode);
                return new(Fetched.Missing, null, (int)response.StatusCode, null);
            }
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Error fetching {Url}: {Status}", url, (int)response.StatusCode);
                return new(Fetched.Failed, null, (int)response.StatusCode, null);
            }
            return new(Fetched.Page, await response.Content.ReadAsStringAsync(ct), (int)response.StatusCode, null);
        }
        // A cancelled run must stop, not look like a missing page. A timeout still counts as a failure.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Error fetching {Url}: {Message}", url, ex.Message);
            return new(Fetched.Failed, null, null, ex);
        }
    }

    /// <summary>The pauses before trying a watchlist page again.</summary>
    private static readonly TimeSpan[] RetryAfter = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    /// <summary>
    /// A watchlist page, tried up to three times. Page 1 missing means no such user, or not public: null, an empty
    /// watchlist. Any other page that won't load fails the run, rather than silently leaving out the rest of the
    /// watchlist (#45).
    /// </summary>
    private async Task<string?> FetchWatchlistPageAsync(int page, CancellationToken ct)
    {
        var url = $"https://letterboxd.com/{_username}/watchlist/page/{page}/";
        for (var attempt = 0; ; attempt++)
        {
            var result = await FetchAsync(url, ct);
            if (result.Outcome == Fetched.Page) return result.Html;
            if (result.Outcome == Fetched.Missing && page == 1) return null;

            if (attempt < RetryAfter.Length)
            {
                _logger.LogInformation("Watchlist page {Page} didn't load; trying again.", page);
                await Task.Delay(RetryAfter[attempt], _time, ct);
                continue;
            }

            throw page == 1
                ? result.Error is not null
                    ? new RunFailedException("Couldn't reach Letterboxd. Check your internet connection and try again.", result.Error)
                    : new RunFailedException($"Letterboxd isn't working properly right now (it answered {result.Status}). Try again later.")
                : new RunFailedException(
                    $"Couldn't read all of your Letterboxd watchlist: page {page} wouldn't load. Your earlier results are kept; try again later.",
                    result.Error);
        }
    }

    private static List<WatchlistFilm> ParseFilmsFromPage(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var films = new List<WatchlistFilm>();

        // Each film is in <li class="griditem">
        // Inside is a <div class="react-component" data-component-class="LazyPoster" ...>
        var divs = doc.DocumentNode
            .SelectNodes("//li[contains(@class,'griditem')]//div[@data-component-class='LazyPoster']");

        if (divs is null)
            return films;

        foreach (var div in divs)
        {
            var slug = div.GetAttributeValue("data-item-slug", "");
            var itemName = div.GetAttributeValue("data-item-name", "");

            // data-postered-identifier is a JSON string like:
            // {"lid":"2aU2","uid":"film:51857","type":"film","typeName":"film"}
            var posteredJson = HtmlEntity.DeEntitize(
                div.GetAttributeValue("data-postered-identifier", ""));

            if (string.IsNullOrEmpty(slug) || string.IsNullOrEmpty(itemName))
                continue;

            // Parse title and year from "Trouble in Paradise (1932)"
            var (title, year) = ParseTitleAndYear(itemName);

            // Extract numeric film ID from uid "film:51857"
            var filmId = ExtractFilmId(posteredJson);

            if (string.IsNullOrEmpty(filmId))
                continue;

            films.Add(new WatchlistFilm
            {
                Title = HtmlEntity.DeEntitize(title),
                Year = year,
                Slug = slug,
                FilmId = filmId
            });
        }

        return films;
    }

    private static (string title, int? year) ParseTitleAndYear(string itemName)
    {
        // Format is "Title (Year)" e.g. "Trouble in Paradise (1932)"
        // Some films have no year e.g. "Untitled Film"
        var match = System.Text.RegularExpressions.Regex.Match(
            itemName, @"^(.+?)\s+\((\d{4})\)$");

        if (match.Success)
            return (match.Groups[1].Value, int.Parse(match.Groups[2].Value));

        return (itemName, null);
    }

    private static string ExtractFilmId(string posteredJson)
    {
        // uid is "film:51857" — we want the numeric part
        if (string.IsNullOrEmpty(posteredJson))
            return string.Empty;

        var match = System.Text.RegularExpressions.Regex.Match(
            posteredJson, @"""uid""\s*:\s*""film:(\d+)""");

        return match.Success ? match.Groups[1].Value : string.Empty;
    }
}
