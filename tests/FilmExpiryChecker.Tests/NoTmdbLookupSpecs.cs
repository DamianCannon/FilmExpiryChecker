using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Tests;

/// <summary>A film the cinema lists without a TMDB ID (the Phoenix's own page) still gets its ratings (#86).</summary>
public sealed class NoTmdbLookupSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 19, 30, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>JustWatch answers every search with High and Low (1963, tt0057565); Letterboxd with its page.</summary>
    private static FakeHttp Sites() => new(request =>
        request.RequestUri!.Host == "letterboxd.com"
            ? FakeHttp.Html(Fixture.Read("letterboxd-film-high-and-low.html"))
            : FakeHttp.Json(Fixture.Read("justwatch-search-high-and-low-scoring.json")));

    private FilmDetailsLookup Lookup(FakeHttp http)
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var client = new HttpClient(http);
        return new FilmDetailsLookup(new LetterboxdScraper(client, "", time: InstantWaits.Instance),
            new JustWatchClient(client, "GB", new JustWatchCache(_temp.File("jw.json"), 7), time: InstantWaits.Instance), data, new FixedClock(Now, instantWaits: true));
    }

    /// <summary>As the Phoenix's own page gives it: a title and a year, no TMDB ID.</summary>
    private static CinemaFilm FromThePhoenixPage(string title, int year) =>
        WorthSeeing.Films([new Screening("Phoenix", title, year, Now.AddDays(1), "https://example.org/book")])[0];

    private static int Searches(FakeHttp http) => http.RequestedUrls.Count(u => !u.Contains("letterboxd.com"));

    [Fact]
    public async Task A_film_with_a_title_and_year_gets_its_IMDb_and_Letterboxd_ratings()
    {
        var http = Sites();

        var film = (await Lookup(http).AddDetailsAsync([FromThePhoenixPage("High and Low", 1963)]))[0];

        Assert.Equal(new FilmDetails("High and Low", "high-and-low", 4.61, 240326, "tt0057565", 8.4, 74729), film.Details);
        Assert.Contains("https://letterboxd.com/imdb/tt0057565/", http.RequestedUrls);
    }

    [Fact]
    public async Task A_title_that_doesnt_match_exactly_gets_no_details_rather_than_another_films()
    {
        var http = Sites();

        var film = (await Lookup(http).AddDetailsAsync([FromThePhoenixPage("High and Low", 2025)]))[0];   // a remake, say

        Assert.Null(film.Details);
        Assert.DoesNotContain(http.RequestedUrls, u => u.Contains("letterboxd.com"));
    }

    [Fact]
    public async Task A_film_not_found_isnt_searched_for_again_within_the_month()
    {
        var http = Sites();
        await Lookup(http).AddDetailsAsync([FromThePhoenixPage("High and Low", 2025)]);
        var searches = Searches(http);

        var again = (await Lookup(http).AddDetailsAsync([FromThePhoenixPage("High and Low", 2025)]))[0];

        Assert.Equal(searches, Searches(http));
        Assert.Null(again.Details);
    }

    [Fact]
    public async Task A_film_with_neither_a_TMDB_ID_nor_a_year_is_left_alone()
    {
        var http = Sites();
        var film = WorthSeeing.Films([new Screening("Phoenix", "Secret Screening", null, Now.AddDays(1), null)])[0];

        Assert.Null((await Lookup(http).AddDetailsAsync([film]))[0].Details);
        Assert.Empty(http.RequestedUrls);
    }
}
