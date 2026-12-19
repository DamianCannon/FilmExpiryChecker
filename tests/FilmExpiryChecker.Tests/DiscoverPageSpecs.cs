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

/// <summary>The Discover page (#112): one card per unseen film, best first, with filters, Never and Not Now, and the watchlist mark.</summary>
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
    private BunitContext Context(DateTimeOffset? at = null)
    {
        var context = new BunitContext();
        var latest = new LatestResults(_data);
        var clock = new FixedClock(at ?? Now);
        context.Services.AddSingleton(_data);
        context.Services.AddSingleton(_current);
        context.Services.AddSingleton(latest);
        context.Services.AddSingleton<TimeProvider>(clock);
        context.Services.AddSingleton(new DiscoverSource(_data, latest, _current, clock, NullLogger<DiscoverSource>.Instance));
        context.Services.AddSingleton(new DiscoverActions(_data, clock, NullLogger<DiscoverActions>.Instance));
        context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));
        return context;
    }

    private static IReadOnlyList<string> Titles(IRenderedComponent<DiscoverPage> page) =>
        page.FindAll(".film-card h2 a").Select(a => a.TextContent).ToList();

    /// <summary>The bar's counts, as shown: "Films: 4 | Ranked: 66%".</summary>
    private static string Count(IRenderedComponent<DiscoverPage> page) =>
        string.Join(" | ", page.FindAll(".discover-count .stat").Select(s => s.TextContent.Trim()));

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
            (card.QuerySelector(".genres")!.TextContent, card.QuerySelector(".synopsis > p")!.TextContent, card.QuerySelector(".runtime")!.TextContent));
    }

    [Fact]
    public void The_best_film_comes_first_by_the_blended_score()
    {
        SaveCatalogue(Film("tm1", "Rated", imdb: 8.0), Film("tm2", "Unrated", imdb: 7.8));
        new LetterboxdFactsStore(_data).Save(new() { ["tm1"] = new LetterboxdFacts(Now, "rated", 3.5) });

        using var context = Context();
        var page = context.Render<DiscoverPage>();

        Assert.Equal(("Unrated Rated", "7.5"), (string.Join(" ", Titles(page)), Card(page, "tm1").QuerySelector(".score-value")!.TextContent));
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

    // ── Links (#124) ───────────────────────────────────────────────────────────

    private static string LetterboxdHref(IRenderedComponent<DiscoverPage> page, string id) =>
        Card(page, id).QuerySelector("a.rating-letterboxd")!.GetAttribute("href")!;

    [Fact]
    public void The_letterboxd_rating_links_to_the_films_page_when_the_slug_is_known()
    {
        SaveCatalogue(Film("tm1", "Heat"));
        new LetterboxdFactsStore(_data).Save(new() { ["tm1"] = new LetterboxdFacts(Now, "heat-1995", 4.1) });

        using var context = Context();

        Assert.Equal("https://letterboxd.com/film/heat-1995/", LetterboxdHref(context.Render<DiscoverPage>(), "tm1"));
    }

    [Fact]
    public void With_no_slug_the_letterboxd_rating_links_by_tmdb_id_else_by_imdb_id_even_before_it_has_been_read()
    {
        var byTmdb = Film("tm1", "Heat");
        byTmdb.TmdbId = "949";
        byTmdb.ImdbId = "tt0113277";
        var byImdb = Film("tm2", "Ronin");
        byImdb.ImdbId = "tt0122690";
        SaveCatalogue(byTmdb, byImdb);

        using var context = Context();
        var page = context.Render<DiscoverPage>();

        Assert.Equal(("https://letterboxd.com/tmdb/949/", "https://letterboxd.com/imdb/tt0122690/", "Letterboxd –"),
            (LetterboxdHref(page, "tm1"), LetterboxdHref(page, "tm2"), Card(page, "tm2").QuerySelector("a.rating-letterboxd")!.TextContent));
    }

    [Fact]
    public void With_no_ids_the_letterboxd_rating_searches_for_the_title_encoded()
    {
        SaveCatalogue(Film("tm1", "Amélie & Co?"));

        using var context = Context();

        Assert.Equal("https://letterboxd.com/search/films/Am%C3%A9lie%20%26%20Co%3F/", LetterboxdHref(context.Render<DiscoverPage>(), "tm1"));
    }

    [Fact]
    public async Task The_title_opens_the_film_on_its_first_service_and_each_service_name_links_to_its_own_page_in_a_new_tab()
    {
        await SaveRecordedCatalogue();

        using var context = Context();
        var fightClub = Card(context.Render<DiscoverPage>(), "tm42409");
        var title = fightClub.QuerySelector("h2 a")!;
        var services = fightClub.QuerySelectorAll("a.service");
        var letterboxd = fightClub.QuerySelector("a.rating-letterboxd")!;

        Assert.Equal(
            ("https://www.netflix.com/title/26004747",
             "Netflix=https://www.netflix.com/title/26004747 | Amazon Prime Video · leaves 24 Dec=https://watch.amazon.co.uk/detail?gti=amzn1.dv.gti.84aa074e-d217-477f-9242-3e62c961c14b",
             "_blank noopener", "_blank noopener", "_blank noopener"),
            (title.GetAttribute("href"),
             string.Join(" | ", services.Select(s => $"{s.TextContent}={s.GetAttribute("href")}")),
             $"{title.GetAttribute("target")} {title.GetAttribute("rel")}",
             string.Join(",", services.Select(s => $"{s.GetAttribute("target")} {s.GetAttribute("rel")}").Distinct()),
             $"{letterboxd.GetAttribute("target")} {letterboxd.GetAttribute("rel")}"));
    }

    [Fact]
    public void A_film_with_no_service_page_has_its_title_link_to_justwatch_and_its_services_unlinked()
    {
        var film = Film("tm1", "Heat");
        film.Path = "/uk/movie/heat";
        SaveCatalogue(film);

        using var context = Context();
        var card = Card(context.Render<DiscoverPage>(), "tm1");

        Assert.Equal(("https://www.justwatch.com/uk/movie/heat", 0, 1),
            (card.QuerySelector("h2 a")!.GetAttribute("href"), card.QuerySelectorAll("a.service").Length, card.QuerySelectorAll("span.service").Length));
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

        Assert.Equal(("★ Watchlist", true),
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

    // ── Never and Not Now (#121) ───────────────────────────────────────────────

    [Fact]
    public void Each_card_has_never_and_not_now_and_no_skip()
    {
        SaveCatalogue(Film("tm1", "Heat"));

        using var context = Context();
        var card = Card(context.Render<DiscoverPage>(), "tm1");

        Assert.Equal(("Never", "Not now", 0),
            (card.QuerySelector("button.never")?.TextContent, card.QuerySelector("button.not-now")?.TextContent,
             card.QuerySelectorAll("button").Count(b => b.TextContent.Trim() == "Skip")));
    }

    [Fact]
    public void Never_hides_the_film_for_good_and_bring_back_undoes_it()
    {
        SaveCatalogue(Film("tm1", "Heat"), Film("tm2", "Ronin"));

        using (var first = Context())
        {
            var page = first.Render<DiscoverPage>();
            Card(page, "tm1").QuerySelector("button.never")!.Click();
            Assert.Equal(["Ronin"], Titles(page));
        }

        using var afterRestart = Context(Now.AddYears(1));
        var again = afterRestart.Render<DiscoverPage>();
        Assert.Equal(["Ronin"], Titles(again));
        Assert.Contains("Heat (2000)", again.Find(".skipped li").TextContent);

        again.Find(".skipped button.bring-back").Click();

        Assert.Equal(["Heat", "Ronin"], Titles(again).Order().ToList());
    }

    [Fact]
    public void A_film_marked_never_and_then_logged_on_letterboxd_leaves_the_never_list()
    {
        SaveCatalogue(Film("tm1", "Heat"), Film("tm2", "Ronin"), Film("tm3", "Thief"));
        new SkippedFilmStore(_data).Skip(Film("tm1", "Heat"), Now);
        new SkippedFilmStore(_data).Skip(Film("tm2", "Ronin"), Now);
        new SeenFilmStore(_data).AddFromFeed([new SeenFilm("Heat", 2000)], "example-user", Now);

        using var context = Context();
        var page = context.Render<DiscoverPage>();

        Assert.Equal(("Thief", "Skipped (1)", "Ronin (2000)"),
            (string.Join(" | ", Titles(page)), page.Find(".skipped summary").TextContent,
             string.Join(" | ", page.FindAll(".skipped li").Select(li => li.TextContent.Replace("Bring back", "").Trim()))));
    }

    [Fact]
    public void A_logged_film_no_longer_on_a_service_leaves_the_never_list_too()
    {
        SaveCatalogue(Film("tm2", "Ronin"));
        File.WriteAllText(_data.SkippedFilmsFile, """[{"Id":"tm9","Title":"Paris, Texas","Year":1984,"SkippedAt":"2026-12-01T10:00:00+00:00"}]""");
        new SeenFilmStore(_data).AddFromFeed([new SeenFilm("Paris, Texas", 1984)], "example-user", Now);

        using var context = Context();

        Assert.Empty(context.Render<DiscoverPage>().FindAll(".skipped"));
    }

    [Fact]
    public void A_film_skipped_before_never_existed_is_still_hidden()
    {
        SaveCatalogue(Film("tm1", "Heat"), Film("tm2", "Ronin"));
        // As #112's Skip saved it.
        File.WriteAllText(_data.SkippedFilmsFile, """[{"Id":"tm1","Title":"Heat","Year":2000,"SkippedAt":"2026-12-01T10:00:00+00:00"}]""");

        using var context = Context();

        Assert.Equal(["Ronin"], Titles(context.Render<DiscoverPage>()));
    }

    [Fact]
    public void Not_now_hides_the_film_through_a_restart_and_lists_the_day_it_comes_back()
    {
        SaveCatalogue(Film("tm1", "Heat"), Film("tm2", "Ronin"));

        using (var first = Context())
        {
            var page = first.Render<DiscoverPage>();
            Card(page, "tm1").QuerySelector("button.not-now")!.Click();
            Assert.Equal(["Ronin"], Titles(page));
        }

        using var afterRestart = Context(Now.AddDays(6));
        var again = afterRestart.Render<DiscoverPage>();
        var listed = again.Find(".not-now-list li").TextContent;

        Assert.Equal(("Ronin", true, true, 0),
            (string.Join(" ", Titles(again)), listed.Contains("Heat (2000)"), listed.Contains("back Thu 10 Dec"), again.FindAll(".skipped").Count));
    }

    [Fact]
    public void A_film_put_off_comes_back_by_itself_seven_days_later()
    {
        SaveCatalogue(Film("tm1", "Heat"), Film("tm2", "Ronin"));
        new NotNowFilmStore(_data).PutOff(Film("tm1", "Heat"), Now);

        using var context = Context(Now.AddDays(7));
        var page = context.Render<DiscoverPage>();

        Assert.Equal(("Heat Ronin", 0), (string.Join(" ", Titles(page).Order()), page.FindAll(".not-now-list").Count));
    }

    [Fact]
    public void Bring_back_shows_a_film_put_off_at_once()
    {
        SaveCatalogue(Film("tm1", "Heat"), Film("tm2", "Ronin"));
        new NotNowFilmStore(_data).PutOff(Film("tm1", "Heat"), Now);

        using var context = Context(Now.AddDays(1));
        var page = context.Render<DiscoverPage>();
        page.Find(".not-now-list button.bring-back").Click();

        Assert.Equal(["Heat", "Ronin"], Titles(page).Order().ToList());
    }

    [Fact]
    public void A_film_put_off_that_starts_leaving_soon_is_back_early_and_not_listed_as_put_off()
    {
        var leaving = Film("tm1", "Heat");
        leaving.Leaving[8] = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);   // 9 days from Now, within 14
        SaveCatalogue(leaving, Film("tm2", "Ronin"));
        new NotNowFilmStore(_data).PutOff(leaving, Now);

        using var context = Context(Now.AddDays(1));
        var page = context.Render<DiscoverPage>();

        Assert.Equal(("Heat Ronin", 0), (string.Join(" ", Titles(page).Order()), page.FindAll(".not-now-list").Count));
    }
    // ── SP and LP (#123) ───────────────────────────────────────────────────────

    private static string Pressed(IRenderedComponent<DiscoverPage> page) =>
        $"SP:{page.Find("#discover-sp").GetAttribute("aria-pressed")} LP:{page.Find("#discover-lp").GetAttribute("aria-pressed")}";

    [Fact]
    public void Both_start_lit_and_turning_off_lp_leaves_the_short_films()
    {
        SaveCatalogue(Film("tm1", "Short", runtime: 20), Film("tm2", "Feature", runtime: 100));

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        var before = (Pressed(page), string.Join(" ", Titles(page).Order()));
        page.Find("#discover-lp").Click();

        Assert.Equal((("SP:true LP:true", "Feature Short"), "SP:true LP:false", "Short"),
            (before, Pressed(page), string.Join(" ", Titles(page))));
    }

    [Theory]
    [InlineData("sp", "lp", "SP:false LP:true", "Feature")]
    [InlineData("lp", "sp", "SP:true LP:false", "Short")]
    public void Clicking_the_only_lit_button_leaves_it_lit(string off, string onlyLit, string pressed, string shown)
    {
        SaveCatalogue(Film("tm1", "Short", runtime: 20), Film("tm2", "Feature", runtime: 100));

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        page.Find($"#discover-{off}").Click();
        page.Find($"#discover-{onlyLit}").Click();

        Assert.Equal((pressed, shown), (Pressed(page), string.Join(" ", Titles(page))));
    }

    [Theory]
    [InlineData("sp", "SP:false LP:true", "Feature")]
    [InlineData("lp", "SP:true LP:false", "Short")]
    public void The_sp_and_lp_choice_is_remembered(string off, string pressed, string shown)
    {
        SaveCatalogue(Film("tm1", "Short", runtime: 20), Film("tm2", "Feature", runtime: 100));

        using (var first = Context())
            first.Render<DiscoverPage>().Find($"#discover-{off}").Click();

        using var again = Context();
        var page = again.Render<DiscoverPage>();
        Assert.Equal((pressed, shown), (Pressed(page), string.Join(" ", Titles(page))));
    }
    [Fact]
    public void A_settings_file_with_both_off_shows_both_lit()
    {
        SaveCatalogue(Film("tm1", "Short", runtime: 20), Film("tm2", "Feature", runtime: 100));
        _current.Remember(d => { d.DiscoverHideShorts = true; d.DiscoverHideFeatures = true; });

        using var context = Context();
        var page = context.Render<DiscoverPage>();

        Assert.Equal(("SP:true LP:true", 2), (Pressed(page), Titles(page).Count));
    }

    // ── Pinned (#122) ──────────────────────────────────────────────────────────

    [Fact]
    public void Pin_puts_a_film_at_the_top_marked_pinned_through_a_restart_and_unpin_puts_it_back()
    {
        SaveCatalogue(Film("tm1", "Best", imdb: 9.0), Film("tm2", "Fair", imdb: 6.0));

        using (var first = Context())
        {
            var page = first.Render<DiscoverPage>();
            Card(page, "tm2").QuerySelector("button.score")!.Click();
            Assert.Equal("Fair Best", string.Join(" ", Titles(page)));
        }

        using var afterRestart = Context();
        var again = afterRestart.Render<DiscoverPage>();
        var pinned = Card(again, "tm2").QuerySelector("button.score")!;
        var marked = (string.Join(" ", Titles(again)), pinned.GetAttribute("aria-pressed"), pinned.GetAttribute("aria-label"),
            Card(again, "tm1").QuerySelector("button.score")!.GetAttribute("aria-pressed"));

        pinned.Click();

        Assert.Equal((("Fair Best", "true", "6.0, unpin Fair", "false"), "Best Fair"), (marked, string.Join(" ", Titles(again))));
    }

    [Fact]
    public void There_is_no_pin_button_or_pinned_badge_besides_the_score()
    {
        SaveCatalogue(Film("tm1", "Heat"));
        new PinnedFilmStore(_data).Pin(Film("tm1", "Heat"), Now);

        using var context = Context();
        var card = Card(context.Render<DiscoverPage>(), "tm1");

        Assert.Equal(("Not now Never", 0),
            (string.Join(" ", card.QuerySelectorAll(".card-actions button").Select(b => b.TextContent)), card.QuerySelectorAll(".pinned, .badge").Length));
    }

    [Fact]
    public void Each_cards_edge_says_leaving_else_pinned_else_watchlist_else_nothing()
    {
        SaveRun(("Heat", "tm1"), ("Ronin", "tm2"));
        var leaving = Film("tm2", "Ronin");
        leaving.Leaving[8] = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);   // 9 days from Now, within 14
        SaveCatalogue(Film("tm1", "Heat"), leaving, Film("tm3", "Pinned"), Film("tm4", "Plain"));
        new PinnedFilmStore(_data).Pin(Film("tm2", "Ronin"), Now);
        new PinnedFilmStore(_data).Pin(Film("tm3", "Pinned"), Now);

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        string Edge(string id) => Card(page, id).ClassList.Single(c => c.StartsWith("film-card--", StringComparison.Ordinal))["film-card--".Length..];

        Assert.Equal("watchlist leaving pinned plain", string.Join(" ", new[] { "tm1", "tm2", "tm3", "tm4" }.Select(Edge)));
    }

    // ── Services unticked since the last refresh (#131) ────────────────────────

    private void Tick(params string[] services)
    {
        var settings = _current.Load();
        settings.JustWatch.MyServices = services.ToList();
        _current.Save(settings);
    }

    private static string ServicesOn(IRenderedComponent<DiscoverPage> page, string id) =>
        string.Join(", ", Card(page, id).QuerySelectorAll(".service").Select(s => s.TextContent));

    [Fact]
    public void A_film_only_on_an_unticked_service_has_no_card_and_one_also_on_a_ticked_one_shows_only_that()
    {
        SaveCatalogue(Film("tm1", "Both", services: [8, 9]), Film("tm2", "Prime only", services: [9]), Film("tm3", "Netflix only"));
        Tick("8");

        using var context = Context();
        var page = context.Render<DiscoverPage>();

        Assert.Equal(("Both Netflix only", "Netflix"), (string.Join(" ", Titles(page).Order()), ServicesOn(page, "tm1")));
    }

    [Fact]
    public void The_service_filter_lists_only_the_ticked_services()
    {
        SaveCatalogue(Film("tm1", "Both", services: [8, 9]), Film("tm2", "Prime only", services: [9]));
        Tick("8");

        using var context = Context();
        var options = context.Render<DiscoverPage>().FindAll("#discover-service option").Select(o => o.TextContent);

        Assert.Equal(["All services", "Netflix"], options);
    }

    [Fact]
    public void Unticking_then_ticking_a_service_again_without_a_refresh_brings_its_films_back_as_they_were()
    {
        SaveCatalogue(Film("tm1", "Netflix only"), Film("tm2", "Prime only", imdb: 6.0, services: [9]));
        new PinnedFilmStore(_data).Pin(Film("tm2", "Prime only", services: [9]), Now);
        new LetterboxdFactsStore(_data).Save(new() { ["tm2"] = new LetterboxdFacts(Now, "prime-only", 4.0) });
        Tick("8");
        Tick("8", "9");

        using var context = Context();
        var card = Card(context.Render<DiscoverPage>(), "tm2");

        Assert.Equal(("true", "7.0"), (card.QuerySelector("button.score")!.GetAttribute("aria-pressed"), card.QuerySelector(".score-value")!.TextContent));
    }

    [Fact]
    public void An_open_page_drops_an_unticked_services_films_as_soon_as_settings_are_saved()
    {
        SaveCatalogue(Film("tm1", "Netflix only"), Film("tm2", "Prime only", services: [9]));

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        var before = string.Join(" ", Titles(page).Order());
        Tick("8");

        page.WaitForAssertion(() => Assert.Equal(("Netflix only Prime only", "Netflix only"), (before, string.Join(" ", Titles(page)))));
    }

    // ── The same words and colours as the phone (#135) ─────────────────────────

    [Fact]
    public void The_desktop_says_the_same_filter_choices_and_actions_as_the_phone()
    {
        SaveCatalogue(Film("tm1", "Heat"));

        using var context = Context();
        var page = context.Render<DiscoverPage>();

        Assert.Equal((DiscoverPageSpecsWords.Minutes, DiscoverPageSpecsWords.Scores, DiscoverPageSpecsWords.Actions, DiscoverPageSpecsWords.Only),
            (string.Join(" | ", page.FindAll("#discover-minutes option").Select(o => o.TextContent)),
             string.Join(" | ", page.FindAll("#discover-score option").Select(o => o.TextContent)),
             string.Join(" | ", Card(page, "tm1").QuerySelectorAll(".card-actions button").Select(b => b.TextContent)),
             page.Find("#discover-pinned").TextContent + " | " + page.Find("#discover-leaving").TextContent));
    }

    [Fact]
    public void A_watchlist_film_that_is_leaving_has_the_red_edge_and_still_the_watchlist_tag()
    {
        SaveRun(("Ronin", "tm1"));
        var leaving = Film("tm1", "Ronin");
        leaving.Leaving[8] = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
        SaveCatalogue(leaving);

        using var context = Context();
        var card = Card(context.Render<DiscoverPage>(), "tm1");

        var tag = card.QuerySelector(".on-watchlist");

        Assert.Equal((true, "★ Watchlist", false),
            (card.ClassList.Contains("film-card--leaving"), tag?.TextContent, tag?.ClassList.Contains("visually-hidden") ?? true));
    }

    // ── Undo, and the whole synopsis (#138) ────────────────────────────────────

    [Theory]
    [InlineData("never", "Never")]
    [InlineData("not-now", "Not now")]
    public void Hiding_a_film_offers_undo_naming_it_and_undo_brings_it_back(string button, string said)
    {
        SaveCatalogue(Film("tm1", "Heat", imdb: 8.0), Film("tm2", "Ronin", imdb: 7.0));

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        Card(page, "tm1").QuerySelector($"button.{button}")!.Click();
        var offered = (page.Find(".undo span").TextContent, string.Join(" ", Titles(page)));
        page.Find(".undo-button").Click();

        Assert.Equal(($"{said}: Heat (2000)", "Ronin", "Heat Ronin", 0),
            (offered.Item1, offered.Item2, string.Join(" ", Titles(page)), page.FindAll(".undo").Count));
    }

    [Fact]
    public void Hiding_a_second_film_offers_undo_for_that_one()
    {
        SaveCatalogue(Film("tm1", "Heat", imdb: 8.0), Film("tm2", "Ronin", imdb: 7.0), Film("tm3", "Thief", imdb: 6.0));

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        Card(page, "tm1").QuerySelector("button.never")!.Click();
        Card(page, "tm2").QuerySelector("button.not-now")!.Click();
        page.Find(".undo-button").Click();

        // Undo brings back Ronin, the one hidden last; Heat stays hidden.
        Assert.Equal("Ronin Thief", string.Join(" ", Titles(page)));
    }

    [Fact]
    public void The_synopsis_opens_to_the_whole_text()
    {
        var film = Film("tm1", "Heat");
        film.Synopsis = string.Concat(Enumerable.Repeat("A long synopsis. ", 40)).Trim();
        SaveCatalogue(film);

        using var context = Context();
        var synopsis = Card(context.Render<DiscoverPage>(), "tm1").QuerySelector("details.synopsis")!;

        Assert.Equal((film.Synopsis, film.Synopsis), (synopsis.QuerySelector("summary")!.TextContent, synopsis.QuerySelector("p")!.TextContent));
    }

    // ── Leaving soon only (#144) ───────────────────────────────────────────────

    private static CatalogueFilm Leaving(string id, string title)
    {
        var film = Film(id, title);
        film.Leaving[8] = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);   // 9 days from Now, within 14
        return film;
    }

    [Fact]
    public void Leaving_keeps_only_the_films_leaving_soon_works_with_pinned_and_is_remembered_for_the_phone()
    {
        SaveCatalogue(Leaving("tm1", "Leaving pinned"), Leaving("tm2", "Leaving"), Film("tm3", "Staying pinned"), Film("tm4", "Staying"));
        new PinnedFilmStore(_data).Pin(Film("tm1", "Leaving pinned"), Now);
        new PinnedFilmStore(_data).Pin(Film("tm3", "Staying pinned"), Now);

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        page.Find("#discover-leaving").Click();
        var leaving = string.Join(" ", Titles(page).Order());
        page.Find("#discover-pinned").Click();
        var both = string.Join(" ", Titles(page));
        var services = context.Services.GetRequiredService<DiscoverSource>().Load().Services;

        Assert.Equal(("Leaving Leaving pinned", "Leaving pinned", "true", true),
            (leaving, both, page.Find("#discover-leaving").GetAttribute("aria-pressed"),
             DiscoverChoices.From(_current.Load().Display, services).LeavingOnly));   // what the phone reads
    }

    [Fact]
    public void With_nothing_leaving_soon_the_page_says_so()
    {
        SaveCatalogue(Film("tm1", "Staying"));

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        page.Find("#discover-leaving").Click();

        Assert.Equal("Nothing on your services is leaving soon.", page.Find(".discover-none").TextContent);
    }

    // ── Filters shared with the phone (#134) ───────────────────────────────────

    [Fact]
    public void A_filter_changed_on_the_desktop_leaves_one_the_phone_changed_since_the_page_opened()
    {
        SaveCatalogue(Film("tm1", "Heat", services: [8, 9]));

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        var services = context.Services.GetRequiredService<DiscoverSource>().Load().Services;
        // The phone turns SP off, as its toggle does.
        _current.Remember(d => DiscoverChoices.Remember(d, DiscoverChoices.Toggle(DiscoverChoices.From(d, services), "sp")));
        page.Find("#discover-service").Change("9");

        var display = _current.Load().Display;
        Assert.Equal((true, 9, "false"),
            (display.DiscoverHideShorts, display.DiscoverService, page.Find("#discover-sp").GetAttribute("aria-pressed")));
    }

    // ── The heading and the count (owner's review of #113) ─────────────────────

    [Fact]
    public void The_bar_explains_the_score_and_the_pin_and_ends_with_the_edges_key_under_a_hidden_heading()
    {
        SaveCatalogue(Film("tm1", "Heat"));

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        var bar = page.Find(".page-bar");

        Assert.Equal((true, true, true, "leaving soon pinned on your watchlist"),
            (page.Find("h1").ClassList.Contains("visually-hidden"),
             bar.QuerySelector(".page-note")!.TextContent.Contains("mean of the IMDb score and twice the Letterboxd average", StringComparison.Ordinal),
             bar.QuerySelector(".page-note")!.TextContent.Contains("Click a score to pin the film to the top.", StringComparison.Ordinal),
             System.Text.RegularExpressions.Regex.Replace(bar.QuerySelector(".edge-key.bar-end")!.TextContent.Trim(), @"\s+", " ")));
    }

    [Fact]
    public void A_long_title_wraps_in_its_own_column_with_the_score_beside_it()
    {
        SaveCatalogue(Film("tm1", "Heat"));

        using var context = Context();
        var heading = Card(context.Render<DiscoverPage>(), "tm1").QuerySelector("h2")!;

        Assert.Equal("span.title button.score", string.Join(" ", heading.Children.Select(c => $"{c.LocalName}.{c.ClassName}")));
    }

    private static CatalogueFilm Askable(string id, string title)
    {
        var film = Film(id, title);
        film.TmdbId = id[2..];
        return film;
    }

    [Fact]
    public void The_count_says_what_share_of_the_films_letterboxd_can_be_asked_about_have_been_read_rounded_down()
    {
        // Read with a rating, and read with no page: both done. A failed read isn't. A film with no TMDb or IMDb ID can't be asked.
        SaveCatalogue(Askable("tm1", "Rated"), Askable("tm2", "No page"), Askable("tm3", "Failed"), Film("tm4", "No IDs"));
        new LetterboxdFactsStore(_data).Save(new()
        {
            ["tm1"] = new LetterboxdFacts(Now, "rated", 3.5),
            ["tm2"] = new LetterboxdFacts(Now, NoPage: true),
            ["tm3"] = new LetterboxdFacts(Now, Failed: true),
        });

        using var context = Context();

        Assert.Equal("Films: 4 | Ranked: 66%", Count(context.Render<DiscoverPage>()));
    }

    [Fact]
    public void The_share_ranked_follows_the_filters_and_is_left_out_with_nothing_to_ask_about()
    {
        SaveCatalogue(Askable("tm1", "Rated"), Askable("tm2", "Unread"), Film("tm3", "No IDs", services: [9]));
        new LetterboxdFactsStore(_data).Save(new() { ["tm1"] = new LetterboxdFacts(Now, "rated", 3.5) });
        new PinnedFilmStore(_data).Pin(Film("tm1", "Rated"), Now);

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        string Count() => DiscoverPageSpecs.Count(page);
        var all = Count();
        page.Find("#discover-pinned").Click();
        var pinned = Count();
        page.Find("#discover-pinned").Click();
        page.Find("#discover-service").Change("9");

        Assert.Equal(("Films: 3 | Ranked: 50%", "Films: 1 | Ranked: 100%", "Films: 1"), (all, pinned, Count()));
    }

    [Fact]
    public void A_film_pinned_elsewhere_such_as_on_the_phone_moves_up_on_an_open_page()
    {
        SaveCatalogue(Film("tm1", "Best", imdb: 9.0), Film("tm2", "Fair", imdb: 6.0));

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        context.Services.GetRequiredService<DiscoverActions>().Pin(Film("tm2", "Fair"));

        page.WaitForAssertion(() => Assert.Equal("Fair Best", string.Join(" ", Titles(page))));
    }

    [Fact]
    public void The_pinned_toggle_shows_only_pinned_films_says_it_is_on_and_is_remembered()
    {
        SaveCatalogue(Film("tm1", "Heat"), Film("tm2", "Ronin"));
        new PinnedFilmStore(_data).Pin(Film("tm2", "Ronin"), Now);

        using (var first = Context())
        {
            var page = first.Render<DiscoverPage>();
            var before = page.Find("#discover-pinned").GetAttribute("aria-pressed");
            page.Find("#discover-pinned").Click();
            Assert.Equal(("false", "true", "Ronin"),
                (before, page.Find("#discover-pinned").GetAttribute("aria-pressed"), string.Join(" ", Titles(page))));
        }

        using var again = Context();
        var reopened = again.Render<DiscoverPage>();
        Assert.Equal(("true", "Ronin"), (reopened.Find("#discover-pinned").GetAttribute("aria-pressed"), string.Join(" ", Titles(reopened))));
    }

    [Fact]
    public void With_nothing_pinned_the_pinned_toggle_says_so()
    {
        SaveCatalogue(Film("tm1", "Heat"));

        using var context = Context();
        var page = context.Render<DiscoverPage>();
        page.Find("#discover-pinned").Click();

        Assert.Equal((0, true), (Titles(page).Count, page.Find(".discover-none").TextContent.Contains("Nothing pinned yet")));
    }

    [Theory]
    [InlineData("never")]
    [InlineData("not-now")]
    public void Hiding_a_pinned_film_unpins_it(string button)
    {
        SaveCatalogue(Film("tm1", "Heat"), Film("tm2", "Ronin"));
        new PinnedFilmStore(_data).Pin(Film("tm1", "Heat"), Now);

        using var context = Context();
        Card(context.Render<DiscoverPage>(), "tm1").QuerySelector($"button.{button}")!.Click();

        Assert.Empty(new PinnedFilmStore(_data).Ids());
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

/// <summary>What both Discover pages say (#135), written out here rather than read from the code under test.</summary>
internal static class DiscoverPageSpecsWords
{
    public const string Minutes = "Any length | Up to 1h 30m | Up to 1h 40m | Up to 2h 00m | Up to 2h 30m";
    public const string Scores = "Any score | 6.0+ | 6.5+ | 7.0+ | 7.5+ | 8.0+";
    public const string Actions = "Not now | Never";
    public const string Only = "📌 Pinned | ⏳ Leaving";
}
