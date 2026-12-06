using System.Text.RegularExpressions;
using FilmExpiryChecker.Launching;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Tests;

/// <summary>Every page has one heading and a title of its own; narrow windows still work (#80).</summary>
public sealed class PageLayoutSpecs
{
    private static TestApp WithARun(out string runId)
    {
        var app = new TestApp().WithUser();
        var run = new RunStore(app.Data).Save(new SavedRun
        {
            RanAt = new DateTimeOffset(2026, 11, 29, 6, 0, 0, TimeSpan.Zero), Username = "example-user", Region = "GB", MyServices = { "8" }, ExpiringSoonDays = 60,
            Films = { new SavedFilm { Film = new WatchlistFilm { Title = "Chinatown", FilmId = "1", Year = 1974 } } },
        });
        runId = run.Id;
        return app;
    }

    [Fact]
    public async Task Every_page_has_exactly_one_main_heading_and_a_title_naming_it()
    {
        using var app = WithARun(out var runId);
        var client = app.CreateClient();

        foreach (var page in new[] { "/", "/discover", "/trials", "/cinemas", "/history", "/settings", $"/history/{runId}" })
        {
            var html = await client.GetStringAsync(page);
            Assert.True(Regex.Matches(html, "<h1[ >]").Count == 1, $"{page} has {Regex.Matches(html, "<h1[ >]").Count} h1s");
            Assert.Matches("<title>Film Expiry Checker — [^<]+</title>", html);
        }
    }

    [Fact]
    public async Task The_pages_named_in_the_tabs_have_their_heading_for_screen_readers_only_and_one_bar_each()
    {
        using var app = WithARun(out var runId);
        var client = app.CreateClient();
        var parser = new AngleSharp.Html.Parser.HtmlParser();

        foreach (var page in new[] { "/", "/discover", "/trials", "/cinemas", "/history", "/settings" })
        {
            var html = parser.ParseDocument(await client.GetStringAsync(page));
            Assert.True(html.QuerySelector("h1")!.ClassList.Contains("visually-hidden"), $"{page}'s heading is shown: the tab already names it");
            Assert.True(html.QuerySelectorAll(".page-bar").Length == 1, $"{page} has {html.QuerySelectorAll(".page-bar").Length} bars");
        }
        // A past run's heading names the run, not the page: it stays.
        var run = parser.ParseDocument(await client.GetStringAsync($"/history/{runId}"));
        Assert.False(run.QuerySelector("h1")!.ClassList.Contains("visually-hidden"));
    }

    [Fact]
    public async Task The_results_page_is_titled_and_headed_Results()
    {
        using var app = WithARun(out _);

        var html = await app.CreateClient().GetStringAsync("/");

        Assert.Contains("<title>Film Expiry Checker — Results</title>", html);
        Assert.Matches("<h1[^>]*>Results</h1>", html);
    }

    [Fact]
    public async Task Tables_scroll_in_their_own_box_and_the_header_wraps_in_a_narrow_window()
    {
        using var app = WithARun(out _);
        var client = app.CreateClient();

        var results = await client.GetStringAsync("/");
        var history = await client.GetStringAsync("/history");
        var sheets = Regex.Matches(results, "<link rel=\"stylesheet\" href=\"([^\"]+\\.css)\"").Select(m => m.Groups[1].Value.TrimStart('/'));
        var css = string.Concat(await Task.WhenAll(sheets.Select(s => client.GetStringAsync("/" + s))));

        Assert.Matches("<div class=\"table-scroll\"[^>]*><table", results);
        Assert.Matches("<div class=\"table-scroll\"[^>]*><table class=\"history\"", history);
        Assert.Matches(@"\.table-scroll\s*\{[^}]*overflow-x:\s*auto", css);
        Assert.Matches(@"\.app-header\[b-[^\]]+\]\s*\{[^}]*flex-wrap:\s*wrap", css);
        Assert.Matches(@"\.app-main\[b-[^\]]+\]\s*\{[^}]*min-width:\s*0", css);   // else the grid grows to the widest table
    }

    // ── The window (in Launching, free of Windows Forms) ────────────────────────

    private static readonly Area Screen = new(0, 0, 1920, 1040);

    [Fact]
    public void The_first_time_the_window_opens_centred_at_its_first_size()
    {
        Assert.Equal(new Opening(null, false), WindowPlace.Choose(null, false, [Screen]));
    }

    [Fact]
    public void A_window_kept_smaller_than_800_by_500_opens_at_800_by_500_where_it_was()
    {
        var opening = WindowPlace.Choose(new Area(100, 50, 640, 300), false, [Screen]);

        Assert.Equal(new Area(100, 50, 800, 500), opening.Bounds);
    }

    [Fact]
    public void A_window_kept_on_a_screen_thats_gone_opens_centred_but_stays_maximised_if_it_was()
    {
        var opening = WindowPlace.Choose(new Area(2500, 100, 1200, 800), true, [Screen]);

        Assert.Equal(new Opening(null, true), opening);
    }

    [Fact]
    public void A_window_kept_on_screen_at_a_good_size_opens_just_as_it_was()
    {
        Assert.Equal(new Area(200, 100, 1300, 850), WindowPlace.Choose(new Area(200, 100, 1300, 850), false, [Screen]).Bounds);
    }
}
