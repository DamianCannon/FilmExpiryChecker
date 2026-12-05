using Bunit;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Components.Pages;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>The In cinemas page: films worth seeing at times that suit (#59).</summary>
public sealed class InCinemasSpecs : IDisposable
{
    // Monday 30 Nov 2026 and Saturday 5 Dec 2026, London winter time.
    private static DateTimeOffset Monday(int hour, int minute) => new(2026, 11, 30, hour, minute, 0, TimeSpan.Zero);
    private static DateTimeOffset Saturday(int hour, int minute) => new(2026, 12, 5, hour, minute, 0, TimeSpan.Zero);

    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    private static Screening At(DateTimeOffset start, string cinema = "Phoenix", string? book = "https://example.org/book/1") =>
        new(cinema, "Film", 1970, start, book);

    private static CinemaFilm Film(string title, double? letterboxd, params Screening[] showings) =>
        new(title, 1970, null, title.Length, showings.Select(s => s with { Title = title }).ToList(),
            new FilmDetails(title, title.ToLowerInvariant().Replace(' ', '-'), letterboxd, 100, "tt0000001", letterboxd + 4, 1000));

    private static readonly CinemaSettings Defaults = new();

    // ── Times that suit ─────────────────────────────────────────────────────────

    [Fact]
    public void On_a_weekday_18_30_is_too_early_and_19_00_suits()
    {
        Assert.False(CinemaPlan.Suits(At(Monday(18, 30)), Defaults));
        Assert.True(CinemaPlan.Suits(At(Monday(19, 0)), Defaults));
    }

    [Fact]
    public void At_a_weekend_11_00_suits()
    {
        Assert.True(CinemaPlan.Suits(At(Saturday(11, 0)), Defaults));
    }

    [Fact]
    public void Times_that_suit_follow_the_settings()
    {
        var settings = new CinemaSettings { WeekdaysFrom = "18:00", WeekendsFrom = "14:00" };

        Assert.True(CinemaPlan.Suits(At(Monday(18, 30)), settings));
        Assert.False(CinemaPlan.Suits(At(Saturday(11, 0)), settings));
    }

    [Fact]
    public void Times_with_seconds_as_the_app_windows_time_box_gives_them_still_filter()
    {
        var settings = new CinemaSettings { WeekdaysFrom = "18:00:00", WeekendsFrom = "12:00:00" };

        Assert.Equal((false, true, false, true),
            (CinemaPlan.Suits(At(Monday(16, 20)), settings), CinemaPlan.Suits(At(Monday(18, 0)), settings),
             CinemaPlan.Suits(At(Saturday(10, 0)), settings), CinemaPlan.Suits(At(Saturday(12, 0)), settings)));
    }

    [Fact]
    public void Times_are_saved_without_seconds()
    {
        var current = new FilmExpiryChecker.Web.Settings.CurrentSettings(new FilmExpiryChecker.Storage.DataFolder(_temp.Path));
        var settings = current.Load();
        settings.Cinemas.WeekdaysFrom = "18:00:00";
        settings.Cinemas.WeekendsFrom = "12:00:00";

        current.Save(settings);

        Assert.Equal(("18:00", "12:00"), (current.Load().Cinemas.WeekdaysFrom, current.Load().Cinemas.WeekendsFrom));
    }

    [Fact]
    public void A_film_with_no_showing_that_suits_isnt_suggested_and_the_rest_show_only_their_suitable_showings_by_day()
    {
        var plan = CinemaPlan.For(
            [Film("Afternoons only", 4.5, At(Monday(14, 0))), Film("Evenings", 3.0, At(Monday(14, 0)), At(Monday(19, 30)), At(Saturday(11, 0)))],
            Defaults, CinemaOrder.Rating);

        var evenings = Assert.Single(plan);
        Assert.Equal("Evenings", evenings.Film.Title);
        Assert.Equal([new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 5)], evenings.Days.Select(d => d.Day));
        Assert.Equal([Monday(19, 30)], evenings.Days[0].Showings.Select(s => s.Screening.Start));
    }

    // ── Order ───────────────────────────────────────────────────────────────────

    private static readonly CinemaFilm Best = Film("Best rated", 4.4, At(Saturday(20, 0)));
    private static readonly CinemaFilm Soonest = Film("Soonest", 3.1, At(Monday(19, 0)));
    private static readonly CinemaFilm Unrated = Film("Unrated", null, At(Monday(21, 0)));

    [Fact]
    public void Best_rated_first_puts_unrated_films_last()
    {
        Assert.Equal(["Best rated", "Soonest", "Unrated"], CinemaPlan.For([Unrated, Soonest, Best], Defaults, CinemaOrder.Rating).Select(p => p.Film.Title));
    }

    [Fact]
    public void Soonest_first_goes_by_the_first_showing_that_suits()
    {
        Assert.Equal(["Soonest", "Unrated", "Best rated"], CinemaPlan.For([Best, Unrated, Soonest], Defaults, CinemaOrder.Soonest).Select(p => p.Film.Title));
    }

    // ── The page ────────────────────────────────────────────────────────────────

    private static CinemaSuggestionsResult Result(params CinemaProblem[] problems) => new(
        new WorthSeeingResult([Soonest, Best], [Film("Seen one", 4.0, At(Monday(20, 0)))], [], [],
            [new CinemaFilm("Secret Screening", null, null, null, [At(Monday(20, 0), "Everyman")])]),
        problems);

    private IRenderedComponent<FilmExpiryChecker.Web.Components.Pages.Cinemas> Page(CinemaSuggestionsResult result)
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var settings = new CurrentSettings(data);
        var service = new CinemaService((_, _) => Task.FromResult(result), settings, new LatestResults(data), new FixedClock(Monday(9, 0)),
            NullLogger<CinemaService>.Instance);
        service.ReadAsync().GetAwaiter().GetResult();
        _context.Services.AddSingleton(service);
        _context.Services.AddSingleton(settings);
        _context.Services.AddSingleton<TimeProvider>(new FixedClock(Monday(9, 0)));
        _context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));
        return _context.Render<FilmExpiryChecker.Web.Components.Pages.Cinemas>();
    }

    [Fact]
    public void The_page_lists_each_film_with_its_ratings_and_showings_and_the_rest_apart()
    {
        var page = Page(Result());

        Assert.Equal(["Soonest", "Best rated"], page.FindAll(".cinema-film h2 a").Select(a => a.TextContent));   // soonest first, the usual
        var best = page.FindAll(".cinema-film")[1];
        Assert.Equal("Letterboxd 4.4", best.QuerySelector(".rating-letterboxd")!.TextContent);
        Assert.Equal("Sat 5 Dec", best.QuerySelector(".day")!.TextContent);
        Assert.Contains("20:00 Phoenix", best.QuerySelector(".showing")!.TextContent);
        Assert.Contains("1 film you've seen", page.Find(".cinema-rest").TextContent);
        Assert.Contains("Secret Screening: Everyman", page.Find(".unidentified").TextContent);
        Assert.Equal(ClusterflickListings.Credit, page.Find(".credit").TextContent);
    }

    [Fact]
    public void A_booking_link_opens_outside_the_app_in_the_usual_browser()
    {
        var showing = Page(Result()).Find(".showing");

        // A new-window link to another site: the launcher's window hands those to the usual browser.
        Assert.Equal("https://example.org/book/1", showing.GetAttribute("href"));
        Assert.Equal("_blank", showing.GetAttribute("target"));
        Assert.Equal("noopener", showing.GetAttribute("rel"));
    }

    [Fact]
    public void A_cinema_that_couldnt_be_read_is_named()
    {
        var page = Page(Result(new CinemaProblem("Vue", "Vue: its website couldn't be reached.")));

        Assert.Equal("Vue: its website couldn't be reached.", page.Find(".cinema-problem").TextContent);
        Assert.Equal(2, page.FindAll(".cinema-film").Count);
    }

    [Fact]
    public void Choosing_best_rated_first_reorders_the_films()
    {
        var page = Page(Result());

        page.Find(".order select").Change(CinemaOrder.Rating.ToString());

        Assert.Equal(["Best rated", "Soonest"], page.FindAll(".cinema-film h2 a").Select(a => a.TextContent));
    }

    [Fact]
    public void Soonest_first_is_the_usual_order_and_films_showing_at_the_same_time_go_by_title()
    {
        var zebra = Film("Zebra", 3.0, At(Monday(20, 0)));
        var apple = Film("Apple", 4.0, At(Monday(20, 0)));

        Assert.Equal(["Apple", "Zebra"], CinemaPlan.For([zebra, apple], Defaults, CinemaOrder.Soonest).Select(p => p.Film.Title));
        Assert.Equal(CinemaOrder.Soonest, FilmExpiryChecker.Config.DisplaySettings.Parse(new FilmExpiryChecker.Config.AppSettings().Display.InCinemasOrder, CinemaOrder.Rating));
    }

    // ── Kept up to date ─────────────────────────────────────────────────────────

    [Fact]
    public async Task The_cinemas_are_read_again_after_each_daily_refresh_and_not_more_than_hourly_otherwise()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var latest = new LatestResults(data);
        var reads = 0;
        var service = new CinemaService((_, _) => { reads++; return Task.FromResult(Result()); }, new CurrentSettings(data), latest,
            new FixedClock(Monday(9, 0)), NullLogger<CinemaService>.Instance);

        await service.ReadAsync();
        await service.ReadAsync();                        // opened again within the hour
        var reread = CinemaReads.Next(service);
        latest.Replace(new SavedRun { RanAt = Monday(9, 0) });   // the daily refresh finished
        await reread;

        Assert.Equal(2, reads);
    }
}
