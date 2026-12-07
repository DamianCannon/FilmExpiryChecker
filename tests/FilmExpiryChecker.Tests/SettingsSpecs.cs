using FilmExpiryChecker.Cinemas;
using Bunit;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Components.Pages;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>What a change of settings means for the results on screen.</summary>
public class SettingsChangeSpecs
{
    private static AppSettings Base() => new()
    {
        Letterboxd = { Username = "film-fan" },
        JustWatch = { Region = "GB", MyServices = ["8", "9"], ExpiringSoonDays = 60 },
        Cache = { ExpiryDays = 7 },
    };

    private static SettingsEffect After(Action<AppSettings> change)
    {
        var after = Base();
        change(after);
        return SettingsChange.Effect(Base(), after);
    }

    [Fact] public void Ticking_another_service_regroups() => Assert.Equal(SettingsEffect.Regroup, After(s => s.JustWatch.MyServices.Add("337")));
    [Fact] public void Unticking_a_service_regroups() => Assert.Equal(SettingsEffect.Regroup, After(s => s.JustWatch.MyServices.Remove("9")));
    [Fact] public void A_new_threshold_regroups() => Assert.Equal(SettingsEffect.Regroup, After(s => s.JustWatch.ExpiringSoonDays = 30));
    [Fact] public void Another_username_needs_a_refresh() => Assert.Equal(SettingsEffect.Refresh, After(s => s.Letterboxd.Username = "someone-else"));
    [Fact] public void Another_country_needs_a_refresh() => Assert.Equal(SettingsEffect.Refresh, After(s => s.JustWatch.Region = "IE"));
    [Fact] public void Cache_days_do_nothing_now() => Assert.Equal(SettingsEffect.Nothing, After(s => s.Cache.ExpiryDays = 3));
    [Fact] public void Report_choices_do_nothing_now() => Assert.Equal(SettingsEffect.Nothing, After(s => s.Output.Html = false));
    [Fact] public void The_same_services_in_another_order_are_no_change() => Assert.Equal(SettingsEffect.Nothing, After(s => s.JustWatch.MyServices = ["9", "8"]));
    [Fact] public void The_username_in_other_case_or_with_spaces_is_no_change() => Assert.Equal(SettingsEffect.Nothing, After(s => s.Letterboxd.Username = " Film-Fan "));

    [Fact]
    public void Several_changes_at_once_take_the_biggest_effect() =>
        Assert.Equal(SettingsEffect.Refresh, After(s =>
        {
            s.JustWatch.MyServices.Add("337");
            s.Cache.ExpiryDays = 3;
            s.Letterboxd.Username = "someone-else";
        }));
}

