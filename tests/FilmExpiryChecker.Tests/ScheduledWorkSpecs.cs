using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Refresh;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>The hourly check that keeps an app left running in the background up to date (#114).</summary>
public sealed class ScheduledWorkSpecs : IDisposable
{
    private static readonly TimeZoneInfo Plus10 = TimeZoneInfo.CreateCustomTimeZone("Test+10", TimeSpan.FromHours(10), "Test+10", "Test+10");

    private static DateTimeOffset Local(int day, int hour) => new DateTimeOffset(2026, 12, day, hour, 0, 0, TimeSpan.FromHours(10)).ToUniversalTime();

    private readonly TempFolder _temp = new();
    private readonly FakeRefreshStatus _refresh = new();

    public void Dispose() => _temp.Dispose();

    private ScheduledWork Schedule(TimeProvider clock)
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        var settings = SettingsStore.Load(data.SettingsFile);
        settings.Letterboxd.Username = "example-user";
        SettingsStore.Save(data.SettingsFile, settings);
        return new ScheduledWork(new AutoRefresh(_refresh, data, clock), _refresh, clock, NullLogger<ScheduledWork>.Instance);
    }

    [Fact]
    public async Task A_tick_on_a_new_day_starts_the_refresh()
    {
        await _refresh.Push(new RefreshState.Idle(Local(2, 19)));

        Schedule(new FixedClock(Local(3, 8), Plus10)).Tick();

        Assert.Equal(1, _refresh.Requests);
    }

    [Fact]
    public async Task A_second_tick_the_same_day_starts_nothing()
    {
        await _refresh.Push(new RefreshState.Idle(Local(2, 19)));
        var schedule = Schedule(new ManualClock(Local(3, 8), Plus10));
        schedule.Tick();
        await _refresh.Push(new RefreshState.Idle(Local(3, 8)));   // that refresh finished

        schedule.Tick();

        Assert.Equal(1, _refresh.Requests);
    }

    [Fact]
    public async Task A_tick_while_a_refresh_is_running_starts_nothing()
    {
        await _refresh.Push(new RefreshState.Running(FilmExpiryChecker.Running.RunStep.CheckingFilms, 3, 10, Local(3, 7), Local(2, 19)));

        Schedule(new FixedClock(Local(3, 8), Plus10)).Tick();

        Assert.Equal(0, _refresh.Requests);
    }

    [Fact]
    public async Task Running_in_the_app_it_ticks_hourly_and_starts_the_days_refresh_untouched()
    {
        await _refresh.Push(new RefreshState.Idle(Local(2, 19)));
        var clock = new ManualClock(Local(2, 22), Plus10);
        var schedule = Schedule(clock);
        await schedule.StartAsync(CancellationToken.None);
        try
        {
            // The timer is made on a background thread (#139: assuming it already existed made this test flaky).
            await Awaits.For(clock.TimerCreated, "the hourly timer to be made");
            Assert.Equal(new[] { TimeSpan.FromHours(1) }, clock.Periods);
            clock.Now = Local(3, 8);
            clock.Fire();
            await Awaits.For(_refresh.Requested, "the day's refresh to be asked for");   // the tick is handled on another thread
        }
        finally
        {
            await schedule.StopAsync(CancellationToken.None);
        }
        Assert.Equal(1, _refresh.Requests);
    }

    [Fact]
    public void The_web_app_runs_it()
    {
        using var app = new TestApp(FakeSites.Create(), _temp.Path, new FixedClock(Local(3, 8), Plus10), autoRefreshOnStart: true);

        Assert.Contains(app.Services.GetServices<IHostedService>(), s => s is ScheduledWork);
    }
}

