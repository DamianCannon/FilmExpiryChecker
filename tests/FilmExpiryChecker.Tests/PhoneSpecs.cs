using System.Text;
using System.Text.RegularExpressions;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Discover;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Phone;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace FilmExpiryChecker.Tests;

/// <summary>
/// Discover on a phone on the home network (#113): only the phone pages answer on its port, they're plain pages with
/// no Blazor script, their buttons need an antiforgery token, and only this PC's own names are accepted. No test
/// listens on any port: requests are given their port, as Kestrel would.
/// </summary>
public sealed class PhoneSpecs : IDisposable
{
    private const int PhonePort = 5081;
    private const int PcPort = 5187;
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly string PhoneHost = $"{PhoneAccess.LocalName}:{PhonePort}";

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private DataFolder Data => new(_temp.Path);

    /// <summary>The app with the phone on (or off), a catalogue of two films, and Netflix as the service.</summary>
    private TestApp App(bool phone = true)
    {
        var app = new TestApp(dataRoot: _temp.Path).WithUser();
        var settings = SettingsStore.Load(Data.SettingsFile);
        settings.Phone.Enabled = phone;
        settings.Phone.Port = PhonePort;
        SettingsStore.Save(Data.SettingsFile, settings);
        new CatalogueStore(Data).Save(new Catalogue
        {
            Format = Catalogue.CurrentFormat, FetchedAt = Now, Region = "GB", Services = ["8"], MinImdbVotes = 5000,
            Films =
            [
                new CatalogueFilm
                {
                    Id = "tm1", Title = "Heat", Year = 1995, ImdbId = "tt0113277", ImdbScore = 8.3, ImdbVotes = 700_000, Runtime = 170,
                    Services = [8], Links = new() { [8] = "https://www.netflix.com/title/70060011" }, Genres = ["crm"], Synopsis = "A thief & a detective.",
                },
                new CatalogueFilm { Id = "tm2", Title = "Paperman", Year = 2012, ImdbScore = 8.2, ImdbVotes = 30_000, Runtime = 7, Services = [8] },
            ],
        });
        return app;
    }

    private sealed record Answer(int Status, string Body, IHeaderDictionary Headers)
    {
        public string? Location => Headers.Location.FirstOrDefault();
    }

    private static async Task<Answer> Send(TestApp app, string method, string path, int port = PhonePort, string? host = null,
        IDictionary<string, string>? form = null, string? cookie = null)
    {
        var context = await app.Server.SendAsync(c =>
        {
            c.Request.Method = method;
            var query = path.IndexOf('?');
            c.Request.Path = query < 0 ? path : path[..query];
            if (query >= 0) c.Request.QueryString = new QueryString(path[query..]);
            c.Request.Host = new HostString(host ?? (port == PhonePort ? PhoneHost : $"127.0.0.1:{port}"));
            c.Connection.LocalPort = port;
            if (cookie is not null) c.Request.Headers.Cookie = cookie;
            if (form is not null)
            {
                var body = string.Join("&", form.Select(f => $"{Uri.EscapeDataString(f.Key)}={Uri.EscapeDataString(f.Value)}"));
                c.Request.ContentType = "application/x-www-form-urlencoded";
                c.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            }
        });
        var text = await new StreamReader(context.Response.Body).ReadToEndAsync();
        return new Answer(context.Response.StatusCode, text, context.Response.Headers);
    }

