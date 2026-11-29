using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Bunit;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Components.Results;
using Microsoft.Extensions.DependencyInjection;

namespace FilmExpiryChecker.Tests;

/// <summary>The command line's HTML report has caught up with the Results page (#82).</summary>
public sealed class HtmlReportSpecs : IDisposable
{
    // Sunday 29 Nov 2026, 07:12 in London.
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 7, 12, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    private static IDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private static IDocument Report(params FilmResult[] results) => Parse(HtmlReporter.Html(results, Now, London));

    private static FilmResult Film(string title, FilmCategory category, DateTime? leaving = null, string? staysOn = null,
        double? imdb = null, double? letterboxd = null, string? imdbId = null) => new()
    {
        Film = new WatchlistFilm { Title = title, FilmId = title, Slug = title.ToLowerInvariant(), Year = 1974 },
        Category = category, EarliestExpiry = leaving, StaysOn = staysOn,
        ImdbScore = imdb, ImdbId = imdbId, LetterboxdRating = letterboxd,
        MyServiceOffers = category is FilmCategory.LeavingSoonMyServices or FilmCategory.AvailableMyServices
            ? [new ServiceOffer { ServiceName = "Netflix" }] : [],
    };

    private static readonly DateTime Dec10 = new(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Each_film_shows_its_IMDb_and_Letterboxd_ratings_and_a_dash_when_there_isnt_one()
    {
        var rows = Report(
                Film("Chinatown", FilmCategory.AvailableMyServices, imdb: 8.2, letterboxd: 4.31, imdbId: "tt0071315"),
                Film("Obscure", FilmCategory.AvailableMyServices))
            .QuerySelectorAll("h2.cat3 + table tr").Skip(1).ToList();

        var imdb = rows[0].QuerySelector(".imdb a")!;
        Assert.Equal(("8.2", "https://www.imdb.com/title/tt0071315/"), (imdb.TextContent, imdb.GetAttribute("href")));
        Assert.Equal("4.3", rows[0].QuerySelector(".letterboxd")!.TextContent);
        Assert.Equal(("–", "–"), (rows[1].QuerySelector(".imdb")!.TextContent, rows[1].QuerySelector(".letterboxd")!.TextContent));
    }

    [Fact]
    public void A_last_chance_and_a_film_staying_elsewhere_are_marked_as_on_the_page()
    {
        var rows = Report(
                Film("Heat", FilmCategory.LeavingSoonMyServices, leaving: Dec10),
                Film("Ronin", FilmCategory.LeavingSoonMyServices, leaving: Dec10, staysOn: "BBC iPlayer"))
            .QuerySelectorAll("h2.cat1 + table tr").Skip(1).ToList();

        Assert.Equal("last chance", rows[0].QuerySelector(".badge.last-chance")!.TextContent);
        Assert.Equal("stays on BBC iPlayer", rows[1].QuerySelector(".badge.stays")!.TextContent);
    }

    [Fact]
    public void It_says_1_film_and_uses_the_apps_words()
    {
        var page = Report(Film("Chinatown", FilmCategory.AvailableMyServices));

        Assert.EndsWith("(1 film)", page.QuerySelector("h2.cat3")!.TextContent);
        Assert.Contains("Films on your watchlist: 1", page.QuerySelector(".summary")!.TextContent);
        Assert.DoesNotContain("Total watchlist films", page.Body!.TextContent);
    }

    [Fact]
    public void Its_title_gives_a_readable_date_in_London_time()
    {
        Assert.Equal("Film Expiry Report — 29 Nov 2026, 07:12", Report(Film("Chinatown", FilmCategory.AvailableMyServices)).Title);
    }

    [Fact]
    public void Days_left_are_counted_from_the_clock_it_is_given()
    {
        var leaving = Film("Heat", FilmCategory.LeavingSoonMyServices, leaving: Dec10);

        var fromNow = Parse(HtmlReporter.Html([leaving], Now, London)).QuerySelectorAll("h2.cat1 + table tr")[1];
        var fromDec9 = Parse(HtmlReporter.Html([leaving], new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero), London)).QuerySelectorAll("h2.cat1 + table tr")[1];

        Assert.Equal("11d", fromNow.QuerySelectorAll("td")[3].TextContent);
        Assert.Equal("1d", fromDec9.QuerySelectorAll("td")[3].TextContent);
        Assert.Equal("expiry-urgent", fromNow.QuerySelectorAll("td")[3].ClassName);
    }

    [Fact]
    public void Writing_the_report_names_its_file_by_the_clocks_London_time()
    {
        var path = new HtmlReporter().Write([Film("Chinatown", FilmCategory.AvailableMyServices)], _temp.Path, new FixedClock(Now, London));

        Assert.Equal("film-expiry-2026-11-29_0712.html", Path.GetFileName(path));
    }

    // ── The page and the report agree ───────────────────────────────────────────

    /// <summary>A run with a film in each of the seven groups: Netflix (8) is mine, MUBI (9) isn't.</summary>
    private static SavedRun EveryGroup()
    {
        Offer On(int package, string type = "FLATRATE", string? until = null) =>
            new() { MonetizationType = type, Package = new OfferPackage { PackageId = package }, AvailableTo = until };
        SavedFilm Saved(string title, List<Offer>? offers) =>
            new() { Film = new WatchlistFilm { Title = title, FilmId = title, Slug = title.ToLowerInvariant(), Year = 1974 }, Offers = offers };
        return new SavedRun
        {
            Id = "r1", RanAt = Now, Username = "example-user", Region = "GB", MyServices = { "8" }, ExpiringSoonDays = 60,
            Services = { new Package { PackageId = 8, ClearName = "Netflix" }, new Package { PackageId = 9, ClearName = "MUBI" } },
            Films =
            {
                Saved("Leaving mine", [On(8, until: "2026-12-10")]),
                Saved("Leaving other", [On(9, until: "2026-12-10")]),
                Saved("On mine", [On(8)]),
                Saved("On other", [On(9)]),
                Saved("Rent only", [On(9, "RENT")]),
                Saved("Nowhere", []),
                Saved("Not found", null),
            },
        };
    }

    [Fact]
    public void The_page_and_the_report_give_each_group_the_same_heading_and_columns()
    {
        var run = EveryGroup();
        _context.Services.AddSingleton<TimeProvider>(new FixedClock(Now, London));
        var page = _context.Render<ResultsView>(p => p.Add(v => v.Run, run));
        var report = Parse(HtmlReporter.Html(run.Group(new FixedClock(Now, London)), Now, London));

        var pageGroups = page.FindAll("section.category").Select(s => (
            Css: s.ClassList.Single(c => System.Text.RegularExpressions.Regex.IsMatch(c, @"^cat\d$")),
            Heading: s.QuerySelector("h2")!.TextContent.Trim(),
            Columns: string.Join("|", s.QuerySelectorAll("th").Select(th => th.TextContent.Trim())))).ToList();
        var reportGroups = report.QuerySelectorAll("h2").Select(h => (
            Css: h.ClassName!,
            Heading: h.TextContent.Trim(),
            Columns: string.Join("|", h.NextElementSibling!.QuerySelectorAll("th").Select(th => th.TextContent.Trim())))).ToList();

        Assert.Equal(7, pageGroups.Count);
        Assert.Equal(pageGroups, reportGroups);
    }
}
