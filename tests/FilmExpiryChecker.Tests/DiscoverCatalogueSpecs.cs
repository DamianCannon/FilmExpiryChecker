using System.Text.Json;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Discover;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Running;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Tests;

/// <summary>
/// Discover's catalogue (#109): every film on the owner's services with enough IMDb votes, listed by JustWatch a page
/// at a time, split by release year where a list is longer than JustWatch will serve, and fetched at most once a day.
/// </summary>
public sealed class DiscoverCatalogueSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    private readonly TempFolder _temp = new();

    private DataFolder Data => new(_temp.Path);

    public void Dispose() => _temp.Dispose();

    private static Package Service(int id, string shortName, string name) =>
        new() { PackageId = id, ShortName = shortName, ClearName = name };

    private JustWatchClient Client(FakeHttp http) =>
        new(new HttpClient(http), "GB", new JustWatchCache(_temp.File("cache.json"), 7), time: new FixedClock(Now, instantWaits: true));

    private static JsonElement Variables(string body) => JsonDocument.Parse(body).RootElement.GetProperty("variables").Clone();

    private static string? After(string body) =>
        Variables(body).TryGetProperty("after", out var after) && after.ValueKind == JsonValueKind.String ? after.GetString() : null;

    private static string RecordedCursor =>
        JsonDocument.Parse(Fixture.Read("justwatch-catalogue-page-1.json")).RootElement
            .GetProperty("data").GetProperty("popularTitles").GetProperty("pageInfo").GetProperty("endCursor").GetString()!;

    /// <summary>The two recorded pages, in order, for any service asked about.</summary>
    private static HttpResponseMessage RecordedPages(string body) =>
        FakeHttp.Json(Fixture.Read(After(body) == RecordedCursor ? "justwatch-catalogue-page-2.json" : "justwatch-catalogue-page-1.json"));

    // ── Reading the pages ──────────────────────────────────────────────────────

    [Fact]
    public async Task Two_recorded_pages_give_each_film_once()
    {
        var catalogue = await Client(new FakeHttp(r => RecordedPages(Body(r))))
            .GetCatalogueAsync([Service(39, "ntv", "Now TV")], 5000);

        Assert.Equal(6, catalogue.Films.Count);
        Assert.Equal(6, catalogue.Films.Select(f => f.Id).Distinct().Count());
    }

    [Fact]
    public async Task A_film_keeps_what_Discover_needs()
    {
        var catalogue = await Client(new FakeHttp(r => RecordedPages(Body(r))))
            .GetCatalogueAsync([Service(39, "ntv", "Now TV")], 5000);

        var film = catalogue.Films.Single(f => f.Id == "tm157289");
        Assert.Equal(
            ("Pink Floyd: Live at Pompeii", 1972, "tt0069090", 8.6, 11807, "25771", 84, "doc,msc", "/uk/movie/pink-floyd-live-at-pompeii"),
            (film.Title, film.Year, film.ImdbId, film.ImdbScore, film.ImdbVotes, film.TmdbId, film.Runtime, string.Join(",", film.Genres), film.Path));
        Assert.StartsWith("British progressive rock band", film.Synopsis);
        Assert.Contains("{profile}", film.Poster);
    }

    [Fact]
    public async Task A_film_on_two_services_has_both()
    {
        var catalogue = await Client(new FakeHttp(r => RecordedPages(Body(r))))
            .GetCatalogueAsync([Service(39, "ntv", "Now TV"), Service(8, "nfx", "Netflix")], 5000);

        Assert.Equal(6, catalogue.Films.Count);
        Assert.All(catalogue.Films, f => Assert.Equal(new[] { 39, 8 }, f.Services));
    }

    [Fact]
    public async Task The_count_per_service_is_kept()
    {
        var catalogue = await Client(new FakeHttp(r => RecordedPages(Body(r))))
            .GetCatalogueAsync([Service(39, "ntv", "Now TV")], 5000);

        Assert.Equal(6, catalogue.PerService["Now TV"]);
    }

    [Fact]
    public async Task The_request_asks_for_films_to_stream_on_that_service_with_enough_votes()
    {
        var http = new FakeHttp(r => RecordedPages(Body(r)));

        await Client(http).GetCatalogueAsync([Service(39, "ntv", "Now TV")], 7500);

        var filter = Variables(http.RequestBodies[0]).GetProperty("filter");
        Assert.Equal(
            ("MOVIE", "ntv", "FLATRATE,FREE,ADS", 7500),
            (filter.GetProperty("objectTypes")[0].GetString(), filter.GetProperty("packages")[0].GetString(),
             string.Join(",", filter.GetProperty("monetizationTypes").EnumerateArray().Select(t => t.GetString())),
             filter.GetProperty("imdbVotes").GetProperty("min").GetInt32()));
    }

    // ── Lists longer than JustWatch serves ─────────────────────────────────────

    /// <summary>
    /// A fake JustWatch with <paramref name="films"/> films, spread over 1990–2025, that serves a list as JustWatch does:
    /// <c>totalCount</c> for the years asked, 100 a page, and nothing past the 1,900th.
    /// </summary>
    private static FakeHttp Capped(int films) => new(request =>
    {
        var variables = Variables(Body(request));
        var years = variables.GetProperty("filter").GetProperty("releaseYear");
        var (from, to) = (years.GetProperty("min").GetInt32(), years.GetProperty("max").GetInt32());
        var inRange = Enumerable.Range(0, films).Where(i => 1990 + i % 36 >= from && 1990 + i % 36 <= to).ToList();
        var offset = int.TryParse(After(Body(request)), out var o) ? o : 0;
        var page = offset >= 1900 ? [] : inRange.Skip(offset).Take(Math.Min(100, 1900 - offset)).ToList();
        return FakeHttp.Json(JsonSerializer.Serialize(new
        {
            data = new
            {
                popularTitles = new
                {
                    totalCount = inRange.Count,
                    pageInfo = new { hasNextPage = offset + page.Count < Math.Min(inRange.Count, 1900), endCursor = (offset + page.Count).ToString() },
                    edges = page.Select(i => new { node = new { id = $"tm{i}", content = new { title = $"Film {i}", originalReleaseYear = 1990 + i % 36 } } }),
                },
            },
        }));
    });

    [Fact]
    public async Task A_list_longer_than_JustWatch_serves_is_fetched_by_year_with_no_film_lost()
    {
        var catalogue = await Client(Capped(3000)).GetCatalogueAsync([Service(9, "amp", "Prime")], 5000);

        Assert.Equal(3000, catalogue.Films.Count);
    }

    [Fact]
    public async Task A_list_fetched_by_year_has_each_film_once()
    {
        var catalogue = await Client(Capped(3000)).GetCatalogueAsync([Service(9, "amp", "Prime")], 5000);

        Assert.Equal(catalogue.Films.Count, catalogue.Films.Select(f => f.Id).Distinct().Count());
    }

    [Fact]
    public async Task A_list_within_the_cap_is_not_split()
    {
        var http = Capped(1000);

        await Client(http).GetCatalogueAsync([Service(9, "amp", "Prime")], 5000);

        Assert.Equal(10, http.RequestBodies.Count);
    }

    // ── Sad paths ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_answer_with_GraphQL_errors_is_a_failure_not_an_empty_list()
    {
        var client = Client(new FakeHttp(_ => FakeHttp.Json("""{"errors":[{"message":"Cannot query field"}]}""")));

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetCatalogueAsync([Service(39, "ntv", "Now TV")], 5000));
    }

    [Fact]
    public async Task A_service_with_no_short_code_is_not_asked_about()
    {
        var http = new FakeHttp(r => RecordedPages(Body(r)));

        await Client(http).GetCatalogueAsync([Service(39, "", "Now TV")], 5000);

        Assert.Empty(http.RequestBodies);
    }

    private static string Body(HttpRequestMessage request) => request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();

    // ── In a refresh ───────────────────────────────────────────────────────────

    private static AppSettings Settings(int minVotes = 5000) => new()
    {
        Letterboxd = { Username = "example-user" },
        JustWatch = { Region = "GB", MyServices = { "8" } },
        Discover = { MinImdbVotes = minVotes },
    };

    /// <summary>The fake sites, with Netflix's short code, its catalogue the recorded pages, and catalogue failures if asked.</summary>
    private static FakeHttp Sites(bool catalogueFails = false) => FakeSites.Create((_, body, _) =>
        body.Contains("GetPackages") && !body.Contains("GetPackagesWithSites")
            ? FakeHttp.Json("""{"data":{"packages":[{"id":"p8","packageId":8,"clearName":"Netflix","technicalName":"netflix","shortName":"nfx","icon":""}]}}""")
        : body.Contains("GetCatalogue")
            ? catalogueFails ? throw new HttpRequestException("Service unavailable") : RecordedPages(body)
        : null);

    private static int CatalogueRequests(FakeHttp http) => http.RequestBodies.Count(b => b.Contains("GetCatalogue"));

    private Task<RunResult> Refresh(FakeHttp http, DateTimeOffset at, AppSettings? settings = null) =>
        new CheckRunner(new HttpClient(http), Data, time: new FixedClock(at, instantWaits: true)).RunAsync(settings ?? Settings());

    [Fact]
    public async Task A_refresh_saves_the_catalogue()
    {
        await Refresh(Sites(), Now);

        var saved = new CatalogueStore(Data).Load();
        Assert.Equal((6, Now, "8"), (saved.Films.Count, saved.FetchedAt, string.Join(",", saved.Services)));
    }

    [Fact]
    public async Task A_second_refresh_the_same_day_does_not_fetch_the_catalogue_again()
    {
        var http = Sites();
        await Refresh(http, Now);
        var after1 = CatalogueRequests(http);

        await Refresh(http, Now.AddHours(10));

        Assert.Equal(after1, CatalogueRequests(http));
    }

    [Fact]
    public async Task A_refresh_the_next_day_fetches_it_again()
    {
        var http = Sites();
        await Refresh(http, Now);
        var after1 = CatalogueRequests(http);

        await Refresh(http, Now.AddDays(1));

        Assert.True(CatalogueRequests(http) > after1);
    }

    [Fact]
    public async Task The_vote_threshold_in_settings_is_what_JustWatch_is_asked_for()
    {
        var http = Sites();

        await Refresh(http, Now, Settings(minVotes: 12000));

        var request = http.RequestBodies.First(b => b.Contains("GetCatalogue"));
        Assert.Equal(12000, Variables(request).GetProperty("filter").GetProperty("imdbVotes").GetProperty("min").GetInt32());
    }

    [Fact]
    public async Task A_new_vote_threshold_fetches_it_again_the_same_day()
    {
        var http = Sites();
        await Refresh(http, Now);
        var after1 = CatalogueRequests(http);

        await Refresh(http, Now.AddHours(1), Settings(minVotes: 12000));

        Assert.True(CatalogueRequests(http) > after1);
    }

    [Fact]
    public async Task The_catalogue_failing_keeps_the_last_one_and_the_refresh_completes()
    {
        await Refresh(Sites(), Now.AddDays(-1));

        var result = await Refresh(Sites(catalogueFails: true), Now);

        Assert.Equal((RunOutcome.Completed, 6), (result.Outcome, new CatalogueStore(Data).Load().Films.Count));
    }
}
