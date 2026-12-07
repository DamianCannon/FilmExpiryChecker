using System.Web;
using Bunit;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>An "Add to Google Calendar" link for each showing (#89).</summary>
public sealed class CalendarLinkSpecs : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    private static Screening At(DateTimeOffset start, int? minutes = 100, string cinema = "JW3", string? book = "https://example.org/book/7") =>
        new(cinema, "Film", 1970, start, book, RunningMinutes: minutes);

    private static System.Collections.Specialized.NameValueCollection Query(string link)
    {
        Assert.StartsWith("https://calendar.google.com/calendar/render?action=TEMPLATE&", link);
        return HttpUtility.ParseQueryString(new Uri(link).Query);
    }

    [Fact]
    public void In_winter_the_times_are_given_in_UTC_from_the_start_to_the_end_of_the_film()
    {
        var link = CalendarLink.For(At(new DateTimeOffset(2026, 12, 5, 20, 0, 0, TimeSpan.Zero)), "Chinatown", 30);

        Assert.Equal("20261205T200000Z/20261205T214000Z", Query(link)["dates"]);
    }

    [Fact]
    public void In_summer_a_London_showing_at_20_00_is_19_00_UTC()
    {
        var link = CalendarLink.For(At(new DateTimeOffset(2027, 6, 5, 20, 0, 0, TimeSpan.FromHours(1))), "Chinatown", 30);

        Assert.Equal("20270605T190000Z/20270605T204000Z", Query(link)["dates"]);
    }

    [Fact]
    public void With_no_running_time_two_hours_are_allowed_and_the_event_says_so()
    {
        var query = Query(CalendarLink.For(At(new DateTimeOffset(2026, 12, 5, 20, 0, 0, TimeSpan.Zero), minutes: null), "Chinatown", 30));

        Assert.Equal("20261205T200000Z/20261205T220000Z", query["dates"]);
        Assert.Contains("Running time not known: 2 hours allowed.", query["details"]);
    }

    [Fact]
    public void The_event_has_the_film_the_cinemas_address_when_to_leave_and_where_to_book()
    {
        var query = Query(CalendarLink.For(At(new DateTimeOffset(2026, 12, 5, 20, 0, 0, TimeSpan.Zero)), "Chinatown", 30));

        Assert.Equal("Chinatown", query["text"]);
        Assert.Equal("JW3, 341-351 Finchley Road, London NW3 6ET", query["location"]);
        Assert.Equal("Leave by 19:30 (30 minutes to get there).\nBook: https://example.org/book/7", query["details"]);
    }

    [Fact]
    public void A_title_with_an_ampersand_and_accents_is_encoded()
    {
        var link = CalendarLink.For(At(new DateTimeOffset(2026, 12, 5, 20, 0, 0, TimeSpan.Zero)), "Amélie & Nino: Paris?", 30);

        Assert.Contains("&text=Am%C3%A9lie%20%26%20Nino%3A%20Paris%3F&", link);
        Assert.Equal("Amélie & Nino: Paris?", Query(link)["text"]);   // and reads back whole
    }

    [Fact]
    public async Task Each_showing_that_suits_has_the_link_opening_outside_the_app_and_one_already_in_the_calendar_doesnt()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var settings = new CurrentSettings(data);
        var saved = settings.Load();
        saved.Cinemas.Clashes = ClashDisplay.Grey;
        saved.Cinemas.TravelMinutes = 45;
        settings.Save(saved);
        var free = At(new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero));
        var busy = At(new DateTimeOffset(2026, 12, 1, 19, 30, 0, TimeSpan.Zero));
        var film = new CinemaFilm("Chinatown", 1974, null, 1, [busy, free]);
        var booked = new BusyTime(new DateTimeOffset(2026, 12, 1, 19, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 1, 21, 40, 0, TimeSpan.Zero), "Chinatown at JW3");
        var result = new CinemaSuggestionsResult(new WorthSeeingResult([film], [], [], [], []), [], [booked]);
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));
        var service = new CinemaService((_, _) => Task.FromResult(result), settings, new LatestResults(data), clock, NullLogger<CinemaService>.Instance);
        await service.ReadAsync();
        _context.Services.AddSingleton(service);
        _context.Services.AddSingleton(settings);
        _context.Services.AddSingleton<TimeProvider>(clock);
        _context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));

        var page = _context.Render<FilmExpiryChecker.Web.Components.Pages.Cinemas>();

        var link = Assert.Single(page.FindAll(".add-to-calendar"));   // the showing already in the calendar has none
        Assert.Contains("in your calendar (Chinatown at JW3)", page.Find(".showing--clash").TextContent);
        Assert.Equal(("_blank", "noopener"), (link.GetAttribute("target"), link.GetAttribute("rel")));
        Assert.Equal("20261202T200000Z/20261202T214000Z", Query(link.GetAttribute("href")!)["dates"]);
        Assert.StartsWith("Leave by 19:15 (45 minutes", Query(link.GetAttribute("href")!)["details"]);
    }
}