    /// <summary>The phone page, and what its forms need: the antiforgery cookie and the hidden field.</summary>
    private static async Task<(Answer Page, string Cookie, string Field, string Token)> Open(TestApp app)
    {
        var page = await Send(app, "GET", "/phone");
        var cookie = page.Headers.SetCookie.Select(c => c!.Split(';')[0]).Single(c => c.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal));
        var hidden = Regex.Match(page.Body, @"<input type=""hidden"" name=""(?<name>[^""]+)"" value=""(?<value>[^""]+)""");
        return (page, cookie, hidden.Groups["name"].Value, System.Net.WebUtility.HtmlDecode(hidden.Groups["value"].Value));
    }

    private static async Task<Answer> Post(TestApp app, string action, string film = "", string which = "", bool withToken = true)
    {
        var (_, cookie, field, token) = await Open(app);
        var form = new Dictionary<string, string> { ["film"] = film, ["which"] = which };
        if (withToken) form[field] = token;
        return await Send(app, "POST", $"/phone/{action}", form: form, cookie: cookie);
    }

    // ── The filter panel (#134) ────────────────────────────────────────────────

    private static async Task<Answer> ApplyFilters(TestApp app, params (string Name, string Value)[] fields)
    {
        var (_, cookie, field, token) = await Open(app);
        var form = fields.ToDictionary(f => f.Name, f => f.Value);
        form[field] = token;
        return await Send(app, "POST", "/phone/filters", form: form, cookie: cookie);
    }

    [Fact]
    public async Task Pinned_only_is_applied_with_show_along_with_the_other_choices()
    {
        using var app = App();

        await ApplyFilters(app, ("service", ""), ("minutes", "120"), ("score", "7.0"), ("pinned", "on"));
        var ticked = SettingsStore.Load(Data.SettingsFile).Display;
        var page = (await Send(app, "GET", "/phone")).Body;
        await ApplyFilters(app, ("service", ""), ("minutes", "120"), ("score", "7.0"));
        var unticked = SettingsStore.Load(Data.SettingsFile).Display;

        Assert.Equal((7.0, 120, true, true, false),
            (ticked.DiscoverMinScore, ticked.DiscoverMaxMinutes, ticked.DiscoverPinnedOnly,
             Regex.IsMatch(page, @"<input[^>]*id=""phone-pinned""[^>]*checked"), unticked.DiscoverPinnedOnly));
    }

    [Fact]
    public async Task Pinned_only_is_part_of_the_filters_form_not_a_form_of_its_own()
    {
        using var app = App();

        var page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument((await Send(app, "GET", "/phone")).Body);
        var pinned = page.QuerySelector("#phone-pinned")!;

        Assert.Equal(("checkbox", "pinned", "filters", null),
            (pinned.GetAttribute("type"), pinned.GetAttribute("name"), pinned.GetAttribute("form"), pinned.Closest("form")?.GetAttribute("action")));
    }

    // ── Services unticked since the last refresh (#131) ────────────────────────

    [Fact]
    public async Task The_phone_page_drops_an_unticked_services_films_as_soon_as_settings_are_saved()
    {
        using var app = App();
        var catalogue = new CatalogueStore(Data).Load();
        catalogue.Films.Add(new CatalogueFilm { Id = "tm3", Title = "Prime only", Year = 2001, ImdbScore = 7.0, ImdbVotes = 9_000, Runtime = 100, Services = [9] });
        new CatalogueStore(Data).Save(catalogue);
        void Tick(params string[] services) =>
            app.Services.GetRequiredService<FilmExpiryChecker.Web.Settings.CurrentSettings>().Save(With(services));
        AppSettings With(string[] services)
        {
            var settings = SettingsStore.Load(Data.SettingsFile);
            settings.JustWatch.MyServices = services.ToList();
            return settings;
        }

        Tick("8", "9");
        var ticked = (await Send(app, "GET", "/phone")).Body.Contains("id=\"film-tm3\"", StringComparison.Ordinal);
        Tick("8");
        var unticked = (await Send(app, "GET", "/phone")).Body.Contains("id=\"film-tm3\"", StringComparison.Ordinal);

        Assert.Equal((true, false), (ticked, unticked));
    }

    // ── Where the phone listens ────────────────────────────────────────────────

    [Fact]
    public void With_the_phone_off_only_the_configured_address_is_listened_on() =>
        Assert.Null(PhoneAccess.Endpoints("http://127.0.0.1:5187", new PhoneSettings { Enabled = false, Port = PhonePort }));

    [Fact]
    public void With_the_phone_on_the_configured_addresses_are_kept_and_every_address_listens_on_the_phone_port() =>
        Assert.Equal("127.0.0.1:5187 localhost:5090 *:5081",
            string.Join(" ", PhoneAccess.Endpoints("http://127.0.0.1:5187;http://localhost:5090", new PhoneSettings { Enabled = true, Port = PhonePort })!
                .Select(e => $"{e.Host}:{e.Port}")));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_app_sets_up_where_it_listens_with_the_phone_on_or_off(bool phone)
    {
        using var app = App(phone);

        // Kestrel's endpoints are only recorded here, not opened: the in-memory test server listens on nothing.
        var options = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>>();

        Assert.Null(Record.Exception(() => options.Value));
    }

    // ── Only the phone pages on the phone's port ───────────────────────────────

    [Theory]
    [InlineData("/settings")]
    [InlineData("/history")]
    [InlineData("/trials")]
    [InlineData("/cinemas")]
    [InlineData("/discover")]
    [InlineData("/Error")]
    [InlineData("/not-found")]
    [InlineData("/download/latest.csv")]
    [InlineData("/_framework/blazor.web.js")]
    [InlineData("/app.css")]
    public async Task On_the_phone_port_the_apps_other_addresses_are_not_found_with_no_blazor_script(string path)
    {
        using var app = App();

        var answer = await Send(app, "GET", path);

        Assert.Equal((404, false), (answer.Status, answer.Body.Contains("blazor.web.js", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("/_blazor/negotiate?negotiateVersion=1")]
    [InlineData("/_blazor")]
    public async Task On_the_phone_port_the_live_connection_is_refused(string path)
    {
        using var app = App();

        Assert.Equal(404, (await Send(app, "POST", path)).Status);
    }

    [Fact]
    public async Task On_the_phone_port_the_start_redirects_to_the_phone_discover_which_answers()
    {
        using var app = App();

        var start = await Send(app, "GET", "/");
        var page = await Send(app, "GET", "/phone");

        Assert.Equal((302, "/phone", 200), (start.Status, start.Location, page.Status));
    }

    [Fact]
    public async Task On_the_pcs_own_port_the_app_is_as_before()
    {
        using var app = App();

        Assert.Equal(200, (await Send(app, "GET", "/settings", port: PcPort)).Status);
    }

    // ── Host names ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task On_the_phone_port_only_this_pcs_own_names_are_accepted()
    {
        using var app = App();

        var other = await Send(app, "GET", "/phone", host: $"films.attacker.example:{PhonePort}");
        var local = await Send(app, "GET", "/phone", host: PhoneHost);

        Assert.Equal((400, 200), (other.Status, local.Status));
    }

    [Fact]
    public async Task On_the_pcs_own_port_the_phones_name_is_still_refused_and_its_own_accepted()
    {
        using var app = App();

        var phoneName = await Send(app, "GET", "/", port: PcPort, host: PhoneHost.Replace($":{PhonePort}", $":{PcPort}", StringComparison.Ordinal));
        var own = await Send(app, "GET", "/", port: PcPort, host: $"127.0.0.1:{PcPort}");

        Assert.Equal((400, 200), (phoneName.Status, own.Status));
    }

    // ── The page ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_phone_discover_has_no_blazor_script_and_shows_each_cards_links_and_buttons()
    {
        using var app = App();

        var (page, _, field, _) = await Open(app);
        var heat = page.Body[page.Body.IndexOf("id=\"film-tm1\"", StringComparison.Ordinal)..];
        heat = heat[..heat.IndexOf("</article>", StringComparison.Ordinal)];
        var titleHref = Regex.Match(heat, @"<h2>\s*<a href=""(?<href>[^""]+)""").Groups["href"].Value;
        var serviceHref = Regex.Match(heat, @"<a class=""watch service[^""]*"" href=""(?<href>[^""]+)""").Groups["href"].Value;

        Assert.Equal((false, "https://www.netflix.com/title/70060011", "https://www.netflix.com/title/70060011", 3, true, true, true, true, true),
            (page.Body.Contains("blazor.web.js", StringComparison.Ordinal),
             titleHref, serviceHref,
             Regex.Matches(heat, $@"<input type=""hidden"" name=""{Regex.Escape(field)}"" value=""[^""]+""").Count,   // each button's form has its token
             heat.Contains("href=\"https://letterboxd.com/imdb/tt0113277/\"", StringComparison.Ordinal),
             heat.Contains("A thief &amp; a detective.", StringComparison.Ordinal),
             heat.Contains("action=\"/phone/pin\"", StringComparison.Ordinal),
             heat.Contains("action=\"/phone/never\"", StringComparison.Ordinal),
             heat.Contains("action=\"/phone/not-now\"", StringComparison.Ordinal)));
    }

    // ── The buttons, with antiforgery ──────────────────────────────────────────

    [Theory]
    [InlineData("pin")]
    [InlineData("never")]
    [InlineData("not-now")]
    public async Task A_button_without_its_antiforgery_token_is_refused_and_does_nothing(string action)
    {
        using var app = App();

        var answer = await Post(app, action, "tm1", withToken: false);

        Assert.Equal((400, 0, 0, 0),
            (answer.Status, new PinnedFilmStore(Data).All().Count, new SkippedFilmStore(Data).All().Count, new NotNowFilmStore(Data).All().Count));
    }

    [Fact]
    public async Task Pin_with_its_token_pins_the_film_and_goes_back_to_its_card()
    {
        using var app = App();

        var answer = await Post(app, "pin", "tm1");

        Assert.Equal((303, "/phone#film-tm1", "tm1"), (answer.Status, answer.Location, string.Join(" ", new PinnedFilmStore(Data).Ids())));
    }

    [Fact]
    public async Task Never_and_not_now_with_their_tokens_hide_their_films_and_the_page_no_longer_shows_them()
    {
        using var app = App();

        var never = await Post(app, "never", "tm1");
        var notNow = await Post(app, "not-now", "tm2");
        var (page, _, _, _) = await Open(app);

        Assert.Equal((303, 303, "tm1", "tm2", false, false),
            (never.Status, notNow.Status, string.Join(" ", new SkippedFilmStore(Data).Ids()), string.Join(" ", new NotNowFilmStore(Data).All().Select(f => f.Id)),
             page.Body.Contains("id=\"film-tm1\"", StringComparison.Ordinal), page.Body.Contains("id=\"film-tm2\"", StringComparison.Ordinal)));
    }

    /// <summary>One card's markup, from its opening tag to its end.</summary>
    private static string CardHtml(string body, string id)
    {
        var start = body.LastIndexOf("<article", body.IndexOf($"id=\"film-{id}\"", StringComparison.Ordinal), StringComparison.Ordinal);
        return body[start..(body.IndexOf("</article>", start, StringComparison.Ordinal))];
    }

    // ── The phone layout (owner's review of #113) ──────────────────────────────

    [Fact]
    public async Task The_score_is_the_pin_lit_and_unpinning_once_pinned_and_the_card_has_a_red_edge()
    {
        using var app = App();
        var (before, _, _, _) = await Open(app);

        await Post(app, "pin", "tm1");
        var (after, _, _, _) = await Open(app);
        var was = CardHtml(before.Body, "tm1");
        var now = CardHtml(after.Body, "tm1");

        Assert.Equal(("action=\"/phone/pin\"", "aria-pressed=\"false\"", "card--plain", "action=\"/phone/unpin\"", "aria-pressed=\"true\"", "card--pinned", "8.3"),
            (Regex.Match(was, @"action=""/phone/u?n?pin""").Value, Regex.Match(was, @"class=""score"" aria-pressed=""\w+""").Value[14..], Regex.Match(was, @"card--\w+").Value,
             Regex.Match(now, @"action=""/phone/u?n?pin""").Value, Regex.Match(now, @"class=""score"" aria-pressed=""\w+""").Value[14..], Regex.Match(now, @"card--\w+").Value,
             Regex.Match(now, @"<span class=""score-value"">([^<]+)</span>").Groups[1].Value));
    }

    [Fact]
    public async Task Never_lands_on_the_next_card_with_an_undo_naming_the_film_and_undo_brings_it_back()
    {
        using var app = App();

        var never = await Post(app, "never", "tm1");
        var landed = await Send(app, "GET", never.Location![..never.Location!.IndexOf('#')]);
        var undo = Regex.Match(landed.Body, @"<form class=""undo""[^>]*action=""(?<action>[^""]+)"".*?<span>(?<text>.*?)</span>", RegexOptions.Singleline);
        await Post(app, "bring-back", "tm1");

        Assert.Equal(("/phone?undo=never&film=tm1#film-tm2", "/phone/bring-back", "Never: <b>Heat (1995)</b>", 0),
            (never.Location, undo.Groups["action"].Value, undo.Groups["text"].Value, new SkippedFilmStore(Data).All().Count));
    }

    [Fact]
    public async Task Not_now_offers_undo_by_bringing_it_back_now()
    {
        using var app = App();

        var notNow = await Post(app, "not-now", "tm2");
        var landed = await Send(app, "GET", notNow.Location![..notNow.Location!.IndexOf('#')]);

        Assert.Equal(("/phone?undo=not-now&film=tm2#film-tm1", true),
            (notNow.Location, landed.Body.Contains("action=\"/phone/bring-back-now\"", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("/phone?undo=never&film=tm1")]                    // not skipped
    [InlineData("/phone?undo=not-now&film=tm1")]                  // not put off
    [InlineData("/phone?undo=bring-back&film=tm1")]               // not an undo
    [InlineData("/phone?undo=never&film=%3Cb%3EHi%3C%2Fb%3E")]    // not a film at all
    public async Task Undo_is_offered_only_for_a_film_hidden_that_way(string address)
    {
        using var app = App();

        var page = await Send(app, "GET", address);

        Assert.Equal((200, false), (page.Status, page.Body.Contains("class=\"undo\"", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_watchlist_film_has_a_gold_edge_and_says_so_in_a_tag()
    {
        using var app = App();
        new RunStore(Data).Save(new SavedRun
        {
            RanAt = Now, Username = "example-user", Region = "GB", ExpiringSoonDays = 14, MyServices = ["8"],
            Services = [new FilmExpiryChecker.JustWatch.Package { PackageId = 8, ClearName = "Netflix" }],
            Films = [new SavedFilm { Film = new FilmExpiryChecker.Letterboxd.WatchlistFilm { Title = "Heat", FilmId = "1", Slug = "heat" }, Offers = [],
                Match = new FilmExpiryChecker.JustWatch.TitleMatch("tm1", "Heat", null, null, null, null) }],
        });

        var (page, _, _, _) = await Open(app);
        var heat = CardHtml(page.Body, "tm1");

        var tag = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(page.Body).QuerySelector("#film-tm1 .on-watchlist");

        Assert.Equal(("card--watchlist", "★ Watchlist", false),
            (Regex.Match(heat, @"card--\w+").Value, tag?.TextContent, tag?.ClassList.Contains("visually-hidden") ?? true));
    }

    [Fact]
    public async Task A_watchlist_film_that_is_leaving_has_the_red_edge_and_still_the_watchlist_tag()
    {
        using var app = App();
        var catalogue = new CatalogueStore(Data).Load();
        catalogue.Films.Single(f => f.Id == "tm1").Leaving[8] = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        new CatalogueStore(Data).Save(catalogue);
        new RunStore(Data).Save(new SavedRun
        {
            RanAt = Now, Username = "example-user", Region = "GB", ExpiringSoonDays = 14, MyServices = ["8"],
            Services = [new FilmExpiryChecker.JustWatch.Package { PackageId = 8, ClearName = "Netflix" }],
            Films = [new SavedFilm { Film = new FilmExpiryChecker.Letterboxd.WatchlistFilm { Title = "Heat", FilmId = "1", Slug = "heat" }, Offers = [],
                Match = new FilmExpiryChecker.JustWatch.TitleMatch("tm1", "Heat", null, null, null, null) }],
        });

        var card = new AngleSharp.Html.Parser.HtmlParser().ParseDocument((await Send(app, "GET", "/phone")).Body).QuerySelector("#film-tm1")!;

        Assert.Equal((true, "★ Watchlist"), (card.ClassList.Contains("card--leaving"), card.QuerySelector(".on-watchlist")?.TextContent));
    }

    [Fact]
    public async Task The_phone_says_the_same_filter_choices_and_actions_as_the_desktop_and_shows_the_edge_key()
    {
        using var app = App();

        var page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument((await Send(app, "GET", "/phone")).Body);

        Assert.Equal((DiscoverPageSpecsWords.Minutes, DiscoverPageSpecsWords.Scores, DiscoverPageSpecsWords.Actions, "leaving soon pinned on your watchlist"),
            (string.Join(" | ", page.QuerySelectorAll("select[name=minutes] option").Select(o => o.TextContent)),
             string.Join(" | ", page.QuerySelectorAll("select[name=score] option").Select(o => o.TextContent)),
             string.Join(" | ", page.QuerySelectorAll("#film-tm1 .actions button").Select(b => b.TextContent)),
             System.Text.RegularExpressions.Regex.Replace(page.QuerySelector(".panel .key")!.TextContent.Trim(), @"\s+", " ")));
    }

    [Fact]
    public async Task The_pages_theme_colour_and_the_manifests_are_the_palettes_teal()
    {
        using var app = App();

        var page = (await Send(app, "GET", "/phone")).Body;
        var manifest = (await Send(app, "GET", "/manifest.webmanifest")).Body;

        Assert.Equal((Palette.Hex("teal"), Palette.Hex("teal")),
            (Regex.Match(page, "<meta name=\"theme-color\" content=\"([^\"]+)\"").Groups[1].Value,
             System.Text.Json.JsonDocument.Parse(manifest).RootElement.GetProperty("theme_color").GetString()));
    }

    [Fact]
    public async Task Each_error_is_a_page_with_a_way_back_to_discover_and_the_same_status_and_headers()
    {
        using var app = App();

        var answers = new[]
        {
            await Send(app, "GET", "/no-such-page"),
            await Post(app, "pin", film: "tm1", withToken: false),
        };

        Assert.All(answers, a =>
        {
            var page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(a.Body);
            Assert.Equal(("/phone", true), (page.QuerySelector("a.back")?.GetAttribute("href"), a.Headers.ContentSecurityPolicy.ToString().StartsWith("default-src 'none'", StringComparison.Ordinal)));
        });
        Assert.Equal((404, 400), (answers[0].Status, answers[1].Status));
    }

    [Fact]
    public async Task The_letterboxd_links_name_starts_with_what_it_shows()
    {
        using var app = App();

        var link = new AngleSharp.Html.Parser.HtmlParser().ParseDocument((await Send(app, "GET", "/phone")).Body).QuerySelector("#film-tm1 .rating-letterboxd")!;

        Assert.StartsWith(link.TextContent.Trim(), link.GetAttribute("aria-label"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_score_buttons_name_starts_with_the_score_it_shows()
    {
        using var app = App();

        var page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument((await Send(app, "GET", "/phone")).Body);

        Assert.Equal("8.3, pin Heat", page.QuerySelector("#film-tm1 button.score")!.GetAttribute("aria-label"));
    }

    [Fact]
    public async Task Turning_sp_off_on_the_phone_narrows_its_list_and_is_remembered_for_the_desktop()
    {
        using var app = App();

        var answer = await Post(app, "toggle", which: "sp");
        var (page, _, _, _) = await Open(app);

        Assert.Equal((303, true, true, false),
            (answer.Status, SettingsStore.Load(Data.SettingsFile).Display.DiscoverHideShorts,
             page.Body.Contains("id=\"film-tm1\"", StringComparison.Ordinal), page.Body.Contains("id=\"film-tm2\"", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("sp", "lp", false, true)]
    [InlineData("lp", "sp", true, false)]
    public async Task On_the_phone_the_last_of_sp_and_lp_lit_stays_lit(string first, string then, bool shortsShown, bool featuresShown)
    {
        using var app = App();

        await Post(app, "toggle", which: first);
        await Post(app, "toggle", which: then);
        var display = SettingsStore.Load(Data.SettingsFile).Display;

        Assert.Equal((shortsShown, featuresShown), (!display.DiscoverHideShorts, !display.DiscoverHideFeatures));
    }

    // ── Add to Home Screen ─────────────────────────────────────────────────────

    [Fact]
    public async Task The_manifest_opens_the_phone_discover_full_screen_with_the_apps_icon()
    {
        using var app = App();

        var manifest = System.Text.Json.JsonDocument.Parse((await Send(app, "GET", "/manifest.webmanifest")).Body).RootElement;
        var icon = await Send(app, "GET", "/icon-256.png");

        Assert.Equal(("/phone", "standalone", "/icon-256.png", 200),
            (manifest.GetProperty("start_url").GetString(), manifest.GetProperty("display").GetString(),
             manifest.GetProperty("icons")[0].GetProperty("src").GetString(), icon.Status));
    }

    // ── Two writers ────────────────────────────────────────────────────────────

    [Fact]
    public void Two_writers_putting_off_different_films_at_once_both_keep_theirs()
    {
        Data.Prepare([]);
        var films = Enumerable.Range(1, 40).Select(i => new CatalogueFilm { Id = $"tm{i}", Title = $"Film {i}" }).ToList();

        Parallel.ForEach(films, new ParallelOptions { MaxDegreeOfParallelism = 8 }, film => new NotNowFilmStore(Data).PutOff(film, Now));

        Assert.Equal(40, new NotNowFilmStore(Data).All().Count);
    }
}
