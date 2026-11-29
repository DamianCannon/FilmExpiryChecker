using Bunit;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Components.Pages;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace FilmExpiryChecker.Tests;

/// <summary>Which trial of a service I don't have unlocks the most, and by when (#51).</summary>
public sealed class TrialPlannerSpecs : IDisposable
{
    private const int Netflix = 8, Mubi = 11, Disney = 337, Apple = 350, Tubi = 73;
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Today = Now.UtcDateTime.Date;

    private static readonly Package[] Providers =
    [
        new() { PackageId = Netflix, ClearName = "Netflix" },
        new() { PackageId = Mubi, ClearName = "MUBI" },
        new() { PackageId = Disney, ClearName = "Disney Plus" },
        new() { PackageId = Apple, ClearName = "Apple TV" },
        new() { PackageId = Tubi, ClearName = "Tubi" },
    ];

    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    private static Offer On(int packageId, int? daysLeft = null, string type = "FLATRATE") => new()
    {
        MonetizationType = type,
        Package = new OfferPackage { PackageId = packageId },
        AvailableTo = daysLeft is { } d ? Now.AddDays(d).ToString("yyyy-MM-dd") : null,
    };

    private static SavedFilm Film(string title, params Offer[] offers) =>
        new() { Film = new WatchlistFilm { Title = title, FilmId = title, Slug = title.ToLowerInvariant() }, Offers = offers.ToList() };

    /// <summary>Netflix is mine; "leaving soon" is 30 days.</summary>
    private static SavedRun Run(params SavedFilm[] films) => new()
    {
        RanAt = Now, MyServices = { "8" }, ExpiringSoonDays = 30, Services = Providers.ToList(), Films = films.ToList(),
    };

    private static IReadOnlyList<TrialOption> Plan(params SavedFilm[] films) =>
        TrialPlanner.Plan(Run(films).Group(new FixedClock(Now)), Today, 30);

    private static TrialOption For(IReadOnlyList<TrialOption> plan, string service) => plan.Single(t => t.Service == service);

    // ── Ranking ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Services_with_more_films_leaving_come_first_even_with_fewer_films_in_all()
    {
        var plan = Plan(
            Film("A", On(Mubi, 10)), Film("B", On(Mubi, 20)),
            Film("C", On(Disney)), Film("D", On(Disney)), Film("E", On(Disney)), Film("F", On(Disney, 5)));

        Assert.Equal(["MUBI", "Disney Plus"], plan.Select(t => t.Service));
    }

    [Fact]
    public void With_as_many_leaving_more_films_in_all_come_first_then_the_sooner_deadline()
    {
        var plan = Plan(
            Film("A", On(Mubi, 10)),
            Film("B", On(Disney, 25)), Film("C", On(Disney)),
            Film("D", On(Apple, 20)));

        // By name Apple TV would come before MUBI: only MUBI's sooner deadline puts it first.
        Assert.Equal(["Disney Plus", "MUBI", "Apple TV"], plan.Select(t => t.Service));
    }

    // ── Start by ────────────────────────────────────────────────────────────────

    [Fact]
    public void A_trial_must_start_by_the_first_leaving_films_last_day()
    {
        var mubi = For(Plan(Film("Late", On(Mubi, 25)), Film("Soon", On(Mubi, 6)), Film("Stays", On(Mubi))), "MUBI");

        Assert.Equal(Today.AddDays(6), mubi.StartBy);
        Assert.Equal(["Soon", "Late"], mubi.Leaving.Select(f => f.Film.Film.Title));
        Assert.Equal("A trial started by 04 Dec 2026 covers 2 leaving films and 1 other.", mubi.Summary);
    }

    [Fact]
    public void A_film_leaving_after_the_threshold_isnt_leaving_and_with_none_leaving_there_is_no_deadline()
    {
        var mubi = For(Plan(Film("Later", On(Mubi, 31))), "MUBI");

        Assert.Empty(mubi.Leaving);
        Assert.Null(mubi.StartBy);
        Assert.Equal("A trial covers 1 film, none of them leaving soon.", mubi.Summary);
    }

    // ── What counts ─────────────────────────────────────────────────────────────

    [Fact]
    public void Films_I_can_already_watch_on_my_services_or_free_arent_counted()
    {
        var plan = Plan(
            Film("On Netflix too", On(Mubi, 5), On(Netflix)),
            Film("Free on Tubi", On(Mubi, 5), On(Tubi, type: "FREE")),
            Film("Leaving Netflix", On(Mubi, 5), On(Netflix, 3)),
            Film("Only MUBI", On(Mubi, 5)));

        var mubi = For(plan, "MUBI");
        Assert.Equal(["Only MUBI"], mubi.Leaving.Concat(mubi.OnlyHere).Concat(mubi.AlsoElsewhere).Select(f => f.Film.Film.Title));
    }

    [Fact]
    public void Films_only_on_this_service_are_kept_apart_from_ones_other_services_have_too()
    {
        var mubi = For(Plan(Film("Only here", On(Mubi)), Film("Shared", On(Mubi), On(Apple))), "MUBI");

        Assert.Equal(["Only here"], mubi.OnlyHere.Select(f => f.Film.Film.Title));
        Assert.Equal(["Shared"], mubi.AlsoElsewhere.Select(f => f.Film.Film.Title));
    }

    [Fact]
    public void Rent_or_buy_isnt_a_trial()
    {
        Assert.Empty(Plan(Film("Rented", On(Apple, type: "RENT"))));
    }

    // ── The page ────────────────────────────────────────────────────────────────

    private IRenderedComponent<Trials> Page(SavedRun? run)
    {
        var context = _context;
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var settings = SettingsStore.Load(data.SettingsFile);
        settings.JustWatch.MyServices = ["8"];
        settings.JustWatch.ExpiringSoonDays = 30;
        SettingsStore.Save(data.SettingsFile, settings);
        var latest = new LatestResults(data);
        if (run is not null) latest.Replace(run);
        context.Services.AddSingleton(latest);
        context.Services.AddSingleton(new CurrentSettings(data));
        context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        return context.Render<Trials>();
    }

    [Fact]
    public void The_page_lists_each_service_best_first_with_its_summary_and_films()
    {
        var page = Page(Run(Film("Soon", On(Mubi, 6)), Film("Only", On(Mubi)), Film("Shared", On(Disney), On(Mubi))));

        var first = page.FindAll("section.trial")[0];
        Assert.StartsWith("MUBI", first.QuerySelector("h2")!.TextContent);
        Assert.Equal("A trial started by 04 Dec 2026 covers 1 leaving film and 2 others.", first.QuerySelector(".trial-summary")!.TextContent);
        Assert.Equal("Soon — until 04 Dec 2026", first.QuerySelector(".trial-leaving li")!.TextContent);
        Assert.Equal("Only", first.QuerySelector(".trial-only li")!.TextContent);
        Assert.Equal("Shared", first.QuerySelector(".trial-also li")!.TextContent);
    }

    [Fact]
    public void With_everything_on_my_services_the_page_says_no_trial_is_needed()
    {
        Assert.NotNull(Page(Run(Film("Heat", On(Netflix)))).Find(".trials-none"));
    }
}
