using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Tests;

/// <summary>Which films showing nearby are worth suggesting (#58).</summary>
public sealed class WorthSeeingSpecs : IDisposable
{
    private static readonly DateTimeOffset Nov20 = new(2026, 11, 20, 19, 30, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static Screening Showing(string title, int? year, DateOnly? released = null, int? tmdb = null, string cinema = "Phoenix",
        DateTimeOffset? at = null, string kind = "Film") =>
        new(cinema, title, year, at ?? Nov20, null, kind, TmdbId: tmdb, Released: released ?? (year is { } y ? new DateOnly(y, 6, 1) : null));

    private static WorthSeeingResult Sort(int months, Func<string, int?, bool> seen, params Screening[] screenings) =>
        WorthSeeing.Sort(WorthSeeing.Films(screenings), seen, months);

    private static readonly Func<string, int?, bool> NoneSeen = (_, _) => false;

    private static IEnumerable<string> Titles(IEnumerable<CinemaFilm> films) => films.Select(f => f.Title);

    // ── The rules ───────────────────────────────────────────────────────────────

    [Fact]
    public void Films_already_seen_are_left_out()
    {
        var result = Sort(12, (title, year) => title == "Chinatown" && year == 1974, Showing("Chinatown", 1974), Showing("The Conversation", 1974));

        Assert.Equal(["The Conversation"], Titles(result.Worth));
        Assert.Equal(["Chinatown"], Titles(result.Seen));
    }

    [Fact]
    public void A_2025_film_shown_in_November_2026_is_left_out_at_12_months_and_kept_at_6()
    {
        var showing = Showing("Sentimental Value", 2025, released: new DateOnly(2025, 12, 15));

        Assert.Equal(["Sentimental Value"], Titles(Sort(12, NoneSeen, showing).Current));
        Assert.Equal(["Sentimental Value"], Titles(Sort(6, NoneSeen, showing).Worth));
    }

    [Fact]
    public void A_1974_film_is_kept()
    {
        Assert.Equal(["Chinatown"], Titles(Sort(12, NoneSeen, Showing("Chinatown", 1974)).Worth));
    }

    [Fact]
    public void A_film_with_no_known_release_is_kept_in_its_own_list()
    {
        var result = Sort(12, NoneSeen, Showing("Secret Screening", null));

        Assert.Equal(["Secret Screening"], Titles(result.Unidentified));
        Assert.Empty(result.Worth);
    }

    [Fact]
    public void Recorded_stage_shows_are_kept_apart()
    {
        var result = Sort(12, NoneSeen, Showing("National Theatre Live: Hay Fever", 2026, kind: "Stage"));

        Assert.Equal(["National Theatre Live: Hay Fever"], Titles(result.Stage));
        Assert.Empty(result.Worth);
    }

    [Fact]
    public void The_same_film_at_several_cinemas_is_one_film_with_all_its_screenings()
    {
        var result = Sort(12, NoneSeen,
            Showing("Witness for the Prosecution", 1957, tmdb: 37257, cinema: "Picturehouse"),
            Showing("Witness For The Prosecution", 1957, tmdb: 37257, cinema: "Phoenix", at: Nov20.AddDays(1)));

        var film = Assert.Single(result.Worth);
        Assert.Equal(["Picturehouse", "Phoenix"], film.Screenings.Select(s => s.Cinema));
    }

    [Fact]
    public void A_film_seen_under_Letterboxds_name_for_it_is_left_out()
    {
        var film = WorthSeeing.Films([Showing("Witness for the Prosecution (35mm)", 1957, tmdb: 37257)])[0]
            with { Details = new FilmDetails("Witness for the Prosecution", "witness-for-the-prosecution-1957", 4.42, 1000, "tt0051201", 8.4, 140000) };

        var result = WorthSeeing.Sort([film], (title, year) => title == "Witness for the Prosecution" && year == 1957, 12);

        Assert.Single(result.Seen);
    }

    // ── Looking films up ────────────────────────────────────────────────────────

    /// <summary>Letterboxd answers /tmdb/ with the High and Low page; JustWatch with its search for it.</summary>
    private static FakeHttp Sites() => new(request =>
        request.RequestUri!.Host == "letterboxd.com"
            ? FakeHttp.Html(Fixture.Read("letterboxd-film-high-and-low.html"))
            : FakeHttp.Json(Fixture.Read("justwatch-search-high-and-low-scoring.json")));

    private FilmDetailsLookup Lookup(FakeHttp http, DateTimeOffset now)
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var client = new HttpClient(http);
        return new FilmDetailsLookup(new LetterboxdScraper(client, "", time: InstantWaits.Instance),
            new JustWatchClient(client, "GB", new JustWatchCache(_temp.File("jw.json"), 7), time: InstantWaits.Instance), data, new FixedClock(now, instantWaits: true));
    }