/// <summary>The Settings page, against fake Letterboxd and JustWatch sites that count every request.</summary>
public sealed class SettingsPageSpecs : IDisposable
{
    private const int Netflix = 8, Disney = 337;
    private const string CalendarAddress = "https://calendar.example.org/family/private-0123456789abcdef/basic.ics";
    private const string NotACalendar = "https://calendar.example.org/family/private-fedcba9876543210/sign-in";
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);

    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();
    private readonly DataFolder _data;
    private readonly FakeHttp _network;
    private readonly FakeRefreshStatus _refresh = new();
    private readonly LatestResults _latest;

    public SettingsPageSpecs()
    {
        _data = new DataFolder(_temp.Path);
        _data.Prepare([]);
        _network = new FakeHttp(request =>
        {
            var url = request.RequestUri!.ToString();
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "";
            if (body.Contains("GetPackages") && body.Contains("\"IE\""))
                return FakeHttp.Json("""{"data":{"packages":[{"id":"p1","packageId":1,"clearName":"RTE Player","technicalName":"rteplayer","icon":""}]}}""");
            if (url == CalendarAddress)
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(Fixture.Read("calendar-family.ics")) };
            if (url == NotACalendar)
                return FakeHttp.Html("<html><body>Sign in</body></html>");
            if (body.Contains("GetPackages"))
                return FakeHttp.Json("""{"data":{"packages":[{"id":"p8","packageId":8,"clearName":"Netflix","technicalName":"netflix","icon":""},{"id":"p337","packageId":337,"clearName":"Disney Plus","technicalName":"disneyplus","icon":""}]}}""");
            if (url.StartsWith("https://letterboxd.com/example-user/") || url.StartsWith("https://letterboxd.com/new-fan/"))
                return FakeHttp.Html(Fixture.Read("watchlist-page-2.html"));
            if (url.StartsWith("https://letterboxd.com/private-fan/"))
                return FakeHttp.Html("<html><body><p>This watchlist is private.</p></body></html>");
            return new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden);   // as letterboxd.com answers an unknown user
        });
        _latest = new LatestResults(_data);

        _context.Services.AddSingleton(_data);
        _context.Services.AddSingleton(new CurrentSettings(_data));
        _context.Services.AddSingleton(IdleCinemas.For(_data));
        _context.Services.AddSingleton(new FamilyCalendar(new HttpClient(_network), new FixedClock(Now)));
        _context.Services.AddSingleton(new ServiceCatalog(new HttpClient(_network), _data, NullLoggerFactory.Instance));
        _context.Services.AddSingleton(_latest);
        _context.Services.AddSingleton<IRefreshStatus>(_refresh);
        _context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        _context.Services.AddSingleton<FilmExpiryChecker.Web.History.RunHistory>();   // Home compares with the run before (#50)
    }

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    private AppSettings Saved => SettingsStore.Load(_data.SettingsFile);

    private void WithUser(string username = "example-user")
    {
        var settings = Saved;
        settings.Letterboxd.Username = username;
        settings.JustWatch.MyServices = ["8"];
        SettingsStore.Save(_data.SettingsFile, settings);
    }

    private IRenderedComponent<WithPageActions<Settings>> Open()
    {
        _context.Renderer.SetRendererInfo(new RendererInfo("Server", isInteractive: true));
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo("settings");
        var page = _context.Render<WithPageActions<Settings>>();
        page.WaitForState(() => page.FindAll("label.service").Count == 2);
        return page;
    }

    private static void Tick(IRenderedComponent<WithPageActions<Settings>> page, string service, bool ticked) =>
        page.FindAll("label.service").Single(l => l.TextContent.Contains(service)).QuerySelector("input")!.Change(ticked);

    private static void SaveOn(IRenderedComponent<WithPageActions<Settings>> page) => page.Find("form").Submit();

    // ── Regrouping without fetching ─────────────────────────────────────────────

    [Fact]
    public void Ticking_a_service_and_saving_regroups_the_results_with_no_requests()
    {
        WithUser();
        _latest.Replace(new SavedRun
        {
            Id = "r1", RanAt = Now, MyServices = { "8" }, ExpiringSoonDays = 60,
            Services = { new Package { PackageId = Netflix, ClearName = "Netflix" }, new Package { PackageId = Disney, ClearName = "Disney Plus" } },
            Films =
            {
                new SavedFilm { Film = new WatchlistFilm { Title = "Disney Film", FilmId = "1" }, Offers = [new Offer { MonetizationType = "FLATRATE", Package = new OfferPackage { PackageId = Disney } }] },
            },
        });
        var home = _context.Render<Home>();
        Assert.Contains("Available elsewhere only", home.Find("h2").TextContent);
        var page = Open();
        var requestsBefore = _network.RequestedUrls.Count;

        Tick(page, "Disney Plus", true);
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Contains("regrouped", page.Find(".notice").TextContent));
        home.WaitForAssertion(() => Assert.Contains("Available on your services", home.Find("h2").TextContent));
        Assert.Equal(requestsBefore, _network.RequestedUrls.Count);
        Assert.Equal(new[] { "337", "8" }, Saved.JustWatch.MyServices.Order());
    }

    // ── The order of the services (#39) ─────────────────────────────────────────

    private static string[] ServiceNames(IRenderedComponent<WithPageActions<Settings>> page) =>
        page.FindAll("label.service").Select(l => l.TextContent.Trim()).ToArray();

    [Fact]
    public void On_opening_the_ticked_services_come_first()
    {
        WithUser();   // Netflix ticked

        Assert.Equal(new[] { "Netflix", "Disney Plus" }, ServiceNames(Open()));
    }

    [Fact]
    public void Ticking_a_service_leaves_the_list_where_it_is()
    {
        WithUser();
        var page = Open();
        var before = ServiceNames(page);

        Tick(page, "Disney Plus", true);

        Assert.Equal(before, ServiceNames(page));
    }

    [Fact]
    public void Unticking_a_service_at_the_top_leaves_the_list_where_it_is()
    {
        WithUser();
        var page = Open();
        var before = ServiceNames(page);

        Tick(page, "Netflix", false);

        Assert.Equal(before, ServiceNames(page));
        Assert.False(page.FindAll("label.service").First().QuerySelector("input")!.HasAttribute("checked"));
    }

    // ── Checking the username ───────────────────────────────────────────────────

    [Fact]
    public void An_unknown_username_is_refused_and_nothing_is_saved()
    {
        WithUser();
        var page = Open();

        page.Find("#username").Input("nobody-at-all");
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Equal("There's no Letterboxd user called \"nobody-at-all\". Check the spelling.", page.Find(".notice--error").TextContent.Trim()));
        Assert.Equal("example-user", Saved.Letterboxd.Username);
    }

    [Fact]
    public void A_private_or_empty_watchlist_is_refused_and_nothing_is_saved()
    {
        WithUser();
        var page = Open();

        page.Find("#username").Input("private-fan");
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Contains("it may be private", page.Find(".notice--error").TextContent));
        Assert.Equal("example-user", Saved.Letterboxd.Username);
    }

    [Fact]
    public void A_new_username_with_a_public_watchlist_is_saved_and_a_refresh_offered()
    {
        WithUser();
        _latest.Replace(new SavedRun { Id = "r1", RanAt = Now });
        var page = Open();

        page.Find("#username").Input("new-fan");
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Contains("refresh to see new ones", page.Find(".notice--ok").TextContent));
        Assert.Equal("new-fan", Saved.Letterboxd.Username);
        Assert.NotNull(page.Find(".notice--ok button"));
    }

    [Fact]
    public void Out_of_range_days_are_refused()
    {
        WithUser();
        var page = Open();

        page.Find("#soon").Input("0");
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Contains("between 1 and 365", page.Find(".notice--error").TextContent));
        Assert.Equal(60, Saved.JustWatch.ExpiringSoonDays);
    }

    // ── Discover's vote threshold (#109) ────────────────────────────────────────

    [Fact]
    public void A_new_Discover_vote_threshold_is_saved()
    {
        WithUser();
        var page = Open();

        page.Find("#min-votes").Input("12000");
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Equal(12000, Saved.Discover.MinImdbVotes));
    }

    [Fact]
    public void An_out_of_range_Discover_vote_threshold_is_refused()
    {
        WithUser();
        var page = Open();

        page.Find("#min-votes").Input("10");
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Contains("between 100 and 1,000,000", page.Find(".notice--error").TextContent));
        Assert.Equal(5000, Saved.Discover.MinImdbVotes);
    }

    // ── In the background (#114) ────────────────────────────────────────────────

    [Fact]
    public void Keep_running_and_start_at_sign_in_are_saved()
    {
        WithUser();
        var page = Open();

        page.Find("#keep-running").Change(true);
        page.Find("#start-at-sign-in").Change(true);
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Equal((true, true), (Saved.Background.KeepRunning, Saved.Background.StartAtSignIn)));
    }

    // ── The phone (#113) ────────────────────────────────────────────────────────

    [Fact]
    public void Showing_discover_on_phones_is_off_until_ticked_and_then_saved()
    {
        WithUser();
        var page = Open();
        var before = page.Find("#phone-enabled").HasAttribute("checked");

        page.Find("#phone-enabled").Change(true);
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Equal((false, true, 5081), (before, Saved.Phone.Enabled, Saved.Phone.Port)));
    }

    [Fact]
    public void Start_at_sign_in_can_only_be_ticked_when_the_app_keeps_running()
    {
        WithUser();
        var page = Open();

        Assert.True(page.Find("#start-at-sign-in").HasAttribute("disabled"));
        page.Find("#keep-running").Change(true);
        Assert.False(page.Find("#start-at-sign-in").HasAttribute("disabled"));
    }

    [Fact]
    public void Unticking_keep_running_unticks_start_at_sign_in()
    {
        WithUser();
        var settings = Saved;
        settings.Background.KeepRunning = settings.Background.StartAtSignIn = true;
        SettingsStore.Save(_data.SettingsFile, settings);
        var page = Open();

        page.Find("#keep-running").Change(false);
        SaveOn(page);

        page.WaitForAssertion(() => Assert.False(Saved.Background.KeepRunning));
        Assert.False(Saved.Background.StartAtSignIn);
    }

    // ── First run ───────────────────────────────────────────────────────────────

    [Fact]
    public void With_no_username_and_no_results_the_app_opens_on_settings()
    {
        var home = _context.Render<Home>();

        Assert.EndsWith("/settings", _context.Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public void Settings_greets_a_first_run_and_saving_a_username_starts_the_first_refresh()
    {
        var page = Open();
        Assert.Contains("Welcome.", page.Markup);

        page.Find("#username").Input("new-fan");
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Equal(1, _refresh.Requests));
        Assert.Equal("new-fan", Saved.Letterboxd.Username);
        Assert.EndsWith("/", _context.Services.GetRequiredService<NavigationManager>().Uri);
    }

    // ── Cancel and leaving ──────────────────────────────────────────────────────

    [Fact]
    public void Cancel_puts_back_the_saved_settings()
    {
        WithUser();
        var page = Open();
        page.Find("#username").Input("typo");

        page.FindAll("button").Single(b => b.TextContent == "Cancel").Click();

        Assert.Equal("example-user", page.Find("#username").GetAttribute("value"));
    }

    [Fact]
    public async Task Leaving_with_unsaved_changes_asks_first_on_the_page()
    {
        WithUser();
        var page = Open();
        var navigation = _context.Services.GetRequiredService<NavigationManager>();
        Tick(page, "Disney Plus", true);

        await page.InvokeAsync(() => navigation.NavigateTo("/"));

        page.WaitForAssertion(() => Assert.Contains("You have changes that aren't saved.", page.Find("footer .settings-bar").TextContent));   // in view
        Assert.EndsWith("/settings", navigation.Uri);
    }

    [Fact]
    public async Task Leaving_with_nothing_changed_just_goes()
    {
        WithUser();
        var page = Open();
        var navigation = _context.Services.GetRequiredService<NavigationManager>();

        await page.InvokeAsync(() => navigation.NavigateTo("/"));

        Assert.DoesNotContain("You have changes that aren't saved.", page.Markup);
        Assert.EndsWith("/", navigation.Uri);
    }

    // ── Cancel, errors and the cinema fields (#79) ──────────────────────────────

    [Fact]
    public void Cancel_after_changing_country_shows_the_saved_countrys_services_again()
    {
        WithUser();   // GB, Netflix ticked
        var page = Open();
        page.Find("#region").Change("IE");
        page.WaitForAssertion(() => Assert.Contains("not listed for Ireland", page.Find(".services").TextContent));

        page.FindAll("button").Single(b => b.TextContent == "Cancel").Click();

        page.WaitForAssertion(() => Assert.Equal(new[] { "Netflix", "Disney Plus" }, ServiceNames(page)));
        Assert.DoesNotContain("not listed", page.Find(".services").TextContent);
    }

    [Fact]
    public void A_refused_save_is_announced_as_an_alert_and_a_good_one_as_a_status()
    {
        WithUser();
        var page = Open();

        page.Find("#soon").Input("0");
        SaveOn(page);
        Assert.Equal("alert", page.Find(".notice").GetAttribute("role"));

        page.Find("#soon").Input("30");
        SaveOn(page);
        page.WaitForAssertion(() => Assert.Equal("status", page.Find(".notice").GetAttribute("role")));
    }

    [Fact]
    public void The_message_after_saving_shows_with_Save_and_Cancel_at_the_foot_of_the_window_not_in_the_page()
    {
        WithUser();
        var page = Open();

        page.Find("#soon").Input("30");
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Equal("actions", page.Find("footer .settings-bar .notice").NextElementSibling!.ClassName));
        Assert.Single(page.FindAll(".notice"));
        Assert.Empty(page.FindAll("form button"));   // the buttons are in the bar, which stays in view, not at the form's end
    }

    // ── Save and Cancel only when there's a change ─────────────────────────────

    private static (bool Save, bool Cancel) Enabled(IRenderedComponent<WithPageActions<Settings>> page) =>
        (!page.Find(".settings-bar button[type=submit]").HasAttribute("disabled"), !page.Find(".settings-bar .button--plain").HasAttribute("disabled"));

    [Fact]
    public void With_nothing_changed_Save_and_Cancel_are_off()
    {
        WithUser();

        Assert.Equal((false, false), Enabled(Open()));
    }

    [Fact]
    public void Typing_a_change_turns_Save_and_Cancel_on_at_once_without_leaving_the_box()
    {
        WithUser();
        var page = Open();

        page.Find("#soon").Input("45");

        Assert.Equal((true, true), Enabled(page));
        Assert.Contains("Changes not saved yet", page.Find(".settings-bar").TextContent);
    }

    [Fact]
    public void Pasting_a_calendar_address_turns_Save_on_at_once()
    {
        WithUser();
        var page = Open();

        page.Find("#calendar").Input(CalendarAddress);

        Assert.Equal((true, true), Enabled(page));
    }

    [Fact]
    public void Once_saved_Save_and_Cancel_are_off_again_and_the_message_stays()
    {
        WithUser();
        var page = Open();
        page.Find("#soon").Input("45");

        SaveOn(page);

        page.WaitForAssertion(() => Assert.Equal((false, false), Enabled(page)));
        Assert.Contains("Saved", page.Find(".settings-bar .notice").TextContent);
        Assert.DoesNotContain("Changes not saved yet", page.Markup);
    }

    [Fact]
    public void Changing_a_setting_back_to_what_was_saved_turns_Save_off()
    {
        WithUser();
        var page = Open();
        var saved = page.Find("#soon").GetAttribute("value")!;

        page.Find("#soon").Input("45");
        page.Find("#soon").Input(saved);

        Assert.Equal((false, false), Enabled(page));
    }

    [Fact]
    public void An_empty_weekday_time_is_refused_and_not_saved()
    {
        WithUser();
        var page = Open();

        page.Find("#weekdays").Input("");
        SaveOn(page);

        Assert.Equal("Choose a time for weekday showings (00:00 means any time).", page.Find(".notice--error").TextContent.Trim());
        Assert.Equal("19:00", Saved.Cinemas.WeekdaysFrom);
    }

    [Fact]
    public void Times_given_with_seconds_as_the_app_windows_time_box_does_are_saved_as_hours_and_minutes()
    {
        WithUser();
        var page = Open();

        page.Find("#weekdays").Input("18:00:00");
        page.Find("#weekends").Input("12:00:00");
        SaveOn(page);

        Assert.Equal(("18:00", "12:00"), (Saved.Cinemas.WeekdaysFrom, Saved.Cinemas.WeekendsFrom));
    }

    [Fact]
    public void A_calendar_address_that_doesnt_give_a_calendar_is_refused_without_saying_the_address()
    {
        WithUser();
        var page = Open();

        page.Find("#calendar").Input(NotACalendar);
        SaveOn(page);

        var error = page.WaitForElement(".notice--error").TextContent;
        Assert.StartsWith("That calendar couldn't be read (what it gave isn't a calendar).", error.Trim());
        Assert.DoesNotContain("private-", error);
        Assert.Equal("", Saved.Cinemas.CalendarAddress);
    }

    [Fact]
    public void A_good_calendar_address_is_saved_and_says_how_many_busy_times_it_has()
    {
        WithUser();
        var page = Open();
        // Over the 90 days In cinemas looks ahead (#146), which holds more than the first fortnight does.
        var expected = BusyTimes.Read(Fixture.Read("calendar-family.ics"), Now, Now + TimeSpan.FromDays(90)).Count;
        var fortnight = BusyTimes.Read(Fixture.Read("calendar-family.ics"), Now, Now + TimeSpan.FromDays(14)).Count;

        page.Find("#calendar").Input(CalendarAddress);
        SaveOn(page);

        page.WaitForAssertion(() => Assert.Contains($"Calendar connected: {expected} busy times in the next 90 days.", page.Find(".notice--ok").TextContent));
        Assert.True(expected > fortnight, $"the fixture should have busy times past the first fortnight ({expected} vs {fortnight})");
        Assert.Equal(CalendarAddress, Saved.Cinemas.CalendarAddress);
        Assert.DoesNotContain("private-", page.Markup);
        Assert.True(expected > 1);
    }

    [Fact]
    public void The_calendar_setting_says_only_showings_already_in_it_are_left_out()
    {
        WithUser();
        var page = Open();

        // The calendar is shared (#147): it leaves out the showing itself, not times someone is busy.
        Assert.Equal("Showings already in your calendar", page.Find("label[for=clashes]").TextContent.Trim());
        Assert.Equal(["Leave them out", "Show them greyed"], page.FindAll("#clashes option").Select(o => o.TextContent.Trim()));
        Assert.Contains("an event starts at its time and its name shares a word with the film's", page.Find("#clashes + .hint").TextContent);
        Assert.DoesNotContain("busy", page.Find("label[for=calendar]").TextContent);
    }

    [Fact]
    public void The_command_line_report_choice_has_its_own_section()
    {
        WithUser();
        var page = Open();

        var commandLine = page.Find("fieldset.command-line");
        Assert.Contains("FilmExpiryChecker.Cli", commandLine.TextContent);
        Assert.Equal(2, commandLine.QuerySelectorAll("input[type=checkbox]").Length);
        Assert.DoesNotContain(page.FindAll("fieldset"), f => f.QuerySelector("legend")!.TextContent == "Results" && f.TextContent.Contains("HTML"));
    }
}

/// <summary>Settings are kept in the data folder, so they're still there after the app restarts.</summary>
public sealed class SettingsPersistenceSpecs : IDisposable
{
    private readonly TempFolder _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void Settings_survive_a_restart()
    {
        using (var first = new TestApp(dataRoot: _data.Path))
        {
            var saved = first.Services.GetRequiredService<CurrentSettings>().Load();
            saved.Letterboxd.Username = "film-fan";
            saved.JustWatch.MyServices = ["8", "337"];
            saved.JustWatch.ExpiringSoonDays = 45;
            first.Services.GetRequiredService<CurrentSettings>().Save(saved);
        }

        using var second = new TestApp(dataRoot: _data.Path);
        var loaded = second.Services.GetRequiredService<CurrentSettings>().Load();

        Assert.Equal(("film-fan", 45), (loaded.Letterboxd.Username, loaded.JustWatch.ExpiringSoonDays));
        Assert.Equal(new[] { "337", "8" }, loaded.JustWatch.MyServices.Order());
    }
}
