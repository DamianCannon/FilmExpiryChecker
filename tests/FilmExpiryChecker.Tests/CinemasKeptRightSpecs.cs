using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>A cinema whose listings are given, counting how often it's read.</summary>
internal sealed class ListedCinema(params Screening[] screenings) : ICinemaListings
{
    public int Reads { get; private set; }
    public string Cinema => "Phoenix";

    public Task<IReadOnlyList<Screening>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<Screening>>(screenings);
    }
}

internal static class CinemaReads
{
    /// <summary>Completes when the service next finishes a read (subscribe before causing it).</summary>
    public static Task Next(CinemaService service)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged()
        {
            if (service.Reading) return;
            service.Changed -= OnChanged;
            done.TrySetResult();
        }
        service.Changed += OnChanged;
        return done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}

/// <summary>In cinemas follows its settings and the films seen straight away (#77).</summary>
public sealed class CinemasKeptRightSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);
    private const string Calendar = "https://calendar.example.org/family/basic.ics";

    private readonly TempFolder _temp = new();
    private readonly DataFolder _data;
    private readonly CurrentSettings _current;

    public CinemasKeptRightSpecs()
    {
        _data = new DataFolder(_temp.Path);
        _data.Prepare([]);
        _current = new CurrentSettings(_data);
    }

    public void Dispose() => _temp.Dispose();

    private static Screening Showing(string title, int year, DateTimeOffset start, DateOnly? released = null) =>
        new("Phoenix", title, year, start, "https://example.org/book", RunningMinutes: 100, Released: released ?? new DateOnly(year, 6, 1));

    /// <summary>The real suggestions over a given cinema, with the family calendar answered from its fixture.</summary>
    private CinemaService Service(ListedCinema cinema)
    {
        var http = new FakeHttp(request => request.RequestUri!.ToString() == Calendar
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(Fixture.Read("calendar-family.ics")) }
            : FakeHttp.NotFound());
        var clock = new FixedClock(Now, instantWaits: true);
        var suggestions = new CinemaSuggestions(new HttpClient(http), _data, clock, cinemas: [cinema]);
        return new CinemaService((settings, ct) => suggestions.ReadAsync(settings, ct), _current, new LatestResults(_data), clock,
            NullLogger<CinemaService>.Instance);
    }

    private void Change(Action<AppSettings> change)
    {
        var settings = _current.Load();
        change(settings);
        _current.Save(settings);
    }

    private static IReadOnlyList<PlannedFilm> Plan(CinemaService service, AppSettings settings) =>
        CinemaPlan.For(service.Latest!.Films.Worth, settings.Cinemas, CinemaOrder.Rating, service.Latest.BusyOrNone);

    // "The Conversation at the Phoenix" is in the calendar on Tue 1 Dec 2026 at 19:30 London time: this showing (#147).
    private static readonly Screening Booked = Showing("The Conversation", 1974, LondonTime.At(new DateOnly(2026, 12, 1), new TimeOnly(19, 30)));

    [Fact]
    public async Task Removing_the_calendar_brings_back_a_showing_already_in_it_without_reading_the_cinemas_again()
    {
        Change(s => s.Cinemas.CalendarAddress = Calendar);
        var cinema = new ListedCinema(Booked);
        var service = Service(cinema);
        await service.ReadAsync();
        Assert.Empty(Plan(service, _current.Load()));   // the only showing is already in the calendar

        var reread = CinemaReads.Next(service);
        Change(s => s.Cinemas.CalendarAddress = "");
        await reread;

        Assert.Equal(["The Conversation"], Plan(service, _current.Load()).Select(p => p.Film.Title));
        Assert.Equal(1, cinema.Reads);   // its listings are kept: only the sorting and calendar are redone
    }

    [Fact]
    public async Task Changing_current_releases_from_12_to_6_months_moves_a_film_released_last_December_into_the_suggestions()
    {
        var cinema = new ListedCinema(Showing("Sentimental Value", 2025, Now.AddDays(2), released: new DateOnly(2025, 12, 15)));
        var service = Service(cinema);
        await service.ReadAsync();
        Assert.Equal(["Sentimental Value"], service.Latest!.Films.Current.Select(f => f.Title));

        var reread = CinemaReads.Next(service);
        Change(s => s.Cinemas.CurrentReleaseMonths = 6);
        await reread;

        Assert.Equal(["Sentimental Value"], service.Latest!.Films.Worth.Select(f => f.Title));
        Assert.Empty(service.Latest.Films.Current);
    }

    [Fact]
    public async Task A_settings_change_that_isnt_about_cinemas_doesnt_read_again()
    {
        var reads = 0;
        var service = new CinemaService((_, _) =>
            {
                reads++;
                return Task.FromResult(new CinemaSuggestionsResult(new WorthSeeingResult([], [], [], [], []), []));
            },
            _current, new LatestResults(_data), new FixedClock(Now), NullLogger<CinemaService>.Instance);
        await service.ReadAsync();

        Change(s => s.Cache.ExpiryDays = 3);
        await service.ReadAsync();   // opened again: still fresh, and nothing about cinemas changed

        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task Films_seen_are_sorted_again_once_told_of_an_import()
    {
        var cinema = new ListedCinema(Showing("Nosferatu", 1922, Now.AddDays(1)));
        var service = Service(cinema);
        await service.ReadAsync();
        Assert.Equal(["Nosferatu"], service.Latest!.Films.Worth.Select(f => f.Title));

        new SeenFilmStore(_data).ImportExport([new SeenFilm("Nosferatu", 1922)], "example-user", Now);
        await service.SeenFilmsChangedAsync();

        Assert.Equal(["Nosferatu"], service.Latest!.Films.Seen.Select(f => f.Title));
        Assert.Equal(1, cinema.Reads);
    }

    [Fact]
    public async Task A_read_asked_for_while_one_is_running_runs_after_it_never_alongside_and_isnt_dropped()
    {
        var (running, mostAtOnce, reads) = (0, 0, 0);
        var firstMayFinish = new TaskCompletionSource();
        var firstStarted = new TaskCompletionSource();
        var service = new CinemaService(async (_, _) =>
            {
                var now = Interlocked.Increment(ref running);
                mostAtOnce = Math.Max(mostAtOnce, now);
                if (Interlocked.Increment(ref reads) == 1)
                {
                    firstStarted.SetResult();
                    await firstMayFinish.Task;
                }
                Interlocked.Decrement(ref running);
                return new CinemaSuggestionsResult(new WorthSeeingResult([], [], [], [], []), []);
            },
            _current, new LatestResults(_data), new FixedClock(Now), NullLogger<CinemaService>.Instance);

        var first = service.ReadAsync(force: true);
        await firstStarted.Task;
        await service.ReadAsync(force: true);   // returns at once: one is under way
        Assert.Equal(1, reads);
        firstMayFinish.SetResult();
        await first;                            // the first call runs the queued one before it returns

        Assert.Equal((2, 1), (reads, mostAtOnce));
    }

    // ── Settings ────────────────────────────────────────────────────────────────

    [Fact]
    public void Saving_a_change_to_the_In_cinemas_settings_says_In_cinemas_is_being_updated()
    {
        var before = new AppSettings();
        var after = new AppSettings { Cinemas = { WeekdaysFrom = "18:00" } };

        Assert.Equal(SettingsEffect.UpdateCinemas, SettingsChange.Effect(before, after));
        Assert.Equal(SettingsEffect.Nothing, SettingsChange.Effect(before, new AppSettings { Cache = { ExpiryDays = 3 } }));
    }

    // ── Seen by TMDB ID ─────────────────────────────────────────────────────────

    [Fact]
    public void A_film_seen_under_another_title_but_the_same_TMDB_ID_is_left_out()
    {
        var showing = new Screening("Phoenix", "Witness for the Prosecution (35mm)", 1957, Now.AddDays(1), null, TmdbId: 37257,
            Released: new DateOnly(1957, 12, 17));
        var seen = new SeenList([new SeenFilm("Zeugin der Anklage", 1957, TmdbId: 37257)]);

        var result = WorthSeeing.Sort(WorthSeeing.Films([showing]), seen.Has, 12, seen.HasTmdb);

        Assert.Single(result.Seen);
        Assert.Empty(result.Worth);
    }
}
