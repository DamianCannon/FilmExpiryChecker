using Bunit;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>In cinemas says when its listings were read, can read them again, and shows when a read fails (#78).</summary>
public sealed class CinemaReadStatusSpecs : IDisposable
{
    // Monday 7 Jun 2027, 08:05 UTC: 09:05 in London (summer time).
    private static readonly DateTimeOffset Now = new(2027, 6, 7, 8, 5, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    private static Screening Evening(string? book = "https://example.org/book/1") =>
        new("Phoenix", "Chinatown", 1974, new DateTimeOffset(2027, 6, 7, 20, 0, 0, TimeSpan.FromHours(1)), book);   // listings give London time

    private static CinemaSuggestionsResult Found(Screening? showing = null) => new(
        new WorthSeeingResult([new CinemaFilm("Chinatown", 1974, null, 829, [showing ?? Evening()])], [], [], [], []), []);

    /// <summary>The page over a service whose reads do as told; the first read is done before it renders, if it works.</summary>
    private (IRenderedComponent<FilmExpiryChecker.Web.Components.Pages.Cinemas> Page, CinemaService Service) Page(
        Func<int, Task<CinemaSuggestionsResult>> read)
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var settings = new CurrentSettings(data);
        var clock = new FixedClock(Now, London);
        var reads = 0;
        var service = new CinemaService((_, _) => read(++reads), settings, new LatestResults(data), clock, NullLogger<CinemaService>.Instance);
        service.ReadAsync().GetAwaiter().GetResult();
        _context.Services.AddSingleton(service);
        _context.Services.AddSingleton(settings);
        _context.Services.AddSingleton<TimeProvider>(clock);
        _context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));
        return (_context.Render<FilmExpiryChecker.Web.Components.Pages.Cinemas>(), service);
    }

    [Fact]
    public void The_page_says_when_the_listings_were_read_in_London_time()
    {
        var (page, _) = Page(_ => Task.FromResult(Found()));

        Assert.Equal("Listings read today at 09:05", page.Find(".read-at").TextContent);
    }

    [Fact]
    public void Read_again_reads_and_is_disabled_until_the_read_ends()
    {
        var second = new TaskCompletionSource<CinemaSuggestionsResult>();
        var (page, _) = Page(n => n == 1 ? Task.FromResult(Found()) : second.Task);

        page.Find(".read-again").Click();

        page.WaitForAssertion(() =>
        {
            Assert.Equal("Reading…", page.Find(".read-again").TextContent.Trim());
            Assert.True(page.Find(".read-again").HasAttribute("disabled"));
        });
        second.SetResult(Found());
        page.WaitForAssertion(() =>
        {
            Assert.Equal("Read again", page.Find(".read-again").TextContent.Trim());
            Assert.False(page.Find(".read-again").HasAttribute("disabled"));
        });
    }

    [Fact]
    public void A_failed_read_after_a_good_one_says_so_and_still_lists_the_older_films()
    {
        var (page, _) = Page(n => n == 1 ? Task.FromResult(Found()) : throw new HttpRequestException("down"));

        page.Find(".read-again").Click();

        page.WaitForAssertion(() => Assert.Contains("couldn't be read again just now, so these are the ones read today at 09:05",
            page.Find(".cinema-stale").TextContent));
        Assert.StartsWith("Chinatown", Assert.Single(page.FindAll(".cinema-film h2")).TextContent.Trim());
    }

    [Fact]
    public void A_first_read_that_fails_says_so_and_offers_to_read_again()
    {
        var failing = true;   // opening the page tries again by itself: still failing then
        var (page, service) = Page(_ => failing ? throw new HttpRequestException("down") : Task.FromResult(Found()));

        page.WaitForAssertion(() => Assert.False(service.Reading));
        failing = false;
        Assert.StartsWith("The cinemas' listings couldn't be read.", page.Find(".notice--error").TextContent.Trim());
        page.Find(".notice--error .read-again").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".cinema-film")));
        Assert.Null(service.Failure);
    }

    [Fact]
    public void A_showing_with_no_booking_link_is_plain_text_not_a_link()
    {
        var (page, _) = Page(_ => Task.FromResult(Found(Evening(book: null))));

        var showing = page.Find(".showing");
        Assert.Equal("SPAN", showing.TagName);
        Assert.False(showing.HasAttribute("href"));
        Assert.Equal("20:00 Phoenix", showing.TextContent.Trim());
    }

    [Fact]
    public void While_first_reading_the_page_says_it_can_take_a_minute()
    {
        var first = new TaskCompletionSource<CinemaSuggestionsResult>();
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var settings = new CurrentSettings(data);
        var service = new CinemaService((_, _) => first.Task, settings, new LatestResults(data), new FixedClock(Now, London), NullLogger<CinemaService>.Instance);
        _ = service.ReadAsync();
        _context.Services.AddSingleton(service);
        _context.Services.AddSingleton(settings);
        _context.Services.AddSingleton<TimeProvider>(new FixedClock(Now, London));
        _context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));

        var page = _context.Render<FilmExpiryChecker.Web.Components.Pages.Cinemas>();

        Assert.Contains("The first time can take a minute", page.Find(".cinema-reading").TextContent);
        first.SetResult(Found());
    }
}
