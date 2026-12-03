using Bunit;
using FilmExpiryChecker.Discover;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Discover;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using DiscoverPage = FilmExpiryChecker.Web.Components.Pages.Discover;

namespace FilmExpiryChecker.Tests;

/// <summary>The Discover page (#112): one card per unseen film, best first, with filters, Skip and the watchlist mark.</summary>
public sealed class DiscoverPageSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly TempFolder _temp = new();
    private readonly DataFolder _data;
    private readonly CurrentSettings _current;

    public DiscoverPageSpecs()
    {
        _data = new DataFolder(_temp.Path);
        _data.Prepare([]);
        _current = new CurrentSettings(_data);
        var settings = _current.Load();
        settings.Letterboxd.Username = "example-user";
        settings.JustWatch.MyServices = ["8", "9"];
        settings.JustWatch.ExpiringSoonDays = 14;
        _current.Save(settings);
        SaveRun();
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>The latest run: it names the services, and its JustWatch matches say which films are on the watchlist.</summary>
    private void SaveRun(params (string Title, string JustWatchId)[] watchlist) =>
        new RunStore(_data).Save(new SavedRun
        {
            RanAt = Now, Username = "example-user", Region = "GB", ExpiringSoonDays = 14, MyServices = ["8", "9"],
            Services = [new Package { PackageId = 8, ClearName = "Netflix" }, new Package { PackageId = 9, ClearName = "Amazon Prime Video" }],
            Films = watchlist.Select((w, i) => new SavedFilm
            {
                Film = new WatchlistFilm { Title = w.Title, FilmId = $"{i + 1}", Slug = $"slug-{i}" },
                Offers = [],
                Match = new TitleMatch(w.JustWatchId, w.Title, null, null, null, null),
            }).ToList(),
        });

    private void SaveCatalogue(params CatalogueFilm[] films) =>
        new CatalogueStore(_data).Save(new Catalogue
        {
            Format = Catalogue.CurrentFormat, FetchedAt = Now, Region = "GB", Services = ["8", "9"], MinImdbVotes = 5000, Films = films.ToList(),
        });

    private static CatalogueFilm Film(string id, string title, double imdb = 7.0, int runtime = 100, int[]? services = null) =>
        new()
        {
            Id = id, Title = title, Year = 2000, ImdbScore = imdb, ImdbVotes = 10_000, Runtime = runtime,
            Services = (services ?? [8]).ToList(), Genres = ["drm"], Synopsis = $"About {title}.",
        };

    /// <summary>A fresh page, as on opening it again (or after a restart: nothing is kept but the data folder).</summary>
    private BunitContext Context()
    {
        var context = new BunitContext();
        var latest = new LatestResults(_data);
        var clock = new FixedClock(Now);
        context.Services.AddSingleton(_data);
        context.Services.AddSingleton(_current);
        context.Services.AddSingleton(latest);
        context.Services.AddSingleton<TimeProvider>(clock);
        context.Services.AddSingleton(new DiscoverSource(_data, latest, _current, clock, NullLogger<DiscoverSource>.Instance));
        context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));
        return context;
    }

    private static IReadOnlyList<string> Titles(IRenderedComponent<DiscoverPage> page) =>
        page.FindAll(".film-card h2 a").Select(a => a.TextContent).ToList();

    private static AngleSharp.Dom.IElement Card(IRenderedComponent<DiscoverPage> page, string id) =>
        page.Find($".film-card[data-film='{id}']");

    // ── Each film ──────────────────────────────────────────────────────────────

    [Fact]
    public void Each_film_shows_its_genres_synopsis_and_running_time()
    {
        var film = Film("tm1", "Heat", runtime: 170);
        film.Genres = ["act", "crm", "drm"];
        film.Synopsis = "A thief and a detective.";
        SaveCatalogue(film);

        using var context = Context();
        var card = Card(context.Render<DiscoverPage>(), "tm1");

        Assert.Equal(("Action & Adventure · Crime · Drama", "A thief and a detective.", "2h 50m"),
            (card.QuerySelector(".genres")!.TextContent, card.QuerySelector(".synopsis")!.TextContent, card.QuerySelector(".runtime")!.TextContent));
    }

    [Fact]
    public void The_best_film_comes_first_by_the_blended_score()
    {
        SaveCatalogue(Film("tm1", "Rated", imdb: 8.0), Film("tm2", "Unrated", imdb: 7.8));
        new LetterboxdFactsStore(_data).Save(new() { ["tm1"] = new LetterboxdFacts(Now, "rated", 3.5) });

        using var context = Context();
        var page = context.Render<DiscoverPage>();

        Assert.Equal(("Unrated Rated", "7.5"), (string.Join(" ", Titles(page)), Card(page, "tm1").QuerySelector(".score")!.TextContent));
    }

    [Fact]
    public void A_film_already_seen_isnt_shown()
    {
        SaveCatalogue(Film("tm1", "Heat"), Film("tm2", "Ronin"));
        new SeenFilmStore(_data).AddFromFeed([new SeenFilm("Heat", 2000)], "example-user", Now);

        using var context = Context();

        Assert.Equal(["Ronin"], Titles(context.Render<DiscoverPage>()));
    }

    // ── Trailer ────────────────────────────────────────────────────────────────

    [Fact]
    public void Trailer_shows_only_when_there_is_one_and_opens_youtubes_watch_page_in_a_new_tab()
    {
        SaveCatalogue(Film("tm1", "With"), Film("tm2", "Without"));
        new LetterboxdFactsStore(_data).Save(new()
        {
            ["tm1"] = new LetterboxdFacts(Now, "with", 4.0, TrailerId: "dfeUzm6KF4g"),
            ["tm2"] = new LetterboxdFacts(Now, "without", 4.0),
        });

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        var trailer = Card(page, "tm1").QuerySelector("a.trailer")!;

        Assert.Equal(("https://www.youtube.com/watch?v=dfeUzm6KF4g", "_blank", true),
            (trailer.GetAttribute("href"), trailer.GetAttribute("target"), Card(page, "tm2").QuerySelector("a.trailer") is null));
    }

    // ── One card per film, and the watchlist ───────────────────────────────────

    [Fact]
    public void A_film_on_two_of_your_services_is_one_card_naming_both()
    {
        SaveCatalogue(Film("tm1", "Heat", services: [8, 9]));

        using var context = Context();
        var page = context.Render<DiscoverPage>();

        Assert.Equal((1, "Netflix|Amazon Prime Video"),
            (page.FindAll(".film-card").Count, string.Join("|", Card(page, "tm1").QuerySelectorAll(".service").Select(s => s.TextContent))));
    }

    [Fact]
    public void A_watchlist_film_is_marked_by_justwatch_id_even_when_the_titles_differ_and_another_isnt()
    {
        SaveRun(("Prestige, The", "tm22747"));
        SaveCatalogue(Film("tm22747", "The Prestige"), Film("tm1", "Heat"));

        using var context = Context();
        var page = context.Render<DiscoverPage>();

        Assert.Equal(("On your watchlist", true),
            (Card(page, "tm22747").QuerySelector(".on-watchlist")?.TextContent, Card(page, "tm1").QuerySelector(".on-watchlist") is null));
    }

    // ── Leaving dates, from a recorded catalogue page ──────────────────────────

    private async Task SaveRecordedCatalogue()
    {
        var http = new FakeHttp(_ => FakeHttp.Json(Fixture.Read("justwatch-catalogue-with-offers.json")));
        var client = new JustWatchClient(new HttpClient(http), "GB", new JustWatchCache(_temp.File("jw.json"), 7),
            time: new FixedClock(Now, instantWaits: true));
        var catalogue = await client.GetCatalogueAsync(
            [new Package { PackageId = 8, ShortName = "nfx", ClearName = "Netflix" }, new Package { PackageId = 9, ShortName = "amp", ClearName = "Amazon Prime Video" }],
            5000);
        catalogue.FetchedAt = Now;
        catalogue.Services = ["8", "9"];
        new CatalogueStore(_data).Save(catalogue);
    }

    [Fact]
    public async Task From_a_recorded_page_a_leaving_date_shows_beside_its_service_and_within_the_leaving_soon_days_is_highlighted()
    {
        await SaveRecordedCatalogue();

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        var prestige = Card(page, "tm22747");
        var fightClub = Card(page, "tm42409");

        // 10 Dec is 7 days away, within the 14 leaving-soon days; 24 Dec is 21 days away, beyond them.
        Assert.Equal(("Netflix · leaves 10 Dec", true, "Amazon Prime Video · leaves 24 Dec", false, false),
            (prestige.QuerySelector(".service--leaving")?.TextContent, prestige.ClassList.Contains("film-card--leaving"),
             fightClub.QuerySelectorAll(".service").Last().TextContent, fightClub.QuerySelector(".service--leaving") is not null,
             fightClub.ClassList.Contains("film-card--leaving")));
    }

    [Fact]
    public async Task A_film_with_no_leaving_date_shows_its_services_with_no_date()
    {
        await SaveRecordedCatalogue();

        using var context = Context();
        var spiritedAway = Card(context.Render<DiscoverPage>(), "tm48297");

        Assert.Equal("Netflix|Amazon Prime Video", string.Join("|", spiritedAway.QuerySelectorAll(".service").Select(s => s.TextContent)));
    }

    // ── Filters ────────────────────────────────────────────────────────────────

    [Fact]
    public void The_service_filter_narrows_the_list_and_is_remembered()
    {
        SaveCatalogue(Film("tm1", "On Netflix", services: [8]), Film("tm2", "On Prime", services: [9]));

        using (var first = Context())
        {
            var page = first.Render<DiscoverPage>();
            page.Find("#discover-service").Change("9");
            Assert.Equal(["On Prime"], Titles(page));
        }

        using var again = Context();
        Assert.Equal(["On Prime"], Titles(again.Render<DiscoverPage>()));
    }

    [Fact]
    public void The_running_time_filter_narrows_the_list_and_is_remembered()
    {
        SaveCatalogue(Film("tm1", "Short", runtime: 88), Film("tm2", "Long", runtime: 170));

        using (var first = Context())
        {
            var page = first.Render<DiscoverPage>();
            page.Find("#discover-minutes").Change("90");
            Assert.Equal(["Short"], Titles(page));
        }

        using var again = Context();
        Assert.Equal(["Short"], Titles(again.Render<DiscoverPage>()));
    }

    [Fact]
    public void The_score_filter_narrows_the_list_and_is_remembered()
    {
        SaveCatalogue(Film("tm1", "Good", imdb: 7.6), Film("tm2", "Fair", imdb: 6.4));

        using (var first = Context())
        {
            var page = first.Render<DiscoverPage>();
            page.Find("#discover-score").Change("7.5");
            Assert.Equal(["Good"], Titles(page));
        }

        using var again = Context();
        Assert.Equal(["Good"], Titles(again.Render<DiscoverPage>()));
    }

    [Fact]
    public void A_remembered_service_that_isnt_yours_any_more_shows_every_film()
    {
        SaveCatalogue(Film("tm1", "On Netflix", services: [8]), Film("tm2", "On Prime", services: [9]));
        _current.Remember(d => d.DiscoverService = 337);

        using var context = Context();

        Assert.Equal(2, Titles(context.Render<DiscoverPage>()).Count);
    }

    // ── Skip ───────────────────────────────────────────────────────────────────

    [Fact]
    public void Skip_hides_the_film_for_good_and_bring_back_undoes_it()
    {
        SaveCatalogue(Film("tm1", "Heat"), Film("tm2", "Ronin"));

        using (var first = Context())
        {
            var page = first.Render<DiscoverPage>();
            Card(page, "tm1").QuerySelector("button.skip")!.Click();
            Assert.Equal(["Ronin"], Titles(page));
        }

        using var afterRestart = Context();
        var again = afterRestart.Render<DiscoverPage>();
        Assert.Equal(["Ronin"], Titles(again));
        Assert.Contains("Heat (2000)", again.Find(".skipped li").TextContent);

        again.Find(".skipped button.bring-back").Click();

        Assert.Equal(["Heat", "Ronin"], Titles(again).Order().ToList());
    }

    // ── Many films ─────────────────────────────────────────────────────────────

    [Fact]
    public void A_long_list_shows_a_page_at_a_time()
    {
        SaveCatalogue(Enumerable.Range(1, DiscoverPage.PageSize + 5).Select(i => Film($"tm{i}", $"Film {i}", imdb: 5 + i / 100.0)).ToArray());

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        var before = page.FindAll(".film-card").Count;
        page.Find(".show-more button").Click();

        Assert.Equal((DiscoverPage.PageSize, DiscoverPage.PageSize + 5), (before, page.FindAll(".film-card").Count));
    }

    [Fact]
    public void With_no_catalogue_yet_it_says_the_next_refresh_lists_them()
    {
        using var context = Context();

        Assert.Contains("next refresh", context.Render<DiscoverPage>().Find(".discover-none").TextContent);
    }
}
