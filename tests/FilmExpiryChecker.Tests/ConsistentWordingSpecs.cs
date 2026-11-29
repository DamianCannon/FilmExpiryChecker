using System.Globalization;
using Bunit;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Components.Results;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>Dates, ratings and counts read the same on every page (#81).</summary>
public sealed class ConsistentWordingSpecs : IDisposable
{
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    // ── Dates ───────────────────────────────────────────────────────────────────

    [Fact]
    public void A_date_and_time_is_given_in_London_time_in_summer()
    {
        var at = new DateTimeOffset(2027, 9, 7, 6, 12, 0, TimeSpan.Zero);   // 07:12 BST

        Assert.Equal("7 Sep 2027, 07:12", Dates.DayAndTime(at, London));
        Assert.Equal("7 Sep 2027", Dates.Date(at, London));
    }

    [Fact]
    public void September_is_Sep_even_where_the_PC_is_set_to_British_English()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");   // which writes "Sept"
            var at = new DateTimeOffset(2027, 9, 7, 6, 12, 0, TimeSpan.Zero);

            Assert.Equal("7 Sep 2027, 07:12", Dates.DayAndTime(at, London));
            Assert.Equal("07 Sep 2027", Dates.Day(new DateTime(2027, 9, 7)));
            Assert.Equal("Tue 7 Sep", Dates.ShortDay(new DateOnly(2027, 9, 7)));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void A_time_relative_to_now_says_today_yesterday_or_the_day()
    {
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal("today at 09:05", Dates.When(now.AddHours(-2).AddMinutes(-55), now, London));
        Assert.Equal("yesterday at 21:30", Dates.When(new DateTimeOffset(2026, 11, 28, 21, 30, 0, TimeSpan.Zero), now, London));
        Assert.Equal("on 25 Nov at 19:46", Dates.When(new DateTimeOffset(2026, 11, 25, 19, 46, 0, TimeSpan.Zero), now, London));
        Assert.Equal("on 25 Nov 2025 at 19:46", Dates.When(new DateTimeOffset(2025, 11, 25, 19, 46, 0, TimeSpan.Zero), now, London));
    }

    // ── Counts ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Counts_take_the_right_plural()
    {
        Assert.Equal("1 film", Words.Count(1, "film"));
        Assert.Equal("2 films", Words.Count(2, "film"));
        Assert.Equal("0 films", Words.Count(0, "film"));
        Assert.Equal("1 recorded stage show", Words.Count(1, "recorded stage show"));
        Assert.Equal("1,234 films", Words.Count(1234, "film"));
    }

    private IRenderedComponent<FilmExpiryChecker.Web.Components.Pages.Cinemas> InCinemas(int currentMonths, params CinemaFilm[] worth)
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var settings = new CurrentSettings(data);
        var saved = settings.Load();
        saved.Cinemas.CurrentReleaseMonths = currentMonths;
        settings.Save(saved);
        var stage = new CinemaFilm("NT Live: Hay Fever", 2026, null, null, [Evening() with { Kind = "Stage" }]);
        var result = new CinemaSuggestionsResult(new WorthSeeingResult(worth, [], [], [stage], []), []);
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero), London);
        var service = new CinemaService((_, _) => Task.FromResult(result), settings, new LatestResults(data), clock, NullLogger<CinemaService>.Instance);
        service.ReadAsync().GetAwaiter().GetResult();
        _context.Services.AddSingleton(service);
        _context.Services.AddSingleton(settings);
        _context.Services.AddSingleton<TimeProvider>(clock);
        _context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));
        return _context.Render<FilmExpiryChecker.Web.Components.Pages.Cinemas>();
    }

    private static Screening Evening() => new("Phoenix", "Film", 1970, new DateTimeOffset(2026, 11, 30, 20, 0, 0, TimeSpan.Zero), "https://example.org/b");

    [Fact]
    public void In_cinemas_says_1_recorded_stage_show_and_the_last_month()
    {
        var page = InCinemas(1);

        Assert.Contains("released in the last month, 1 recorded stage show.", System.Text.RegularExpressions.Regex.Replace(page.Find(".cinema-rest").TextContent, @"\s+", " "));
    }

    // ── Ratings ─────────────────────────────────────────────────────────────────

    [Fact]
    public void In_cinemas_shows_a_missing_IMDb_score_as_a_dash_and_a_rated_film_its_votes_in_its_tooltip()
    {
        var rated = new CinemaFilm("High and Low", 1963, null, 1, [Evening()], new FilmDetails("High and Low", "high-and-low", 4.61, 240326, "tt0057565", 8.4, 74729));
        var unscored = new CinemaFilm("Obscure", 1971, null, 2, [Evening()], new FilmDetails("Obscure", "obscure", null, null, "tt0000002", null, null));

        var films = InCinemas(12, rated, unscored).FindAll(".cinema-film");

        var imdb = films.Single(f => f.TextContent.Contains("High and Low")).QuerySelector(".rating-imdb")!;
        Assert.Equal(("IMDb 8.4", "IMDb: 8.4 from 74,729 votes"), (imdb.TextContent, imdb.GetAttribute("title")));
        var letterboxd = films.Single(f => f.TextContent.Contains("High and Low")).QuerySelector(".rating-letterboxd")!;
        Assert.Equal(("Letterboxd 4.6", "Letterboxd: 4.6 from 240,326 ratings"), (letterboxd.TextContent, letterboxd.GetAttribute("title")));
        var none = films.Single(f => f.TextContent.Contains("Obscure"));
        Assert.Equal("IMDb –", none.QuerySelector(".rating-imdb")!.TextContent);
        Assert.Equal("Letterboxd –", none.QuerySelector(".rating-letterboxd")!.TextContent);
    }

    [Fact]
    public void A_rating_is_the_same_component_on_both_pages()
    {
        var rating = _context.Render<Rating>(p => p.Add(r => r.Source, "IMDb").Add(r => r.Score, 7.25).Add(r => r.Votes, 1));

        Assert.Equal("7.3", rating.Find(".rating-imdb").TextContent);   // one decimal, rounded
        Assert.Equal("IMDb: 7.3 from 1 vote", rating.Find(".rating-imdb").GetAttribute("title"));
    }
}
