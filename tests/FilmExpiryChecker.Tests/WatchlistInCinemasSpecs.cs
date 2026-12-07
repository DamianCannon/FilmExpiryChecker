using Bunit;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Components.Results;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>Watchlist films showing nearby come first, whatever their release, and are marked on Results (#87).</summary>
public sealed class WatchlistInCinemasSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    private static Screening Showing(string title, int year, DateOnly? released = null, int? tmdb = null) =>
        new("Phoenix", title, year, Now.AddDays(1).AddHours(11), "https://example.org/book", TmdbId: tmdb, Released: released ?? new DateOnly(year, 6, 1));

    private static WatchlistFilm OnWatchlist(string title, int year, string slug, string id) => new() { Title = title, Year = year, Slug = slug, FilmId = id };

    private static readonly Func<string, int?, bool> NoneSeen = (_, _) => false;

    // ── Sorting ─────────────────────────────────────────────────────────────────

    [Fact]
    public void A_new_release_on_the_watchlist_is_suggested_in_its_own_group_not_left_out_as_current()
    {
        var films = WorthSeeing.Films([Showing("Hamnet", 2026, released: new DateOnly(2026, 1, 9)), Showing("Wicked: For Good", 2026)]);
        var watchlist = new WatchlistFilms([OnWatchlist("Hamnet", 2026, "hamnet", "lb-1")]);

        var result = WorthSeeing.Sort(films, NoneSeen, 12, watchlist: watchlist);

        var hamnet = Assert.Single(result.WatchlistOrNone);
        Assert.Equal(("Hamnet", "lb-1"), (hamnet.Title, hamnet.WatchlistId));
        Assert.Equal(["Wicked: For Good"], result.Current.Select(f => f.Title));
    }

    [Fact]
    public void A_watchlist_film_already_seen_isnt_suggested()
    {
        var films = WorthSeeing.Films([Showing("Chinatown", 1974)]);

        var result = WorthSeeing.Sort(films, (t, y) => t == "Chinatown" && y == 1974, 12, watchlist: new WatchlistFilms([OnWatchlist("Chinatown", 1974, "chinatown", "lb-2")]));

        Assert.Empty(result.WatchlistOrNone);
        Assert.Single(result.Seen);
    }

    [Fact]
    public void A_film_is_found_on_the_watchlist_by_its_Letterboxd_slug_when_the_cinema_calls_it_something_else()
    {
        var film = WorthSeeing.Films([Showing("Witness for the Prosecution (35mm)", 1957, tmdb: 37257)])[0]
            with { Details = new FilmDetails("Witness for the Prosecution", "witness-for-the-prosecution", 4.4, 1000, null, null, null) };
        var watchlist = new WatchlistFilms([OnWatchlist("Witness for the Prosecution", 1958, "witness-for-the-prosecution", "lb-3")]);   // a year apart, too

        Assert.Equal("lb-3", watchlist.Match(film));
    }

    [Fact]
    public void A_film_not_on_the_watchlist_isnt_matched()
    {
        var watchlist = new WatchlistFilms([OnWatchlist("Chinatown", 1974, "chinatown", "lb-2")]);

        Assert.Null(watchlist.Match(WorthSeeing.Films([Showing("Chinatown", 1999)])[0]));   // same title, another year
    }

    // ── End to end ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_watchlist_comes_from_the_latest_refresh_and_its_films_are_looked_up_for_ratings()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        new RunStore(data).Save(new SavedRun { RanAt = Now.AddHours(-3), Username = "example-user", Region = "GB",
            Films = { new SavedFilm { Film = OnWatchlist("Hamnet", 2026, "hamnet", "lb-1") } } });
        var http = new FakeHttp(_ => FakeHttp.NotFound());
        var cinema = new ListedCinema(Showing("Hamnet", 2026, released: new DateOnly(2026, 1, 9), tmdb: 858024));

        var result = await new CinemaSuggestions(new HttpClient(http), data, new FixedClock(Now, instantWaits: true), cinemas: [cinema])
            .ReadAsync(new AppSettings { Letterboxd = { Username = "example-user" } });

        Assert.Equal(["Hamnet"], result.Films.WatchlistOrNone.Select(f => f.Title));
        Assert.Contains("https://letterboxd.com/tmdb/858024/", http.RequestedUrls);
    }

    // ── The pages ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task In_cinemas_shows_watchlist_films_first_under_their_own_heading()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var settings = new CurrentSettings(data);
        var hamnet = new CinemaFilm("Hamnet", 2026, null, 1, [Showing("Hamnet", 2026)], WatchlistId: "lb-1");
        var chinatown = new CinemaFilm("Chinatown", 1974, null, 2, [Showing("Chinatown", 1974)],
            new FilmDetails("Chinatown", "chinatown", 4.3, 1000, null, 8.2, 1000));
        var result = new CinemaSuggestionsResult(new WorthSeeingResult([chinatown], [], [], [], [], [hamnet]), []);
        var service = new CinemaService((_, _) => Task.FromResult(result), settings, new LatestResults(data), new FixedClock(Now), NullLogger<CinemaService>.Instance);
        await service.ReadAsync();
        _context.Services.AddSingleton(service);
        _context.Services.AddSingleton(settings);
        _context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        _context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));

        var page = _context.Render<FilmExpiryChecker.Web.Components.Pages.Cinemas>();

        Assert.Equal(["On your watchlist (1 film)", "Other suggestions"], page.FindAll(".cinema-group").Select(h => h.TextContent.Trim()));
        Assert.Equal(["Hamnet", "Chinatown"], page.FindAll(".cinema-film h2").Select(h => h.FirstChild!.TextContent.Trim()));
        Assert.Contains("cinema-film--watchlist", page.FindAll(".cinema-film")[0].ClassName);
        Assert.Equal("Films to suggest: 1", page.Find(".cinema-count").TextContent);   // the others, as before
    }

    [Fact]
    public async Task In_cinemas_says_it_looks_90_days_ahead_and_says_so_when_nothing_suits()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var settings = new CurrentSettings(data);
        var result = new CinemaSuggestionsResult(new WorthSeeingResult([], [], [], [], [], []), []);
        var service = new CinemaService((_, _) => Task.FromResult(result), settings, new LatestResults(data), new FixedClock(Now), NullLogger<CinemaService>.Instance);
        await service.ReadAsync();
        _context.Services.AddSingleton(service);
        _context.Services.AddSingleton(settings);
        _context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        _context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));

        var page = _context.Render<FilmExpiryChecker.Web.Components.Pages.Cinemas>();

        // Older films are planned months out (#146), so the page says how far ahead it looked.
        Assert.Contains("showing in the next 90 days at", page.Find(".page-note").TextContent);
        Assert.Equal("Nothing to suggest at times that suit in the next 90 days.", page.Find(".cinema-none").TextContent.Trim());
    }

    [Fact]
    public void On_Results_a_watchlist_film_showing_nearby_has_an_in_cinemas_badge_linking_to_In_cinemas()
    {
        var run = new SavedRun
        {
            Id = "r1", RanAt = Now, Username = "example-user", Region = "GB", ExpiringSoonDays = 60,
            Films =
            {
                new SavedFilm { Film = OnWatchlist("Hamnet", 2026, "hamnet", "lb-1"), Offers = [] },
                new SavedFilm { Film = OnWatchlist("Heat", 1995, "heat", "lb-9"), Offers = [] },
            },
        };
        _context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));

        var view = _context.Render<ResultsView>(p => p.Add(v => v.Run, run).Add(v => v.InCinemas, new HashSet<string> { "lb-1" }));

        var badge = Assert.Single(view.FindAll(".badge.in-cinemas"));
        Assert.Equal(("in cinemas", "cinemas"), (badge.TextContent, badge.GetAttribute("href")));
        Assert.Contains("Hamnet", badge.ParentElement!.TextContent);
    }
}
