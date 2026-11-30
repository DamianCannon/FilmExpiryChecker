using System.Text;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Tests;

/// <summary>From the owner's use of the app, 30 Nov 2026.</summary>
public sealed class OwnerFeedbackSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>A run with one film leaving Netflix (mine) in ten days: its group is "Leaving soon — your services".</summary>
    private static SavedRun Leaving() => new()
    {
        RanAt = Now, Username = "example-user", Region = "GB", MyServices = { "8" }, ExpiringSoonDays = 60,
        Services = { new Package { PackageId = 8, ClearName = "Netflix" } },
        Films =
        {
            new SavedFilm
            {
                Film = new WatchlistFilm { Title = "Amélie", FilmId = "1", Slug = "amelie", Year = 2001 },
                Offers = [new Offer { MonetizationType = "FLATRATE", Package = new OfferPackage { PackageId = 8 }, AvailableTo = "2026-12-10" }],
            },
        },
    };

    private TestApp AppWithRun()
    {
        var app = new TestApp(dataRoot: _temp.Path, time: new FixedClock(Now, instantWaits: true)).WithUser();
        new RunStore(app.Data).Save(Leaving());
        return app;
    }

    // ── CSV that Excel reads right ──────────────────────────────────────────────

    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    [Fact]
    public async Task A_downloaded_CSV_starts_with_the_UTF_8_mark_so_Excel_reads_the_dash_and_accents_right()
    {
        using var app = AppWithRun();

        var bytes = await app.CreateClient().GetByteArrayAsync("/download/latest.csv");

        Assert.Equal(Bom, bytes[..3]);
        var text = new UTF8Encoding(false).GetString(bytes[3..]);
        Assert.Contains("Leaving soon — your services", text);
        Assert.Contains("Amélie", text);
        Assert.False(text.Contains((char)0xFEFF), "a second mark");   // only the one, at the start (as a char: culture comparison ignores it)
    }

    [Fact]
    public void The_command_lines_CSV_file_starts_with_the_mark_too()
    {
        var results = Leaving().Group(new FixedClock(Now));

        var bytes = File.ReadAllBytes(new CsvReporter().Write(results, _temp.Path));

        Assert.Equal(Bom, bytes[..3]);
        Assert.Contains("Leaving soon — your services", new UTF8Encoding(false).GetString(bytes[3..]));
    }

    // ── Results and the title bar ───────────────────────────────────────────────

    [Fact]
    public async Task Results_has_no_download_link_and_History_still_has_one_for_each_run()
    {
        using var app = AppWithRun();
        var client = app.CreateClient();

        Assert.DoesNotContain("download/", await client.GetStringAsync("/"));
        Assert.Contains("Download CSV", await client.GetStringAsync("/history"));
    }

    [Fact]
    public async Task The_apps_name_in_the_title_bar_isnt_a_second_link_to_Results()
    {
        using var app = AppWithRun();

        var page = await app.CreateClient().GetStringAsync("/");

        Assert.Matches("<span class=\"app-name\"[^>]*>Film Expiry Checker</span>", page);
        Assert.DoesNotMatch("<a class=\"app-name\"", page);
    }

    // ── Cloudflare's check isn't an answer ──────────────────────────────────────

    private static FakeHttp Answering(string html) => new(_ =>
        new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { Content = new StringContent(html) });

    [Fact]
    public async Task A_film_page_answered_by_Cloudflares_check_is_not_taken_as_a_page_with_no_score()
    {
        var check = "<html><head><title>Just a moment...</title></head><body><script src=\"/cdn-cgi/challenge-platform/h/b/orchestrate\"></script></body></html>";

        var page = await new LetterboxdScraper(new HttpClient(Answering(check)), "example-user", time: InstantWaits.Instance)
            .TryFetchFilmPageAsync("at-the-death-house-door");

        Assert.False(page.Answered);   // so nothing is remembered, and it's read again next time
    }

    [Fact]
    public async Task A_plain_403_still_means_no_such_page()
    {
        var page = await new LetterboxdScraper(new HttpClient(Answering("<html><body>Forbidden</body></html>")), "example-user", time: InstantWaits.Instance)
            .TryFetchFilmPageAsync("no-such-film");

        Assert.True(page.Answered);
        Assert.Null(page.Rating);
    }
}
