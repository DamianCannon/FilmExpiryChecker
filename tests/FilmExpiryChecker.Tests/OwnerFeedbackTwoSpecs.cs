using System.Text.RegularExpressions;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Tests;

/// <summary>From the owner's use of the app, 1 Dec 2026: Results' "Since" heading, Trials' links, Settings' Save.</summary>
public sealed class OwnerFeedbackTwoSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static async Task<string> Styles(HttpClient client, string page)
    {
        var html = await client.GetStringAsync(page);
        var sheets = Regex.Matches(html, "<link rel=\"stylesheet\" href=\"([^\"]+\\.css)\"").Select(m => m.Groups[1].Value.TrimStart('/'));
        return string.Concat(await Task.WhenAll(sheets.Select(s => client.GetStringAsync("/" + s))));
    }

    // ── Results: "Since …" lines up with the headings under it ──────────────────

    [Fact]
    public async Task The_since_heading_has_no_padding_so_it_lines_up_with_the_headings_under_it()
    {
        using var app = new TestApp(dataRoot: _temp.Path).WithUser();

        var css = await Styles(app.CreateClient(), "/");

        // The group headings' bars are padded; this heading isn't a bar.
        Assert.Matches(@"\.since h2\[b-[^\]]+\]\s*\{[^}]*padding:\s*0\s*;", css);
    }

    // ── Trials: each service links to where its films and offers can be seen ─────

    private const int Netflix = 8, Mubi = 11, Curzon = 300, Unknown = 400;

    private static SavedFilm On(string title, int service) => new()
    {
        Film = new WatchlistFilm { Title = title, FilmId = title, Slug = title.ToLowerInvariant(), Year = 2000 },
        Offers = [new Offer { MonetizationType = "FLATRATE", Package = new OfferPackage { PackageId = service } }],
    };

    private SavedRun TrialsRun() => new()
    {
        RanAt = Now, Username = "example-user", Region = "GB", MyServices = { "8" }, ExpiringSoonDays = 60,
        Services =
        {
            new Package { PackageId = Netflix, ClearName = "Netflix" },
            new Package { PackageId = Mubi, ClearName = "MUBI", Slug = "mubi", SiteUrl = "https://mubi.com/en/gb/memberships" },
            new Package { PackageId = Curzon, ClearName = "Curzon Home Cinema", Slug = "curzon-home-cinema" },
            new Package { PackageId = Unknown, ClearName = "Old Service" },   // from a run before services had addresses
        },
        Films = { On("Ordet", Mubi), On("Sansho", Curzon), On("Kes", Unknown) },
    };

    [Fact]
    public async Task A_services_name_links_to_its_own_site_or_else_its_list_on_JustWatch_in_a_new_tab()
    {
        using var app = new TestApp(dataRoot: _temp.Path, time: new FixedClock(Now)).WithUser();
        new RunStore(app.Data).Save(TrialsRun());

        var page = await app.CreateClient().GetStringAsync("/trials");

        Assert.Matches("<h2[^>]*>\\s*<a href=\"https://mubi.com/en/gb/memberships\" target=\"_blank\" rel=\"noopener\"[^>]*>MUBI</a>", page);
        Assert.Matches("<h2[^>]*>\\s*<a href=\"https://www.justwatch.com/uk/provider/curzon-home-cinema\" target=\"_blank\"[^>]*>Curzon Home Cinema</a>", page);
        Assert.Matches("<h2[^>]*>\\s*Old Service\\s*<span", page);   // nowhere known to link to: just the name
    }

    [Fact]
    public async Task A_services_name_and_its_count_are_spaced_apart_linked_or_not()
    {
        using var app = new TestApp(dataRoot: _temp.Path, time: new FixedClock(Now)).WithUser();
        new RunStore(app.Data).Save(TrialsRun());

        var page = await app.CreateClient().GetStringAsync("/trials");
        var headings = Regex.Matches(page, "<h2[^>]*>(.*?)</h2>", RegexOptions.Singleline)
            .Select(m => Regex.Replace(Regex.Replace(m.Groups[1].Value, "<[^>]+>", ""), "\\s+", " ").Trim()).ToList();

        Assert.Contains("MUBI (1 film)", headings);
        Assert.Contains("Old Service (1 film)", headings);
    }

    [Theory]
    [InlineData("GB", "https://www.justwatch.com/uk/provider/curzon-home-cinema")]
    [InlineData("US", "https://www.justwatch.com/us/provider/curzon-home-cinema")]
    public void Without_a_site_of_its_own_a_service_links_to_JustWatch_in_its_country(string region, string expected)
    {
        Assert.Equal(expected, ServiceSite.For(new Package { Slug = "curzon-home-cinema" }, region));
    }

    [Fact]
    public void A_site_address_that_isnt_https_is_not_linked_to()
    {
        Assert.Null(ServiceSite.For(new Package { SiteUrl = "javascript:alert(1)" }, "GB"));
        Assert.Equal("https://www.justwatch.com/uk/provider/x", ServiceSite.For(new Package { SiteUrl = "http://x.example/", Slug = "x" }, "GB"));
    }

    // ── Where JustWatch says each service's site is ────────────────────────────

    private const string Packages = """{"data":{"packages":[{"id":"p11","packageId":11,"clearName":"MUBI","technicalName":"mubi","icon":""},{"id":"p8","packageId":8,"clearName":"Netflix","technicalName":"netflix","icon":""}]}}""";

    private const string Sites = """
        {"data":{"packages":[
          {"packageId":11,"slug":"mubi","planOffers":[
            {"title":"mubi monthly","standardWebURL":"https://mubi.com/en/gb"},
            {"title":"mubi monthy - trial","standardWebURL":"https://mubi.com/en/gb/memberships"}]},
          {"packageId":8,"slug":"netflix","planOffers":[]}]}}
        """;

    private JustWatchClient Client(Func<string, HttpResponseMessage> answer) =>
        new(new HttpClient(new FakeHttp(request => answer(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()))), "GB",
            new JustWatchCache(Path.Combine(_temp.Path, "jw.json"), 7), time: InstantWaits.Instance);

    [Fact]
    public async Task The_services_come_with_their_slug_and_a_trials_page_before_any_other_plans()
    {
        var client = Client(body => FakeHttp.Json(body.Contains("GetPackagesWithSites") ? Sites : Packages));

        var services = (await client.GetProvidersAsync()).ToDictionary(p => p.PackageId);

        Assert.Equal(("mubi", "https://mubi.com/en/gb/memberships"), (services[11].Slug, services[11].SiteUrl));
        Assert.Equal(("netflix", ""), (services[8].Slug, services[8].SiteUrl));   // no plans: Trials falls back to JustWatch
    }

    [Fact]
    public async Task If_JustWatch_wont_say_where_the_sites_are_the_services_still_load_only_without_them()
    {
        var client = Client(body => body.Contains("GetPackagesWithSites")
            ? new HttpResponseMessage((System.Net.HttpStatusCode)422)
            : FakeHttp.Json(Packages));

        var services = await client.GetProvidersAsync();

        Assert.Equal(2, services.Count);
        Assert.All(services, s => Assert.Equal("", s.SiteUrl));
    }

    // ── Settings: Save, Cancel and messages stay in view ───────────────────────

    [Fact]
    public async Task Settings_puts_Save_and_Cancel_in_the_footer_which_stays_at_the_foot_of_the_window()
    {
        using var app = new TestApp(dataRoot: _temp.Path).WithUser();
        var client = app.CreateClient();

        var page = await client.GetStringAsync("/settings");
        var css = await Styles(client, "/settings");

        var footer = Regex.Match(page, "<footer class=\"status-bar\"[^>]*>(.*?)</footer>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains("class=\"settings-bar\"", footer);
        Assert.Matches("<button type=\"submit\" form=\"settings-form\"", footer);
        Assert.Contains("<form id=\"settings-form\"", page);
        Assert.Matches(@"\.status-bar\[b-[^\]]+\]\s*\{[^}]*position:\s*sticky;[^}]*bottom:\s*0", css);
    }

    [Fact]
    public async Task Other_pages_have_nothing_extra_in_the_footer()
    {
        using var app = new TestApp(dataRoot: _temp.Path).WithUser();

        var page = await app.CreateClient().GetStringAsync("/");

        Assert.DoesNotContain("settings-bar", page);
    }
}
