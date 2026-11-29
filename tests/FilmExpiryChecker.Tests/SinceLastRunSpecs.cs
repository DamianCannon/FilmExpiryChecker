using Bunit;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Components.Results;
using FilmExpiryChecker.Web.Refresh;
using Microsoft.Extensions.DependencyInjection;

namespace FilmExpiryChecker.Tests;

/// <summary>What changed since the last run, and which films are last chances (#50).</summary>
public sealed class SinceLastRunSpecs : IDisposable
{
    private const int Netflix = 8, Disney = 337, Mubi = 11, Tubi = 73, YouTubeFree = 235;
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LastWeek = Now.AddDays(-7);

    private static readonly Package[] Providers =
    [
        new() { PackageId = Netflix, ClearName = "Netflix" },
        new() { PackageId = Disney, ClearName = "Disney Plus" },
        new() { PackageId = Mubi, ClearName = "MUBI" },
        new() { PackageId = Tubi, ClearName = "Tubi" },
        new() { PackageId = YouTubeFree, ClearName = "YouTube Free" },
    ];

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static Offer On(int packageId, DateTimeOffset? until = null, string type = "FLATRATE") => new()
    {
        MonetizationType = type,
        Package = new OfferPackage { PackageId = packageId },
        AvailableTo = until?.ToString("yyyy-MM-dd"),
    };

    private static SavedFilm Film(string title, params Offer[] offers) =>
        new() { Film = new WatchlistFilm { Title = title, FilmId = title, Year = 2000 }, Offers = offers.ToList() };

    /// <summary>A run where Netflix and MUBI are mine; "leaving soon" is 30 days.</summary>
    private static SavedRun Run(DateTimeOffset ranAt, params SavedFilm[] films) => new()
    {
        Id = ranAt.ToString("yyyyMMddHHmmss"), RanAt = ranAt, MyServices = { "8", "11" }, ExpiringSoonDays = 30,
        Services = Providers.ToList(), Films = films.ToList(),
    };

    private static List<FilmResult> AsItWas(SavedRun run) => run.Group(new FixedTime(run.RanAt, TimeZoneInfo.Utc));

    private static RunChanges Changes(SavedRun before, SavedRun now) => RunChanges.Between(AsItWas(before), AsItWas(now));

    private static IEnumerable<string> Titles(IEnumerable<FilmResult> films) => films.Select(f => f.Film.Title);

    // ── The comparison ──────────────────────────────────────────────────────────

    [Fact]
    public void A_film_staying_last_time_and_leaving_now_is_newly_leaving()
    {
        var changes = Changes(Run(LastWeek, Film("Heat", On(Netflix))), Run(Now, Film("Heat", On(Netflix, Now.AddDays(10)))));

        Assert.Equal(["Heat"], Titles(changes.NewlyLeaving));
        Assert.Empty(changes.Lost);
        Assert.Empty(changes.DateMoved);
    }

    [Fact]
    public void A_film_on_my_services_last_time_and_not_now_is_lost_with_what_it_was_on()
    {
        var changes = Changes(Run(LastWeek, Film("Heat", On(Netflix))), Run(Now, Film("Heat", On(Disney))));

        var lost = Assert.Single(changes.Lost);
        Assert.Equal("Heat", lost.Now.Film.Title);
        Assert.Equal(["Netflix"], lost.Before.MyServiceOffers.Select(o => o.ServiceName));
        Assert.Equal(FilmCategory.AvailableOtherServices, lost.Now.Category);
    }

    [Fact]
    public void A_film_that_arrived_on_my_services_is_listed()
    {
        var changes = Changes(Run(LastWeek, Film("Heat", On(Disney))), Run(Now, Film("Heat", On(Mubi))));

        Assert.Equal(["Heat"], Titles(changes.Arrived));
        Assert.Empty(changes.Lost);
    }

    [Fact]
    public void A_leaving_date_that_moved_is_listed_with_both_dates()
    {
        var changes = Changes(
            Run(LastWeek, Film("Heat", On(Netflix, Now.AddDays(5)))),
            Run(Now, Film("Heat", On(Netflix, Now.AddDays(20)))));

        var moved = Assert.Single(changes.DateMoved);
        Assert.Equal(Now.AddDays(5).UtcDateTime.Date, moved.Before);
        Assert.Equal(Now.AddDays(20).UtcDateTime.Date, moved.Now.EarliestExpiry);
        Assert.Empty(changes.NewlyLeaving);
    }

    [Fact]
    public void Nothing_changed_means_no_changes()
    {
        var films = new[] { Film("Heat", On(Netflix)), Film("Ran", On(Disney)), Film("Alien", On(Netflix, Now.AddDays(10))) };

        var changes = Changes(Run(LastWeek, films), Run(Now, films));

        Assert.False(changes.Any);
    }

    [Fact]
    public void A_film_just_added_to_the_watchlist_isnt_news_about_the_services()
    {
        var changes = Changes(Run(LastWeek), Run(Now, Film("Heat", On(Netflix, Now.AddDays(10)))));

        Assert.False(changes.Any);
    }

    [Fact]
    public void A_film_that_left_on_its_date_since_last_time_is_lost()
    {
        // Last week it was leaving Netflix in 3 days; it went, and JustWatch now has nothing.
        var changes = Changes(Run(LastWeek, Film("Heat", On(Netflix, LastWeek.AddDays(3)))), Run(Now, Film("Heat")));

        Assert.Equal(["Heat"], changes.Lost.Select(l => l.Now.Film.Title));
    }

    // ── Last chance or stays ────────────────────────────────────────────────────

