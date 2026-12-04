using FilmExpiryChecker.Discover;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Tests;

/// <summary>Discover's score, its one card per film, its filters, and the catalogue's leaving dates (#112).</summary>
public sealed class DiscoverListSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<int, string> Names = new() { [8] = "Netflix", [9] = "Amazon Prime Video" };

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CatalogueFilm Film(string id, double? imdb = 7.0, int votes = 10_000, int? runtime = 100, params int[] services) =>
        new() { Id = id, Title = id, Year = 2000, ImdbScore = imdb, ImdbVotes = votes, Runtime = runtime, Services = services.Length > 0 ? services.ToList() : [8] };

    private static List<DiscoverCard> Build(IEnumerable<CatalogueFilm> films, Dictionary<string, LetterboxdFacts>? letterboxd = null,
        IReadOnlySet<string>? skipped = null, IReadOnlySet<string>? watchlist = null, int leavingSoonDays = 14) =>
        DiscoverList.Build(films, letterboxd ?? new(), skipped ?? new HashSet<string>(), watchlist ?? new HashSet<string>(), Names,
            Now, TimeZoneInfo.Utc, leavingSoonDays);

    private static LetterboxdFacts Rated(double rating) => new(Now, "slug", rating);

    // ── The score ──────────────────────────────────────────────────────────────

    [Fact] public void Imdb_8_with_letterboxd_3_5_scores_7_5() => Assert.Equal(7.5, DiscoverScore.Of(8.0, 3.5));

    [Fact] public void Imdb_7_8_with_no_letterboxd_rating_scores_7_8() => Assert.Equal(7.8, DiscoverScore.Of(7.8, null));

    [Fact] public void Letterboxd_alone_is_doubled() => Assert.Equal(8.2, DiscoverScore.Of(null, 4.1));

    [Fact] public void With_neither_there_is_no_score() => Assert.Null(DiscoverScore.Of(null, null));

    [Fact]
    public void The_higher_score_comes_first_so_7_8_alone_beats_8_0_with_3_5()
    {
        var cards = Build([Film("rated", 8.0), Film("unrated", 7.8)], new() { ["rated"] = Rated(3.5) });

        Assert.Equal("unrated rated", string.Join(" ", cards.Select(c => c.Film.Id)));
    }

    [Fact]
    public void On_the_same_score_more_imdb_votes_come_first()
    {
        var cards = Build([Film("few", 8.0, votes: 6_000), Film("many", 8.0, votes: 600_000)]);

        Assert.Equal("many few", string.Join(" ", cards.Select(c => c.Film.Id)));
    }

    [Fact]
    public void A_film_with_no_score_comes_last()
    {
        var cards = Build([Film("none", imdb: null), Film("low", 3.0)]);

        Assert.Equal("low none", string.Join(" ", cards.Select(c => c.Film.Id)));
    }

    // ── One card per film ──────────────────────────────────────────────────────

    [Fact]
    public void A_film_on_two_of_your_services_is_one_card_naming_both()
    {
        var cards = Build([Film("both", services: [8, 9])]);

        Assert.Equal("Netflix, Amazon Prime Video", string.Join(", ", cards.Single().Services.Select(s => s.Name)));
    }

    [Fact]
    public void A_film_listed_twice_is_still_one_card()
    {
        var cards = Build([Film("twice"), Film("twice")]);

        Assert.Single(cards);
    }

    [Fact]
    public void A_skipped_film_has_no_card()
    {
        var cards = Build([Film("kept"), Film("skipped")], skipped: new HashSet<string> { "skipped" });

        Assert.Equal("kept", cards.Single().Film.Id);
    }

    [Fact]
    public void A_film_on_the_watchlist_is_marked_by_its_justwatch_id_and_one_not_on_it_is_not()
    {
        var cards = Build([Film("tm1"), Film("tm2")], watchlist: new HashSet<string> { "tm1" });

        Assert.Equal("tm1:True tm2:False", string.Join(" ", cards.OrderBy(c => c.Film.Id).Select(c => $"{c.Film.Id}:{c.OnWatchlist}")));
    }

    [Fact]
    public void Genres_are_named() =>
        Assert.Equal("Animation, Drama, War & Military",
            string.Join(", ", Build([new CatalogueFilm { Id = "tm1", Genres = ["ani", "drm", "war"], Services = [8] }]).Single().Genres));

    [Fact] public void A_genre_not_known_shows_its_code() => Assert.Equal("xyz", Genre.Name("xyz"));

    // ── SP and LP (#123) ───────────────────────────────────────────────────────

    private static string Lengths(DiscoverFilters filters) =>
        string.Join(" ", DiscoverList.Filter(
                Build([Film("m45", runtime: 45), Film("m59", runtime: 59), Film("m60", runtime: 60), Film("m120", runtime: 120),
                       Film("m121", runtime: 121), Film("none", runtime: null)]), filters)
            .Select(c => c.Film.Id).Order());

    [Fact] public void Sp_alone_keeps_films_under_an_hour() =>
        Assert.Equal("m45 m59", Lengths(new DiscoverFilters(Features: false)));

    [Fact] public void Lp_alone_keeps_films_of_an_hour_or_more_and_those_with_no_running_time() =>
        Assert.Equal("m120 m121 m60 none", Lengths(new DiscoverFilters(Shorts: false)));

    [Fact] public void Both_keep_every_length() =>
        Assert.Equal("m120 m121 m45 m59 m60 none", Lengths(new DiscoverFilters()));

    [Fact] public void Lp_with_up_to_120_minutes_keeps_60_to_120() =>
        Assert.Equal("m120 m60 none", Lengths(new DiscoverFilters(MaxMinutes: 120, Shorts: false)));

    // ── Pinned (#122) ──────────────────────────────────────────────────────────

    private static List<DiscoverCard> BuildPinned(IEnumerable<CatalogueFilm> films, params string[] pinned) =>
        DiscoverList.Build(films, new Dictionary<string, LetterboxdFacts>(), new HashSet<string>(), new HashSet<string>(), Names,
            Now, TimeZoneInfo.Utc, 14, pinned: pinned.ToHashSet());

    [Fact]
    public void A_pinned_film_comes_before_a_better_one_and_pinned_films_keep_score_order()
    {
        var cards = BuildPinned([Film("best", 9.0), Film("pinnedLow", 5.0), Film("pinnedHigh", 6.0), Film("middle", 7.0)],
            "pinnedLow", "pinnedHigh");

        Assert.Equal("pinnedHigh pinnedLow best middle", string.Join(" ", cards.Select(c => c.Film.Id)));
    }

    [Fact]
    public void A_pinned_film_the_service_filter_rules_out_is_not_shown()
    {
        var cards = BuildPinned([Film("pinnedPrime", services: [9]), Film("netflix", services: [8])], "pinnedPrime");

        Assert.Equal("netflix", string.Join(" ", DiscoverList.Filter(cards, new DiscoverFilters(Service: 8)).Select(c => c.Film.Id)));
    }

    [Fact]
    public void The_pinned_filter_keeps_only_pinned_films()
    {
        var cards = BuildPinned([Film("a"), Film("b"), Film("c")], "b");

        Assert.Equal("b", string.Join(" ", DiscoverList.Filter(cards, new DiscoverFilters(PinnedOnly: true)).Select(c => c.Film.Id)));
    }

    [Fact]
    public void A_pin_survives_a_restart_and_unpin_removes_it()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        new PinnedFilmStore(data).Pin(Film("tm1"), Now);
        new PinnedFilmStore(data).Pin(Film("tm2"), Now);
        var before = string.Join(" ", new PinnedFilmStore(data).Ids().Order());

        new PinnedFilmStore(data).Unpin("tm1");

        Assert.Equal(("tm1 tm2", "tm2"), (before, string.Join(" ", new PinnedFilmStore(data).Ids())));
    }

    // ── Not Now (#121) ─────────────────────────────────────────────────────────

    private static string ShownAt(DateTimeOffset at, params CatalogueFilm[] films)
    {
        var notNow = new Dictionary<string, DateTimeOffset> { ["tm1"] = new NotNowFilm("tm1", "tm1", 2000, Now).Until };
        return DiscoverList.Build(films, new Dictionary<string, LetterboxdFacts>(), new HashSet<string>(), new HashSet<string>(), Names, at, TimeZoneInfo.Utc, 14, notNow)
            .Select(c => c.Film.Id).Order().Aggregate((a, b) => $"{a} {b}");
    }

    [Fact]
    public void A_film_put_off_is_hidden_until_the_moment_seven_days_on_and_back_from_then() =>
        Assert.Equal(("tm2", "tm2", "tm1 tm2"),
            (ShownAt(Now.AddDays(6), Film("tm1"), Film("tm2")),
             ShownAt(Now.AddDays(7).AddSeconds(-1), Film("tm1"), Film("tm2")),
             ShownAt(Now.AddDays(7), Film("tm1"), Film("tm2"))));

    [Fact]
    public void A_film_put_off_that_is_leaving_within_the_leaving_soon_days_is_shown_early()
    {
        var leaving = Film("tm1");
        leaving.Leaving[8] = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);   // 8 days from the next day, within 14

        Assert.Equal("tm1 tm2", ShownAt(Now.AddDays(1), leaving, Film("tm2")));
    }

    [Fact]
    public void A_film_put_off_leaving_beyond_the_leaving_soon_days_stays_hidden()
    {
        var leaving = Film("tm1");
        leaving.Leaving[8] = new DateTime(2027, 1, 30, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal("tm2", ShownAt(Now.AddDays(1), leaving, Film("tm2")));
    }

    [Fact]
    public void Putting_off_a_second_film_keeps_the_first_hidden()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        new NotNowFilmStore(data).PutOff(Film("tm1"), Now);
        new NotNowFilmStore(data).PutOff(Film("tm2"), Now.AddMinutes(3));

        Assert.Equal("tm1 tm2", string.Join(" ", new NotNowFilmStore(data).Active(Now.AddMinutes(4)).Select(f => f.Id)));
    }

    [Fact]
    public void Putting_off_a_film_again_starts_its_seven_days_again_and_drops_those_already_back()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        new NotNowFilmStore(data).PutOff(Film("tm1"), Now);
        new NotNowFilmStore(data).PutOff(Film("tm2"), Now.AddDays(8));
        new NotNowFilmStore(data).PutOff(Film("tm2"), Now.AddDays(9));

        Assert.Equal("tm2:" + Now.AddDays(16).ToString("O"),
            string.Join(" ", new NotNowFilmStore(data).All().Select(f => $"{f.Id}:{f.Until:O}")));
    }

    // ── Leaving dates ──────────────────────────────────────────────────────────

    [Fact]
    public void A_service_with_a_leaving_date_says_it_and_within_the_leaving_soon_days_is_marked()
    {
        var film = Film("tm1", services: [8, 9]);
        film.Leaving[8] = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);   // 7 days away
        film.Leaving[9] = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);   // 21 days away

        var card = Build([film], leavingSoonDays: 14).Single();

        Assert.Equal("Netflix · leaves 10 Dec:True, Amazon Prime Video · leaves 24 Dec:False",
            string.Join(", ", card.Services.Select(s => $"{DiscoverList.Say(s)}:{s.LeavingSoon}")));
    }

    [Fact]
    public void A_date_already_past_is_not_leaving_soon()
    {
        var film = Film("tm1");
        film.Leaving[8] = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.False(Build([film]).Single().LeavingSoon);
    }

    [Fact]
    public void A_film_with_no_leaving_date_shows_its_services_with_no_date() =>
        Assert.Equal("Netflix", DiscoverList.Say(Build([Film("tm1")]).Single().Services.Single()));

    [Fact]
    public async Task From_a_recorded_catalogue_page_with_offers_each_of_your_services_keeps_its_earliest_leaving_date()
    {
        var http = new FakeHttp(_ => FakeHttp.Json(Fixture.Read("justwatch-catalogue-with-offers.json")));
        var client = new JustWatchClient(new HttpClient(http), "GB", new JustWatchCache(_temp.File("cache.json"), 7),
            time: new FixedClock(Now, instantWaits: true));

        var catalogue = await client.GetCatalogueAsync(
            [new Package { PackageId = 8, ShortName = "nfx", ClearName = "Netflix" }, new Package { PackageId = 9, ShortName = "amp", ClearName = "Amazon Prime Video" }],
            5000);

        // The Prestige leaves Netflix on 10 Dec; Fight Club leaves Prime on 24 Dec; the other services (1825, 1899…)
        // aren't mine and Spirited Away has no date.
        Assert.Equal("Fight Club: 9=2026-12-24 | Spirited Away:  | The Prestige: 8=2026-12-10",
            string.Join(" | ", catalogue.Films.OrderBy(f => f.Title).Select(f =>
                $"{f.Title}: {string.Join(",", f.Leaving.OrderBy(l => l.Key).Select(l => $"{l.Key}={l.Value:yyyy-MM-dd}"))}")));
    }

    [Fact]
    public async Task From_a_recorded_catalogue_page_each_of_your_services_keeps_the_films_web_address_and_others_are_dropped()
    {
        var http = new FakeHttp(_ => FakeHttp.Json(Fixture.Read("justwatch-catalogue-with-offers.json")));
        var client = new JustWatchClient(new HttpClient(http), "GB", new JustWatchCache(_temp.File("cache.json"), 7),
            time: new FixedClock(Now, instantWaits: true));

        var catalogue = await client.GetCatalogueAsync(
            [new Package { PackageId = 8, ShortName = "nfx", ClearName = "Netflix" }, new Package { PackageId = 9, ShortName = "amp", ClearName = "Amazon Prime Video" }],
            5000);

        // Recorded live (#124): Netflix's and Prime's pages; Apple TV (2), Sky Store (130) and the rest aren't mine.
        Assert.Equal(
            "Fight Club: 8=https://www.netflix.com/title/26004747,9=https://watch.amazon.co.uk/detail?gti=amzn1.dv.gti.84aa074e-d217-477f-9242-3e62c961c14b"
            + " | Spirited Away: 8=https://www.netflix.com/title/60023642 | The Prestige: 8=https://www.netflix.com/title/70047095",
            string.Join(" | ", catalogue.Films.OrderBy(f => f.Title).Select(f =>
                $"{f.Title}: {string.Join(",", f.Links.OrderBy(l => l.Key).Select(l => $"{l.Key}={l.Value}"))}")));
    }

    [Fact]
    public async Task The_catalogue_query_asks_for_each_offers_web_address()
    {
        var http = new FakeHttp(_ => FakeHttp.Json(Fixture.Read("justwatch-catalogue-with-offers.json")));
        var client = new JustWatchClient(new HttpClient(http), "GB", new JustWatchCache(_temp.File("cache.json"), 7),
            time: new FixedClock(Now, instantWaits: true));

        await client.GetCatalogueAsync([new Package { PackageId = 8, ShortName = "nfx", ClearName = "Netflix" }], 5000);

        var offers = System.Text.RegularExpressions.Regex.Match(http.RequestBodies.First(), @"offers\(country[^{]*\{(?<fields>[^}]*)").Groups["fields"].Value;
        Assert.Contains("standardWebURL", offers);
    }

    [Fact]
    public void A_catalogue_saved_before_web_addresses_were_fetched_is_fetched_again()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        File.WriteAllText(data.CatalogueFile,
            """{"Format":2,"FetchedAt":"2026-12-03T08:00:00+00:00","Region":"GB","Services":["8"],"MinImdbVotes":5000,"Films":[{"Id":"tm1","Title":"x","Services":[8]}]}""");

        Assert.False(new CatalogueStore(data).Load().IsCurrent("GB", ["8"], 5000, new FixedClock(Now)));
    }

    [Fact]
    public void A_catalogue_saved_before_leaving_dates_were_fetched_is_fetched_again()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        File.WriteAllText(data.CatalogueFile,
            """{"FetchedAt":"2026-12-03T08:00:00+00:00","Region":"GB","Services":["8"],"MinImdbVotes":5000,"Films":[{"Id":"tm1","Title":"x","Services":[8]}]}""");

        Assert.False(new CatalogueStore(data).Load().IsCurrent("GB", ["8"], 5000, new FixedClock(Now)));
    }

    // ── Filters ────────────────────────────────────────────────────────────────

    [Fact]
    public void The_service_filter_keeps_films_on_that_service()
    {
        var cards = Build([Film("netflix", services: [8]), Film("prime", services: [9]), Film("both", services: [8, 9])]);

        Assert.Equal("both prime", string.Join(" ", DiscoverList.Filter(cards, new DiscoverFilters(Service: 9)).Select(c => c.Film.Id).Order()));
    }

    [Fact]
    public void The_running_time_filter_keeps_films_no_longer_and_those_with_no_running_time()
    {
        var cards = Build([Film("short", runtime: 90), Film("exact", runtime: 100), Film("long", runtime: 101), Film("unknown", runtime: null)]);

        Assert.Equal("exact short unknown", string.Join(" ", DiscoverList.Filter(cards, new DiscoverFilters(MaxMinutes: 100)).Select(c => c.Film.Id).Order()));
    }

    [Fact]
    public void The_score_filter_keeps_films_scoring_at_least_it_and_not_those_with_no_score()
    {
        var cards = Build([Film("high", 7.5), Film("exact", 7.0), Film("low", 6.9), Film("none", imdb: null)]);

        Assert.Equal("exact high", string.Join(" ", DiscoverList.Filter(cards, new DiscoverFilters(MinScore: 7.0)).Select(c => c.Film.Id).Order()));
    }

    // ── Skipped films ──────────────────────────────────────────────────────────

    [Fact]
    public void A_skipped_film_is_kept_with_its_name_and_brought_back_by_id()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        new SkippedFilmStore(data).Skip(new CatalogueFilm { Id = "tm1", Title = "Heat", Year = 1995 }, Now);
        var kept = new SkippedFilmStore(data).All().Single();

        new SkippedFilmStore(data).BringBack("tm1");

        Assert.Equal(("Heat", (int?)1995, 0), (kept.Title, kept.Year, new SkippedFilmStore(data).All().Count));
    }
}
