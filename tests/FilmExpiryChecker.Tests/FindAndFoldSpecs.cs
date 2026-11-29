using Bunit;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Components.Pages;
using FilmExpiryChecker.Web.Components.Results;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>Find a film on Results by typing, and the long groups start folded (#90).</summary>
public sealed class FindAndFoldSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static SavedFilm On(string title, int? package) => new()
    {
        Film = new WatchlistFilm { Title = title, FilmId = title, Slug = title.ToLowerInvariant(), Year = 2001 },
        Offers = package is { } p ? [new Offer { MonetizationType = "FLATRATE", Package = new OfferPackage { PackageId = p } }] : [],
    };

    /// <summary>Netflix (8) is mine: Amélie and Heat are on it, Ronin is on no service, Obscure wasn't found.</summary>
    private static SavedRun Run() => new()
    {
        Id = "r1", RanAt = Now, Username = "example-user", Region = "GB", MyServices = { "8" }, ExpiringSoonDays = 60,
        Services = { new Package { PackageId = 8, ClearName = "Netflix" } },
        Films = { On("Amélie", 8), On("Heat", 8), On("Ronin", null), new SavedFilm { Film = new WatchlistFilm { Title = "Obscure", FilmId = "o", Slug = "obscure" } } },
    };

    private static IRenderedComponent<ResultsView> View(BunitContext context, SavedRun run, Action<ComponentParameterCollectionBuilder<ResultsView>>? more = null)
    {
        context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        return context.Render<ResultsView>(p =>
        {
            p.Add(v => v.Run, run);
            more?.Invoke(p);
        });
    }

    private static List<string> Titles(IRenderedComponent<ResultsView> view) =>
        view.FindAll("td.title > a:first-child").Select(a => a.TextContent).ToList();

    // ── Find ────────────────────────────────────────────────────────────────────

    [Fact]
    public void Typing_amelie_finds_Amelie_and_hides_the_rest()
    {
        using var context = new BunitContext();
        var view = View(context, Run());

        view.Find(".filter input").Input("amelie");

        Assert.Equal(["Amélie"], Titles(view));
    }

    [Fact]
    public void The_counts_in_the_group_headings_follow_what_is_found()
    {
        using var context = new BunitContext();
        var view = View(context, Run());
        Assert.Contains("(2 films)", view.Find(".cat3 h2").TextContent);

        view.Find(".filter input").Input("HEAT");

        Assert.Contains("(1 film)", view.Find(".cat3 h2").TextContent);
        Assert.Empty(view.FindAll(".cat5"));   // a group with nothing found goes
    }

    [Fact]
    public void When_nothing_matches_it_says_so()
    {
        using var context = new BunitContext();
        var view = View(context, Run());

        view.Find(".filter input").Input("zzz");

        Assert.Equal("No films match \"zzz\".", view.Find(".no-match").TextContent);
        Assert.Empty(view.FindAll("section.category"));
    }

    // ── Folding ─────────────────────────────────────────────────────────────────

    private static bool Open(IRenderedComponent<ResultsView> view, string css) => view.Find($".{css} details").HasAttribute("open");

    [Fact]
    public void Not_on_any_service_and_Not_found_start_folded_and_the_others_open()
    {
        using var context = new BunitContext();
        var view = View(context, Run());

        Assert.Equal((true, false, false), (Open(view, "cat3"), Open(view, "cat5"), Open(view, "cat6")));
    }

    [Fact]
    public void Finding_opens_a_folded_group_with_a_match()
    {
        using var context = new BunitContext();
        var view = View(context, Run());

        view.Find(".filter input").Input("ronin");

        Assert.True(Open(view, "cat5"));
    }

    [Fact]
    public void Opening_a_group_is_remembered_and_it_opens_so_next_time()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var current = new CurrentSettings(data);
        var settings = current.Load();
        settings.Letterboxd.Username = "example-user";
        current.Save(settings);
        var latest = new LatestResults(data);
        latest.Replace(new RunStore(data).Save(Run()));
        BunitContext Context()
        {
            var context = new BunitContext();
            context.Services.AddSingleton(data);
            context.Services.AddSingleton(current);
            context.Services.AddSingleton(latest);
            context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
            context.Services.AddSingleton<IRefreshStatus>(new FakeRefreshStatus());
            context.Services.AddSingleton<FilmExpiryChecker.Web.History.RunHistory>();
            context.Services.AddSingleton(IdleCinemas.For(data));
            return context;
        }

        using (var first = Context())
        {
            var home = first.Render<Home>();
            home.Find(".cat5 summary").Click();
            Assert.True(home.Find(".cat5 details").HasAttribute("open"));
        }

        using var again = Context();
        var next = again.Render<Home>();
        Assert.True(next.Find(".cat5 details").HasAttribute("open"));
        Assert.False(next.Find(".cat6 details").HasAttribute("open"));
        Assert.Equal(["NotFoundOnJustWatch"], current.Load().Display.FoldedGroups);
    }

    [Fact]
    public void Accents_and_case_are_ignored_when_finding_but_not_when_matching_films()
    {
        Assert.Equal("amelie", FilmExpiryChecker.Titles.ForSearch("Amélie"));
        Assert.Equal("amélie", FilmExpiryChecker.Titles.Normalise("Amélie"));   // JustWatch and seen-film keys unchanged
    }
}
