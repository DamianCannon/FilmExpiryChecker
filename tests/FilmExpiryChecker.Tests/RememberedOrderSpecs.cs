using Bunit;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Components.Pages;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>Results and In cinemas open with the order last chosen (#88).</summary>
public sealed class RememberedOrderSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();
    private readonly DataFolder _data;
    private readonly CurrentSettings _current;

    public RememberedOrderSpecs()
    {
        _data = new DataFolder(_temp.Path);
        _data.Prepare([]);
        _current = new CurrentSettings(_data);
        var settings = _current.Load();
        settings.Letterboxd.Username = "example-user";
        _current.Save(settings);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>A fresh page, as on opening it again.</summary>
    private BunitContext Context(Action<IServiceCollection>? more = null)
    {
        var context = new BunitContext();
        var latest = new LatestResults(_data);
        if (latest.Run is null)
            latest.Replace(new RunStore(_data).Save(new SavedRun
            {
                RanAt = Now, Username = "example-user", Region = "GB", ExpiringSoonDays = 60,
                Films = { new SavedFilm { Film = new WatchlistFilm { Title = "Heat", FilmId = "1", Year = 1995 }, Offers = [] } },
            }));
        context.Services.AddSingleton(_data);
        context.Services.AddSingleton(_current);
        context.Services.AddSingleton(latest);
        context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        context.Services.AddSingleton<IRefreshStatus>(new FakeRefreshStatus());
        context.Services.AddSingleton<FilmExpiryChecker.Web.History.RunHistory>();
        var film = new CinemaFilm("Chinatown", 1974, null, 1, [new Screening("Phoenix", "Chinatown", 1974, Now.AddHours(11), "https://example.org/b")]);
        var cinemas = new CinemaService((_, _) => Task.FromResult(new CinemaSuggestionsResult(new WorthSeeingResult([film], [], [], [], []), [])),
            _current, latest, new FixedClock(Now), NullLogger<CinemaService>.Instance);
        context.Services.AddSingleton(cinemas);
        more?.Invoke(context.Services);
        context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));
        return context;
    }

    [Fact]
    public void Results_opens_with_the_order_last_chosen()
    {
        using (var first = Context())
            first.Render<Home>().Find(".order select").Change(FilmOrder.Imdb.ToString());

        using var again = Context();
        Assert.Equal("Imdb", again.Render<Home>().Find(".order select").GetAttribute("value"));
    }

    [Fact]
    public async Task In_cinemas_opens_with_the_order_last_chosen()
    {
        using (var first = Context())
        {
            await first.Services.GetRequiredService<CinemaService>().ReadAsync();
            first.Render<FilmExpiryChecker.Web.Components.Pages.Cinemas>().Find(".order select").Change(CinemaOrder.Rating.ToString());
        }

        using var again = Context();
        await again.Services.GetRequiredService<CinemaService>().ReadAsync();
        Assert.Equal("Rating", again.Render<FilmExpiryChecker.Web.Components.Pages.Cinemas>().Find(".order select").GetAttribute("value"));
    }

    [Fact]
    public void An_order_that_isnt_known_opens_as_the_usual_one()
    {
        _current.Remember(d => d.ResultsOrder = "Sideways");

        using var context = Context();
        Assert.Equal("Usual", context.Render<Home>().Find(".order select").GetAttribute("value"));
        Assert.Equal(CinemaOrder.Soonest, DisplaySettings.Parse("", CinemaOrder.Soonest));
        Assert.Equal(FilmOrder.Usual, DisplaySettings.Parse("99", FilmOrder.Usual));   // a number that isn't an order
    }

    [Fact]
    public void Saving_Settings_keeps_an_order_chosen_after_Settings_was_opened()
    {
        using var context = Context(services =>
        {
            services.AddSingleton(new ServiceCatalog(new HttpClient(new FakeHttp(_ => FakeHttp.NotFound())), _data, NullLoggerFactory.Instance));
            services.AddSingleton(new FamilyCalendar(new HttpClient(new FakeHttp(_ => FakeHttp.NotFound()))));
        });
        var settings = context.Render<WithPageActions<Settings>>();

        _current.Remember(d => d.ResultsOrder = "Letterboxd");   // chosen on Results meanwhile
        settings.Find("#cache").Input("3");
        settings.Find("form").Submit();

        settings.WaitForAssertion(() => Assert.Equal(3, _current.Load().Cache.ExpiryDays));
        Assert.Equal("Letterboxd", _current.Load().Display.ResultsOrder);
    }
}
