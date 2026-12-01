using Bunit;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>Skipping screenings when the family calendar is busy (#60).</summary>
public sealed class BusyCalendarSpecs : IDisposable
{
    private static readonly DateTimeOffset From = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
    private const string SecretAddress = "https://calendar.google.com/calendar/ical/family%40example.org/private-0123456789abcdef0123456789abcdef/basic.ics";

    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    private static IReadOnlyList<BusyTime> Busy(DateTimeOffset? from = null, int days = 30) =>
        BusyTimes.Read(Fixture.Read("calendar-family.ics"), from ?? From, (from ?? From).AddDays(days));

    private static Screening At(DateTimeOffset start, int minutes = 100) => new("Phoenix", "Film", 1970, start, "https://example.org/book", RunningMinutes: minutes);

    private static DateTimeOffset London(int year, int month, int day, int hour, int minute = 0) =>
        LondonTime.At(new DateOnly(year, month, day), new TimeOnly(hour, minute));

    // ── Reading the calendar ────────────────────────────────────────────────────

    [Fact]
    public void A_timed_event_is_busy_in_its_own_time_zone()
    {
        var dinner = Busy().Single(b => b.What == "Dinner out");

        Assert.Equal((London(2026, 12, 1, 18), London(2026, 12, 1, 21)), (dinner.Start, dinner.End));
    }

    [Fact]
    public void A_weekly_event_repeats_and_a_cancelled_week_is_free()
    {
        var swimming = Busy().Where(b => b.What == "Swimming").Select(b => b.Start).ToList();

        Assert.Equal([London(2026, 12, 5, 10), London(2026, 12, 19, 10), London(2026, 12, 26, 10)], swimming);   // 12 Dec cancelled
    }

    [Fact]
    public void An_all_day_event_is_busy_only_if_marked_busy()
    {
        var busy = Busy();

        Assert.DoesNotContain(busy, b => b.What == "Bin day");        // marked free
        Assert.DoesNotContain(busy, b => b.What == "School closed");  // not marked either way
        var away = Assert.Single(busy, b => b.What == "Away for the weekend");
        Assert.Equal((London(2026, 12, 5, 0), London(2026, 12, 6, 0)), (away.Start, away.End));
    }

    [Fact]
    public void A_timed_event_marked_free_isnt_busy()
    {
        Assert.DoesNotContain(Busy(), b => b.What == "Maybe drinks");
    }

    [Fact]
    public void A_weekly_evening_event_stays_at_7pm_London_time_across_the_clocks_going_forward()
    {
        var choir = Busy(new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero), days: 60).Where(b => b.What == "Choir").ToList();

        Assert.Equal(6, choir.Count);
        Assert.Equal(new DateTimeOffset(2027, 3, 9, 19, 0, 0, TimeSpan.Zero), choir[0].Start);                                  // 9 Mar: 19:00 GMT
        Assert.Equal(new DateTimeOffset(2027, 3, 23, 19, 0, 0, TimeSpan.Zero), choir[2].Start);                                 // 19:00 GMT = 19:00Z
        Assert.Equal(new DateTimeOffset(2027, 3, 30, 18, 0, 0, TimeSpan.Zero), choir[3].Start);                                 // 19:00 BST = 18:00Z
    }

    // ── Clashes ─────────────────────────────────────────────────────────────────

    [Fact]
    public void A_showing_during_an_event_clashes()
    {
        Assert.Equal("Dinner out", BusyTimes.ClashOf(At(London(2026, 12, 1, 19, 30)), Busy(), 30)?.What);
    }

    [Fact]
    public void Travel_time_either_side_counts_as_busy()
    {
        // Dinner ends at 21:00: a 21:15 showing needs leaving at 20:45.
        var showing = At(London(2026, 12, 1, 21, 15));

        Assert.NotNull(BusyTimes.ClashOf(showing, Busy(), travelMinutes: 30));
        Assert.Null(BusyTimes.ClashOf(showing, Busy(), travelMinutes: 10));
    }

    [Fact]
    public void Travel_time_after_the_film_counts_too()
    {
        // A 15:30 film of 100 minutes ends 17:10; back home by 17:40 with 30 minutes' travel, before dinner at 18:00.
        Assert.Null(BusyTimes.ClashOf(At(London(2026, 12, 1, 15, 30)), Busy(), 30));
        Assert.NotNull(BusyTimes.ClashOf(At(London(2026, 12, 1, 15, 30)), Busy(), 60));
    }

    [Fact]
    public void A_clashing_showing_is_left_out_or_greyed_as_set()
    {
        var film = new CinemaFilm("Film", 1970, null, 1, [At(London(2026, 12, 1, 19, 30)), At(London(2026, 12, 2, 19, 30))]);
        var hide = new CinemaSettings();
        var grey = new CinemaSettings { Clashes = ClashDisplay.Grey };

        var hidden = CinemaPlan.For([film], hide, CinemaOrder.Rating, Busy()).Single();
        var greyed = CinemaPlan.For([film], grey, CinemaOrder.Rating, Busy()).Single();

        Assert.Equal([new DateOnly(2026, 12, 2)], hidden.Days.Select(d => d.Day));
        Assert.Equal(["Dinner out", null], greyed.Days.SelectMany(d => d.Showings).Select(s => s.Clash?.What));
        Assert.Equal(London(2026, 12, 2, 19, 30), greyed.First.Start);   // "soonest" goes by the first free showing
    }

    // ── The address is a secret ─────────────────────────────────────────────────

    private sealed class RecordingLoggers : ILoggerFactory, ILoggerProvider, ILogger
    {
        public List<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines) Lines.Add(formatter(state, exception) + " " + exception);
        }
    }

    private sealed class NoCinemas : ICinemaListings
    {
        public string Cinema => "Phoenix";
        public Task<IReadOnlyList<Screening>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Screening>>([]);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.NotFound)]
    [InlineData(System.Net.HttpStatusCode.OK)]   // answered, but not a calendar
    public async Task A_calendar_that_cant_be_read_is_said_so_without_its_address_and_the_address_is_never_logged(System.Net.HttpStatusCode status)
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var loggers = new RecordingLoggers();
        var http = new FakeHttp(_ => new HttpResponseMessage(status) { Content = new StringContent("<html>not a calendar</html>") });
        var settings = new AppSettings { Cinemas = { CalendarAddress = SecretAddress } };

        var result = await new CinemaSuggestions(new HttpClient(http), data, new FixedClock(From), loggers, [new NoCinemas()]).ReadAsync(settings);

        var problem = Assert.Single(result.Problems);
        Assert.StartsWith("Your calendar couldn't be read", problem.Reason);
        Assert.DoesNotContain("private-0123456789", problem.Reason);
        Assert.DoesNotContain(loggers.Lines, line => line.Contains("private-0123456789") || line.Contains("calendar.google.com"));
        Assert.Contains(SecretAddress, http.RequestedUrls);
    }

    [Fact]
    public async Task A_calendar_that_can_be_read_gives_its_busy_times()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var http = new FakeHttp(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(Fixture.Read("calendar-family.ics")) });

        var result = await new CinemaSuggestions(new HttpClient(http), data, new FixedClock(From), cinemas: [new NoCinemas()])
            .ReadAsync(new AppSettings { Cinemas = { CalendarAddress = SecretAddress } });

        Assert.Empty(result.Problems);
        Assert.Contains(result.BusyOrNone, b => b.What == "Dinner out");
    }

    [Fact]
    public async Task The_address_never_appears_on_any_page()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var saved = SettingsStore.Load(data.SettingsFile);
        saved.Letterboxd.Username = "example-user";
        saved.Cinemas.CalendarAddress = SecretAddress;
        SettingsStore.Save(data.SettingsFile, saved);
        using var app = new TestApp(dataRoot: _temp.Path);
        var client = app.CreateClient();

        foreach (var page in new[] { "/", "/settings", "/cinemas", "/trials", "/history" })
        {
            var html = await client.GetStringAsync(page);
            Assert.DoesNotContain("private-0123456789", html);
        }
    }

    [Fact]
    public void Settings_says_a_calendar_is_connected_without_showing_it()
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var saved = SettingsStore.Load(data.SettingsFile);
        saved.Letterboxd.Username = "example-user";
        saved.Cinemas.CalendarAddress = SecretAddress;
        SettingsStore.Save(data.SettingsFile, saved);
        _context.Services.AddSingleton(data);
        _context.Services.AddSingleton(new CurrentSettings(data));
        _context.Services.AddSingleton(IdleCinemas.For(data));
        _context.Services.AddSingleton(new FamilyCalendar(new HttpClient(new FakeHttp(_ => FakeHttp.NotFound()))));
        _context.Services.AddSingleton(new ServiceCatalog(new HttpClient(new FakeHttp(_ => FakeHttp.NotFound())), data, NullLoggerFactory.Instance));
        _context.Services.AddSingleton(new LatestResults(data));
        _context.Services.AddSingleton<IRefreshStatus>(new FakeRefreshStatus());
        _context.Services.AddSingleton<TimeProvider>(new FixedClock(From));
        _context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Static", isInteractive: false));

        var page = _context.Render<WithPageActions<FilmExpiryChecker.Web.Components.Pages.Settings>>();

        Assert.Contains("A calendar is connected.", page.Find(".calendar-connected").TextContent);
        Assert.DoesNotContain("private-0123456789", page.Markup);
        Assert.Equal("password", page.Find("#calendar").GetAttribute("type"));
    }
}
