using System.Text;
using System.Text.RegularExpressions;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Discover;
using FilmExpiryChecker.Letterboxd;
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
        // On Now's date, not the PC's: the films' leaving dates are fixed, and would pass.
        var app = new TestApp(dataRoot: _temp.Path, time: new FixedClock(Now, instantWaits: true)).WithUser();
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
        // The token is the hidden field that isn't one of the forms' own (film, show, which).
        var hidden = Parse(page.Body).QuerySelectorAll("input[type=hidden]")
            .First(i => i.GetAttribute("name") is not ("film" or "show" or "which"));
        return (page, cookie, hidden.GetAttribute("name")!, hidden.GetAttribute("value")!);
    }

    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);

    /// <summary>A film's card on the page, parsed.</summary>
    private static AngleSharp.Dom.IElement Card(string html, string id) =>
        Parse(html).QuerySelector($"#film-{id}") ?? throw new Xunit.Sdk.XunitException($"no card for {id}");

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
             Parse(page).QuerySelector("#phone-pinned")!.HasAttribute("checked"), unticked.DiscoverPinnedOnly));
    }

    [Fact]
    public async Task Leaving_ticked_and_shown_keeps_only_films_leaving_soon_says_so_in_the_summary_and_the_desktop_sees_it()
    {
        using var app = App();
        var catalogue = new CatalogueStore(Data).Load();
        catalogue.Films.Single(f => f.Id == "tm1").Leaving[8] = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        new CatalogueStore(Data).Save(catalogue);

        await ApplyFilters(app, ("service", ""), ("leaving", "on"));
        var page = Parse((await Send(app, "GET", "/phone")).Body);

        Assert.Equal(("film-tm1", true, true, true),
            (string.Join(" ", page.QuerySelectorAll("article.card").Select(a => a.Id)),
             page.QuerySelector("details.filters summary")!.TextContent.Contains('⏳'),
             page.QuerySelector("#phone-leaving")!.HasAttribute("checked"),
             SettingsStore.Load(Data.SettingsFile).Display.DiscoverLeavingOnly));   // what the desktop reads
    }

    [Fact]
    public async Task The_phones_two_only_boxes_say_what_the_desktops_toggles_say()
    {
        using var app = App();

        var page = Parse((await Send(app, "GET", "/phone")).Body);

        Assert.Equal(DiscoverPageSpecsWords.Only,
            page.QuerySelector("#phone-pinned")!.ParentElement!.TextContent.Trim() + " | " + page.QuerySelector("#phone-leaving")!.ParentElement!.TextContent.Trim());
    }

    [Fact]
    public async Task The_filters_post_takes_a_choice_the_page_doesnt_offer_as_any()
    {
        using var app = App();
        await ApplyFilters(app, ("service", "8"), ("minutes", "120"), ("score", "7.0"));

        await ApplyFilters(app, ("service", "999"), ("minutes", "45"), ("score", "9.9"));

        var display = SettingsStore.Load(Data.SettingsFile).Display;
        Assert.Equal(((int?)null, (int?)null, (double?)null), (display.DiscoverService, display.DiscoverMaxMinutes, display.DiscoverMinScore));
    }

    [Fact]
    public async Task Pinned_only_is_part_of_the_filters_form_not_a_form_of_its_own()
    {
        using var app = App();

        var page = Parse((await Send(app, "GET", "/phone")).Body);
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
    [InlineData(true, 302)]
    [InlineData(false, 200)]
    public async Task With_the_phone_on_its_port_is_the_phone_site_and_with_it_off_it_is_not(bool phone, int status)
    {
        using var app = App(phone);

        // The in-memory test server listens on nothing: the request is given the port, as Kestrel would.
        // On, it's addressed by the PC's own name, as a phone does; off, the port is the desktop's, on this PC alone.
        var home = await Send(app, "GET", "/", port: PhonePort, host: phone ? null : $"127.0.0.1:{PhonePort}");

        // On: the phone site, which sends "/" to the phone page. Off: the port is nothing special, and "/" is the desktop's Results.
        Assert.Equal((status, phone ? "/phone" : null), (home.Status, home.Location));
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
        var heat = Card(page.Body, "tm1");
        string? Href(string selector) => heat.QuerySelector(selector)?.GetAttribute("href");

        Assert.DoesNotContain("blazor.web.js", page.Body, StringComparison.Ordinal);
        Assert.Equal("https://www.netflix.com/title/70060011", Href("h2 a"));
        Assert.Equal("https://www.netflix.com/title/70060011", Href("a.watch.service"));
        Assert.Equal("https://letterboxd.com/imdb/tt0113277/", Href("a.rating-letterboxd"));
        Assert.Equal("A thief & a detective.", heat.QuerySelector(".synopsis > summary")?.TextContent);
        Assert.Equal(["/phone/pin", "/phone/not-now", "/phone/never"], heat.QuerySelectorAll("form").Select(f => f.GetAttribute("action")));
        Assert.All(heat.QuerySelectorAll("form"), f => Assert.NotNull(f.QuerySelector($"input[type=hidden][name='{field}']")));   // each button's form has its token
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

    [Fact]
    public async Task A_film_marked_never_and_then_logged_on_letterboxd_leaves_the_phones_never_list()
    {
        using var app = App();
        await Post(app, "never", "tm1");
        await Post(app, "never", "tm2");
        new SeenFilmStore(Data).AddFromFeed([new SeenFilm("Heat", 1995)], "example-user", Now);

        var page = Parse((await Send(app, "GET", "/phone")).Body);

        Assert.Equal(("Skipped (1)", 1, true),
            (page.QuerySelector(".skipped summary")?.TextContent, page.QuerySelectorAll(".skipped li").Length,
             page.QuerySelector(".skipped li")!.TextContent.Contains("Paperman")));
    }

    // ── The phone layout (owner's review of #113) ──────────────────────────────

    [Fact]
    public async Task The_score_is_the_pin_lit_and_unpinning_once_pinned_and_the_card_has_the_pinned_edge()
    {
        using var app = App();
        var (before, _, _, _) = await Open(app);

        await Post(app, "pin", "tm1");
        var (after, _, _, _) = await Open(app);
        (string? Action, string? Pressed, bool Edge, string? Score) Look(string body, string edge)
        {
            var card = Card(body, "tm1");
            return (card.QuerySelector(".pin-form")?.GetAttribute("action"), card.QuerySelector("button.score")?.GetAttribute("aria-pressed"),
                card.ClassList.Contains($"card--{edge}"), card.QuerySelector(".score-value")?.TextContent);
        }

        Assert.Equal(("/phone/pin", "false", true, "8.3"), Look(before.Body, "plain"));
        Assert.Equal(("/phone/unpin", "true", true, "8.3"), Look(after.Body, "pinned"));
    }

    [Fact]
    public async Task Never_lands_on_the_next_card_with_an_undo_naming_the_film_and_undo_brings_it_back()
    {
        using var app = App();

        var never = await Post(app, "never", "tm1");
        var landed = await Send(app, "GET", never.Location![..never.Location!.IndexOf('#')]);
        var undo = Parse(landed.Body).QuerySelector("form.undo")!;
        await Post(app, "bring-back", "tm1");

        Assert.Equal(("/phone?undo=never&film=tm1#film-tm2", "/phone/bring-back", "Never: Heat (1995)", "Heat (1995)", 0),
            (never.Location, undo.GetAttribute("action"), undo.QuerySelector("span")!.TextContent, undo.QuerySelector("span b")!.TextContent,
             new SkippedFilmStore(Data).All().Count));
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
    public async Task A_watchlist_film_has_a_gold_edge_and_a_gold_star_before_its_title_said_in_words_to_screen_readers()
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
        var heat = Card(page.Body, "tm1");
        var mark = heat.QuerySelector("h2 > .on-watchlist")!;

        // The star first in the heading, before the title; hidden from screen readers, which hear the words instead.
        Assert.Equal((true, true, "★", "true", "On your watchlist:", false),
            (heat.ClassList.Contains("card--watchlist"), mark == heat.QuerySelector("h2")!.FirstElementChild,
             mark.QuerySelector(".icon.star")?.TextContent, mark.QuerySelector(".icon.star")?.GetAttribute("aria-hidden"),
             mark.QuerySelector(".visually-hidden")?.TextContent.Trim(), heat.TextContent.Contains("Watchlist", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_watchlist_film_that_is_leaving_has_the_red_edge_and_still_the_star()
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

        var card = Parse((await Send(app, "GET", "/phone")).Body).QuerySelector("#film-tm1")!;

        Assert.Equal((true, "★"), (card.ClassList.Contains("card--leaving"), card.QuerySelector("h2 > .on-watchlist .star")?.TextContent));
    }

    [Fact]
    public async Task The_phone_says_the_same_filter_choices_and_actions_as_the_desktop_and_shows_the_edge_key()
    {
        using var app = App();

        var page = Parse((await Send(app, "GET", "/phone")).Body);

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
            (Parse(page).QuerySelector("meta[name=theme-color]")?.GetAttribute("content"),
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
            var page = Parse(a.Body);
            Assert.Equal(("/phone", true), (page.QuerySelector("a.back")?.GetAttribute("href"), a.Headers.ContentSecurityPolicy.ToString().StartsWith("default-src 'none'", StringComparison.Ordinal)));
        });
        Assert.Equal((404, 400), (answers[0].Status, answers[1].Status));
    }

    [Fact]
    public async Task The_page_its_redirects_and_its_errors_all_carry_the_strict_headers()
    {
        using var app = App();

        var answers = new Dictionary<string, Answer>
        {
            ["page"] = await Send(app, "GET", "/phone"),
            ["redirect"] = await Post(app, "pin", "tm1"),
            ["error"] = await Send(app, "GET", "/no-such-page"),
        };

        foreach (var (what, a) in answers)
        {
            Assert.True(a.Headers.ContentSecurityPolicy.ToString() is var csp && csp.Contains("default-src 'none'", StringComparison.Ordinal)
                && csp.Contains("frame-ancestors 'none'", StringComparison.Ordinal) && !csp.Contains("script-src", StringComparison.Ordinal),
                $"{what}: CSP {a.Headers.ContentSecurityPolicy}");
            Assert.Equal(("DENY", "nosniff", "no-referrer"),
                (a.Headers.XFrameOptions.ToString(), a.Headers.XContentTypeOptions.ToString(), a.Headers["Referrer-Policy"].ToString()));
        }
        Assert.Equal(("no-store", "no-store"), (answers["page"].Headers.CacheControl.ToString(), answers["error"].Headers.CacheControl.ToString()));
    }

    [Fact]
    public async Task The_letterboxd_links_name_starts_with_what_it_shows()
    {
        using var app = App();

        var link = Parse((await Send(app, "GET", "/phone")).Body).QuerySelector("#film-tm1 .rating-letterboxd")!;

        Assert.StartsWith(link.TextContent.Trim(), link.GetAttribute("aria-label"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_score_buttons_name_starts_with_the_score_it_shows()
    {
        using var app = App();

        var page = Parse((await Send(app, "GET", "/phone")).Body);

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
