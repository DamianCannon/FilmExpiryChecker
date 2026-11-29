using Bunit;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Running;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Components.Results;
using Microsoft.Extensions.DependencyInjection;

namespace FilmExpiryChecker.Tests;

/// <summary>IMDb and Letterboxd ratings and links for each film (#52).</summary>
public sealed class RatingsSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    private DataFolder Data => new(_temp.Path);

    // ── The sources, from recorded real responses ───────────────────────────────

    [Fact]
    public async Task JustWatch_gives_the_IMDb_ID_rating_and_votes_with_the_offers()
    {
        var http = new FakeHttp(_ => FakeHttp.Json(Fixture.Read("justwatch-search-high-and-low-scoring.json")));
        var client = new JustWatchClient(new HttpClient(http), "GB", new JustWatchCache(_temp.File("cache.json"), 7));

        var found = await client.LookUpAsync(new WatchlistFilm { Title = "High and Low", Year = 1963, FilmId = "1", Slug = "high-and-low" });

        Assert.Equal("tt0057565", found.Match!.ImdbId);
        Assert.Equal(8.4, found.Match.ImdbScore);
        Assert.Equal(74729, found.Match.ImdbVotes);
        Assert.Contains("scoring", http.RequestBodies.Single());
    }

    [Fact]
    public async Task The_IMDb_rating_is_cached_with_the_offers()
    {
        var path = _temp.File("cache.json");
        var http = new FakeHttp(_ => FakeHttp.Json(Fixture.Read("justwatch-search-high-and-low-scoring.json")));
        var film = new WatchlistFilm { Title = "High and Low", Year = 1963, FilmId = "1" };
        var first = new JustWatchCache(path, 7);
        await new JustWatchClient(new HttpClient(http), "GB", first).LookUpAsync(film);
        first.Save();

        var again = await new JustWatchClient(new HttpClient(http), "GB", new JustWatchCache(path, 7)).LookUpAsync(film);

        Assert.Single(http.RequestBodies);
        Assert.Equal(8.4, again.Match!.ImdbScore);
    }

    [Fact]
    public void A_Letterboxd_film_page_gives_its_average_rating_and_IMDb_ID()
    {
        var page = FilmPage.Read(Fixture.Read("letterboxd-film-high-and-low.html"));

        Assert.Equal(4.61, page.Rating);
        Assert.Equal(240326, page.Ratings);
        Assert.Equal("tt0057565", page.ImdbId);
    }

    [Fact]
    public void A_film_with_too_few_ratings_has_no_average()
    {
        var page = FilmPage.Read(Fixture.Read("letterboxd-film-the-lure-2016.html"));

        Assert.Null(page.Rating);
        Assert.Null(page.Ratings);
        Assert.Equal("tt5156940", page.ImdbId);
    }

    // ── Reading them in a refresh ───────────────────────────────────────────────

    private static AppSettings Settings() => new()
    {
        Letterboxd = { Username = "example-user" },
        JustWatch = { Region = "GB", MyServices = { "8" }, ExpiringSoonDays = 60 },
    };

    private static FakeHttp SitesWithFilmPages(Func<string, HttpResponseMessage>? filmPage = null) =>
        FakeSites.Create((request, _, _) => request.RequestUri!.AbsolutePath.StartsWith("/film/")
            ? (filmPage ?? (_ => FakeHttp.Html(Fixture.Read("letterboxd-film-high-and-low.html"))))(request.RequestUri.AbsolutePath)
            : null);

    private static int FilmPagesAsked(FakeHttp http) => http.RequestedUrls.Count(u => u.Contains("/film/"));

    [Fact]
    public async Task A_refresh_saves_each_films_Letterboxd_average_in_the_run()
    {
        await new CheckRunner(new HttpClient(SitesWithFilmPages()), Data, time: new FixedClock(Now, instantWaits: true)).RunAsync(Settings());

        var run = new RunStore(Data).Latest()!;
        Assert.All(run.Films, f => Assert.Equal(4.61, f.LetterboxdRating));
        Assert.All(run.Films, f => Assert.Equal(240326, f.LetterboxdRatings));
    }

    [Fact]
    public async Task Averages_read_in_the_last_30_days_arent_read_again_and_older_ones_are()
    {
        var first = SitesWithFilmPages();
        await new CheckRunner(new HttpClient(first), Data, time: new FixedClock(Now, instantWaits: true)).RunAsync(Settings());

        var nextWeek = SitesWithFilmPages();
        await new CheckRunner(new HttpClient(nextWeek), Data, time: new FixedClock(Now.AddDays(7), instantWaits: true)).RunAsync(Settings());
        var nextMonth = SitesWithFilmPages();
        await new CheckRunner(new HttpClient(nextMonth), Data, time: new FixedClock(Now.AddDays(31), instantWaits: true)).RunAsync(Settings());

        Assert.Equal(FakeSites.FilmIds.Length, FilmPagesAsked(first));
        Assert.Equal(0, FilmPagesAsked(nextWeek));
        Assert.Equal(FakeSites.FilmIds.Length, FilmPagesAsked(nextMonth));
    }

    [Fact]
    public async Task Letterboxd_not_answering_for_ratings_stops_asking_but_the_refresh_still_succeeds()
    {
        var http = SitesWithFilmPages(_ => throw new HttpRequestException("Connection reset."));
        var progress = new RecordedProgress<RunProgress>();

        var result = await new CheckRunner(new HttpClient(http), Data, time: new FixedClock(Now, instantWaits: true)).RunAsync(Settings(), progress);

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        var lastRatings = progress.Reports.Last(p => p.Step == RunStep.ReadingRatings);
        Assert.Equal((3, 5), (lastRatings.Done, lastRatings.Total));   // gave up after 3 failures in a row, of 5 due
        Assert.All(result.Run!.Films, f => Assert.Null(f.LetterboxdRating));
    }

    [Fact]
    public void Ratings_never_read_go_first_then_the_oldest()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var cache = new FilmPageCache(data);
        cache.Set("recent", null, 4.0, 10, Now.AddDays(-2));
        cache.Set("old", null, 3.0, 10, Now.AddDays(-40));

        Assert.True(cache.IsRatingDue("never", Now));
        Assert.True(cache.IsRatingDue("old", Now));
        Assert.False(cache.IsRatingDue("recent", Now));
        Assert.Equal(3.0, cache.Rating("old")?.Rating);   // an old average is still shown until it's read again
    }

    // ── On the page and in the CSV ──────────────────────────────────────────────

    private static SavedFilm Film(string title, double? imdb = null, double? letterboxd = null, string? imdbId = null) => new()
    {
        Film = new WatchlistFilm { Title = title, FilmId = title, Slug = title.ToLowerInvariant() },
        Offers = [new Offer { MonetizationType = "FLATRATE", Package = new OfferPackage { PackageId = 8 } }],
        Match = new TitleMatch("tm1", title, null, imdbId ?? (imdb is null ? null : "tt0000001"), imdb, imdb is null ? null : 1000),
        LetterboxdRating = letterboxd,
    };

    private static SavedRun Run(params SavedFilm[] films) => new()
    {
        RanAt = Now, MyServices = { "8" }, ExpiringSoonDays = 60,
        Services = { new Package { PackageId = 8, ClearName = "Netflix" } }, Films = films.ToList(),
    };

    private IRenderedComponent<ResultsView> View(SavedRun run)
    {
        _context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        return _context.Render<ResultsView>(p => p.Add(v => v.Run, run));
    }

    [Fact]
    public void Each_film_shows_its_IMDb_rating_as_a_link_and_its_Letterboxd_average()
    {
        var row = View(Run(Film("High and Low", imdb: 8.4, letterboxd: 4.61, imdbId: "tt0057565"))).Find(".cat3 tbody tr");

        var imdb = row.QuerySelector(".imdb a")!;
        Assert.Equal("8.4", imdb.TextContent);
        Assert.Equal("https://www.imdb.com/title/tt0057565/", imdb.GetAttribute("href"));
        Assert.Equal("IMDb: 8.4 from 1,000 votes", imdb.GetAttribute("title"));
        Assert.Equal("4.6", row.QuerySelector(".letterboxd")!.TextContent.Trim());
    }

    [Fact]
    public void A_missing_rating_shows_a_dash_with_the_IMDb_link_kept_if_there_is_one()
    {
        var rows = View(Run(Film("Unrated"), Film("Linked", imdbId: "tt1234567"))).FindAll(".cat3 tbody tr");

        Assert.Equal("–", rows[1].QuerySelector(".imdb")!.TextContent.Trim());     // "Unrated": no ID, no rating (#81)
        Assert.Equal("–", rows[1].QuerySelector(".letterboxd")!.TextContent.Trim());
        Assert.Equal("–", rows[0].QuerySelector(".imdb a")!.TextContent);          // "Linked": a link, no score
        Assert.Equal("No IMDb rating yet", rows[0].QuerySelector(".imdb a")!.GetAttribute("title"));
    }

    [Fact]
    public void The_CSV_has_rating_columns_blank_when_missing()
    {
        var results = Run(Film("Rated", imdb: 8.4, letterboxd: 4.61, imdbId: "tt0057565"), Film("Unrated")).Group(new FixedClock(Now));

        var lines = new CsvReporter().ToCsv(results, Now, TimeZoneInfo.Utc).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.EndsWith("ImdbRating,ImdbVotes,LetterboxdRating,Imdb", lines[0].Trim());
        Assert.EndsWith(",8.4,1000,4.61,https://www.imdb.com/title/tt0057565/", lines[1].Trim());
        Assert.EndsWith(",,,,", lines[2].Trim());
    }

    // ── Ordering by rating ──────────────────────────────────────────────────────

    [Fact]
    public void By_IMDb_rating_each_groups_highest_come_first_and_unrated_last_with_groups_unchanged()
    {
        var run = Run(Film("Low", imdb: 5.0), Film("None"), Film("High", imdb: 8.9));
        var gone = Film("Gone", imdb: 9.5);   // rated highest of all, but in a later group: not streaming anywhere
        gone.Offers = [];
        run.Films.Add(gone);

        var ordered = FilmOrders.Within(run.Group(new FixedClock(Now)), FilmOrder.Imdb);

        Assert.Equal(["High", "Low", "None", "Gone"], ordered.Select(r => r.Film.Title));
    }

    [Fact]
    public void By_Letterboxd_rating_the_highest_average_comes_first()
    {
        var ordered = FilmOrders.Within(Run(Film("B", letterboxd: 3.2), Film("A", letterboxd: 4.1)).Group(new FixedClock(Now)), FilmOrder.Letterboxd);

        Assert.Equal(["A", "B"], ordered.Select(r => r.Film.Title));
    }

    [Fact]
    public void Choosing_an_order_on_the_page_reorders_the_rows()
    {
        var view = View(Run(Film("Alpha", imdb: 6.0, letterboxd: 4.5), Film("Beta", imdb: 9.0, letterboxd: 3.0)));
        string[] Titles() => view.FindAll(".cat3 .title").Select(t => t.TextContent).ToArray();

        var usual = Titles();
        view.Find(".order select").Change(FilmOrder.Imdb.ToString());
        var byImdb = Titles();
        view.Find(".order select").Change(FilmOrder.Letterboxd.ToString());

        Assert.Equal(["Alpha", "Beta"], usual);
        Assert.Equal(["Beta", "Alpha"], byImdb);
        Assert.Equal(["Alpha", "Beta"], Titles());
    }
}