    private static CinemaFilm HighAndLow => WorthSeeing.Films([Showing("High and Low", 1963, tmdb: 12493)])[0];

    [Fact]
    public async Task A_film_is_looked_up_by_TMDB_ID_on_Letterboxd_and_its_IMDb_rating_on_JustWatch()
    {
        var http = Sites();

        var film = (await Lookup(http, Nov20).AddDetailsAsync([HighAndLow]))[0];

        Assert.Equal(new FilmDetails("High and Low", "high-and-low", 4.61, 240326, "tt0057565", 8.4, 74729), film.Details);
        Assert.Contains("https://letterboxd.com/tmdb/12493/", http.RequestedUrls);
    }

    [Fact]
    public async Task Details_are_kept_for_30_days()
    {
        var http = Sites();

        await Lookup(http, Nov20).AddDetailsAsync([HighAndLow]);
        await Lookup(http, Nov20.AddDays(29)).AddDetailsAsync([HighAndLow]);
        var afterAMonth = (await Lookup(http, Nov20.AddDays(31)).AddDetailsAsync([HighAndLow]))[0];

        Assert.Equal(2, http.RequestedUrls.Count(u => u.Contains("/tmdb/")));
        Assert.NotNull(afterAMonth.Details);
    }

    [Fact]
    public async Task Only_a_limited_number_are_looked_up_at_a_time()
    {
        var http = Sites();
        var films = Enumerable.Range(1, FilmDetailsLookup.MaxPerRead + 5)
            .Select(i => WorthSeeing.Films([Showing($"Film {i}", 1970, tmdb: i)])[0]).ToList();

        var looked = await Lookup(http, Nov20).AddDetailsAsync(films);

        Assert.Equal(FilmDetailsLookup.MaxPerRead, http.RequestedUrls.Count(u => u.Contains("/tmdb/")));
        Assert.Equal(5, looked.Count(f => f.Details is null));
    }

    // ── End to end ──────────────────────────────────────────────────────────────

    private sealed class FixedCinema(params Screening[] screenings) : ICinemaListings
    {
        public string Cinema => "Phoenix";
        public Task<IReadOnlyList<Screening>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Screening>>(screenings);
    }

    [Fact]
    public async Task In_cinemas_suggests_unseen_older_films_with_their_ratings_and_lists_the_rest_apart()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        new SeenFilmStore(data).ImportExport([new SeenFilm("Chinatown", 1974)], "example-user", Nov20);
        var settings = new AppSettings { Letterboxd = { Username = "example-user" }, Cinemas = { CurrentReleaseMonths = 12 } };
        var cinema = new FixedCinema(
            Showing("High and Low", 1963, tmdb: 12493, at: Nov20.AddHours(2)),
            Showing("Chinatown", 1974, tmdb: 829, at: Nov20.AddHours(3)),
            Showing("Sentimental Value", 2025, released: new DateOnly(2025, 12, 15), tmdb: 1, at: Nov20.AddHours(4)),
            Showing("Secret Screening", null, at: Nov20.AddHours(5)));

        var result = await new CinemaSuggestions(new HttpClient(Sites()), data, new FixedClock(Nov20, instantWaits: true), cinemas: [cinema]).ReadAsync(settings);

        var worth = Assert.Single(result.Films.Worth);
        Assert.Equal(("High and Low", 4.61, 8.4), (worth.Title, worth.Details!.LetterboxdRating, worth.Details.ImdbScore));
        Assert.Equal(["Chinatown"], Titles(result.Films.Seen));
        Assert.Equal(["Sentimental Value"], Titles(result.Films.Current));
        Assert.Equal(["Secret Screening"], Titles(result.Films.Unidentified));
    }

    [Fact]
    public void Current_releases_are_12_months_unless_changed()
    {
        Assert.Equal(12, new AppSettings().Cinemas.CurrentReleaseMonths);
    }
}