    private static List<FilmResult> Leaving(params SavedFilm[] films) =>
        AsItWas(Run(Now, films)).Where(r => r.Category == FilmCategory.LeavingSoonMyServices).ToList();

    [Fact]
    public void Leaving_every_service_of_mine_is_a_last_chance()
    {
        var film = Assert.Single(Leaving(Film("Heat", On(Netflix, Now.AddDays(10)), On(Mubi, Now.AddDays(20)), On(Disney))));

        Assert.True(film.LastChance);
        Assert.Null(film.StaysOn);
    }

    [Fact]
    public void Leaving_one_of_mine_but_staying_on_another_says_where()
    {
        var film = Assert.Single(Leaving(Film("Heat", On(Netflix, Now.AddDays(10)), On(Mubi))));

        Assert.False(film.LastChance);
        Assert.Equal("MUBI", film.StaysOn);
    }

    [Fact]
    public void Staying_free_counts_as_staying_and_says_so()
    {
        var film = Assert.Single(Leaving(Film("Heat", On(Netflix, Now.AddDays(10)), On(Tubi, type: "FREE"))));

        Assert.False(film.LastChance);
        Assert.Equal("Tubi (free)", film.StaysOn);
    }

    [Fact]
    public void A_free_service_that_says_free_in_its_name_isnt_called_free_twice()
    {
        var film = Assert.Single(Leaving(Film("Heat", On(Netflix, Now.AddDays(10)), On(YouTubeFree, type: "FREE"))));

        Assert.Equal("YouTube Free", film.StaysOn);
    }

    [Fact]
    public void Last_chances_come_first_then_the_soonest()
    {
        var order = Leaving(
            Film("Stays soonest", On(Netflix, Now.AddDays(2)), On(Mubi)),
            Film("Last chance later", On(Netflix, Now.AddDays(25))),
            Film("Last chance sooner", On(Netflix, Now.AddDays(9))));

        Assert.Equal(["Last chance sooner", "Last chance later", "Stays soonest"], Titles(order));
    }

    // ── On the page ─────────────────────────────────────────────────────────────

    private static IRenderedComponent<ResultsView> View(BunitContext context, SavedRun run, SavedRun? previous)
    {
        context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        return context.Render<ResultsView>(p => p.Add(v => v.Run, run).Add(v => v.Previous, previous));
    }

    [Fact]
    public void The_panel_says_what_changed_since_the_run_before()
    {
        using var context = new BunitContext();
        var before = Run(LastWeek, Film("Heat", On(Netflix)), Film("Ran", On(Netflix)), Film("Alien", On(Disney)), Film("Jaws", On(Netflix, Now.AddDays(5))),
            Film("Psycho", On(Netflix, LastWeek.AddDays(3))));   // left Netflix on its date, since then
        var now = Run(Now, Film("Heat", On(Netflix, Now.AddDays(10))), Film("Ran", On(Disney)), Film("Alien", On(Mubi)), Film("Jaws", On(Netflix, Now.AddDays(20))),
            Film("Psycho"));

        var panel = View(context, now, before).Find(".since");

        Assert.Equal("Since on 21 Nov at 09:00", panel.QuerySelector("h2")!.TextContent);
        Assert.Contains("Heat (2000) — leaving 08 Dec 2026, last chance", panel.TextContent);
        Assert.Contains("Ran (2000) — was on Netflix; still on Disney Plus", panel.TextContent);
        Assert.Contains("Alien (2000) — on MUBI", panel.TextContent);
        Assert.Contains("Jaws (2000) — 03 Dec 2026 → 18 Dec 2026", panel.TextContent);
        Assert.Contains("Psycho (2000) — was on Netflix", panel.TextContent);
    }

    [Fact]
    public void With_nothing_changed_the_panel_says_so_and_with_no_run_before_there_is_none()
    {
        using var context = new BunitContext();
        var films = new[] { Film("Heat", On(Netflix)) };

        var view = View(context, Run(Now, films), Run(LastWeek, films));
        Assert.Equal("Nothing has changed on your services.", view.Find(".since-none").TextContent);

        view.Render(p => p.Add(v => v.Previous, null));
        Assert.Empty(view.FindAll(".since"));
    }

    [Fact]
    public void Leaving_rows_are_marked_last_chance_or_where_they_stay()
    {
        using var context = new BunitContext();
        var run = Run(Now, Film("Heat", On(Netflix, Now.AddDays(10))), Film("Ran", On(Netflix, Now.AddDays(5)), On(Mubi)));

        var rows = View(context, run, null).FindAll(".cat1 tbody tr");

        Assert.Equal("last chance", rows[0].QuerySelector(".badge")!.TextContent);
        Assert.Contains("Heat", rows[0].TextContent);
        Assert.Equal("stays on MUBI", rows[1].QuerySelector(".badge")!.TextContent);
    }

    [Fact]
    public void The_status_bar_counts_the_last_chances()
    {
        var line = StatusText.For(new RefreshState.Idle(Now), new ResultsSummary(Now, 40, 5, LastChances: 2), true, Now, TimeZoneInfo.Utc);

        Assert.EndsWith("· 5 leaving soon (2 last chances)", line.Text);
    }

    [Fact]
    public void The_run_before_is_the_next_older_one_saved()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var store = new RunStore(data);
        var oldest = store.Save(Run(LastWeek.AddDays(-7)));
        var middle = store.Save(Run(LastWeek));
        var newest = store.Save(Run(Now));

        Assert.Equal(middle.Id, store.Before(newest.Id)?.Id);
        Assert.Equal(oldest.Id, store.Before(middle.Id)?.Id);
        Assert.Null(store.Before(oldest.Id));
    }
}
