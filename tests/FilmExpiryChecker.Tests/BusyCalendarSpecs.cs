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

    // ── Already in the calendar (#147) ──────────────────────────────────────────
    // The calendar is shared: only an event that is the showing itself (same start, named for the film) counts.

    private static readonly DateTimeOffset Zhivago = London(2026, 12, 13, 12, 30);

    private static Screening Showing(string title, DateTimeOffset start, int minutes = 200) =>
        new("Phoenix", title, 1965, start, "https://example.org/book", RunningMinutes: minutes);

    private static BusyTime Event(string what, DateTimeOffset start, int hours = 3) => new(start, start.AddHours(hours), what);

    [Fact]
    public void An_event_at_the_showings_time_named_for_the_film_is_the_showing()
    {
        var booked = Event("Dr Zhivago Film", Zhivago);

        Assert.Same(booked, BusyTimes.BookingOf(Showing("Doctor Zhivago", Zhivago), [Event("Lunch", Zhivago.AddHours(-2)), booked], "Doctor Zhivago"));
    }

    [Fact]
    public void Letterboxds_name_for_the_film_matches_too()
    {
        // The Phoenix's own page calls it "Phoenix Classics - Doctor Zhivago"; that still has "zhivago" in it, but a
        // cinema title with nothing in common needs Letterboxd's name.
        var showing = Showing("Doktor Schiwago (35mm)", Zhivago);

        Assert.Null(BusyTimes.BookingOf(showing, [Event("Zhivago", Zhivago)], showing.Title));
        Assert.NotNull(BusyTimes.BookingOf(showing, [Event("Zhivago", Zhivago)], showing.Title, "Doctor Zhivago"));
    }

    [Theory]
    [InlineData("Dentist")]
    [InlineData("Film night")]           // only common words in common
    [InlineData("The cinema")]
    public void An_event_at_the_same_time_not_named_for_the_film_isnt(string what)
    {
        Assert.Null(BusyTimes.BookingOf(Showing("Doctor Zhivago", Zhivago), [Event(what, Zhivago)], "Doctor Zhivago"));
    }

    [Fact]
    public void A_common_word_shared_with_the_title_isnt_enough()
    {
        var start = London(2026, 12, 13, 14);
        var showing = Showing("A Night at the Opera", start);

        Assert.Null(BusyTimes.BookingOf(showing, [Event("Night out", start)], showing.Title));
        Assert.NotNull(BusyTimes.BookingOf(showing, [Event("Opera with Mum", start)], showing.Title));
    }

    [Fact]
    public void The_plan_matches_by_Letterboxds_name_when_the_cinemas_title_differs()
    {
        var film = new CinemaFilm("Doktor Schiwago (35mm)", 1965, null, 907, [Showing("Doktor Schiwago (35mm)", Zhivago)],
            new FilmDetails("Doctor Zhivago", "doctor-zhivago", 4.0, 1000, null, 7.9, 1000));

        var planned = CinemaPlan.For([film], new CinemaSettings { WeekendsFrom = "00:00" }, CinemaOrder.Rating, [Event("Zhivago", Zhivago)]);

        Assert.Empty(planned);   // its only showing is already in the calendar
    }

    [Theory]
    [InlineData(-15)]   // named for the film, but a quarter of an hour off: another showing, or another plan
    [InlineData(15)]
    [InlineData(-60)]   // overlapping it
    public void An_event_named_for_the_film_at_another_time_isnt(int minutesOff)
    {
        Assert.Null(BusyTimes.BookingOf(Showing("Doctor Zhivago", Zhivago), [Event("Dr Zhivago Film", Zhivago.AddMinutes(minutesOff))], "Doctor Zhivago"));
    }

    [Theory]
    [InlineData("Up", "Up with the kids", true)]
    [InlineData("Up", "Pick up shopping", true)]    // "up" is there, whole: a short title can only be matched so far
    [InlineData("Up", "Upholstery fitting", false)]
    [InlineData("It", "Italian lesson", false)]
    public void A_title_of_only_short_or_common_words_must_appear_whole(string title, string what, bool matches)
    {
        var start = London(2026, 12, 13, 14);

        Assert.Equal(matches, BusyTimes.BookingOf(Showing(title, start), [Event(what, start)], title) is not null);
    }

    [Fact]
    public void Case_punctuation_and_accents_are_ignored()
    {
        var start = London(2026, 12, 13, 14);

        Assert.NotNull(BusyTimes.BookingOf(Showing("Amélie", start), [Event("AMELIE!", start)], "Amélie"));
    }

    [Fact]
    public void Someone_elses_event_overlapping_a_showing_no_longer_hides_it()
    {
        // Persona, 27 Dec at 14:00, was hidden by another's event from 09:00 to 14:00 (with travel time, it overlapped).
        var persona = new CinemaFilm("Persona", 1966, null, 797, [Showing("Persona", London(2026, 12, 27, 14), 85)]);

        var planned = CinemaPlan.For([persona], new CinemaSettings(), CinemaOrder.Rating,
            [Event("Busy", London(2026, 12, 27, 9), hours: 5), Event("Dinner out", London(2026, 12, 27, 14, 30))]);

        var showing = Assert.Single(Assert.Single(planned).Days.SelectMany(d => d.Showings));
        Assert.Null(showing.Clash);
    }

    [Fact]
    public void A_showing_already_in_the_calendar_is_left_out_or_greyed_as_set()
    {
        var film = new CinemaFilm("Doctor Zhivago", 1965, null, 907, [Showing("Doctor Zhivago", Zhivago), Showing("Doctor Zhivago", Zhivago.AddDays(1))]);
        IReadOnlyList<BusyTime> calendar = [Event("Dr Zhivago Film", Zhivago)];

        var hidden = CinemaPlan.For([film], new CinemaSettings { WeekdaysFrom = "00:00", WeekendsFrom = "00:00" }, CinemaOrder.Rating, calendar).Single();
        var greyed = CinemaPlan.For([film], new CinemaSettings { WeekdaysFrom = "00:00", WeekendsFrom = "00:00", Clashes = ClashDisplay.Grey }, CinemaOrder.Rating, calendar).Single();

        Assert.Equal([new DateOnly(2026, 12, 14)], hidden.Days.Select(d => d.Day));
        Assert.Equal(["Dr Zhivago Film", null], greyed.Days.SelectMany(d => d.Showings).Select(s => s.Clash?.What));
        Assert.Equal(Zhivago.AddDays(1), greyed.First.Start);   // "soonest" goes by the first showing not already booked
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
