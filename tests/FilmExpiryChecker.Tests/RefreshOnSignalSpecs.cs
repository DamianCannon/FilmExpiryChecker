using FilmExpiryChecker.Web.Refresh;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>
/// "Refresh now" from the launcher's notification-area menu, by a named Windows event (#114). No test sleeps (#139):
/// the event is auto-reset, so one set before the service waits stays set until it's taken, and each test waits for
/// the refresh it asks for.
/// </summary>
public sealed class RefreshOnSignalSpecs
{
    private readonly FakeRefreshStatus _refresh = new();
    private readonly string _name = $@"Local\FilmExpiryChecker.Tests.Refresh.{Guid.NewGuid():N}";

    private RefreshOnSignal Service(string? name) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [RefreshOnSignal.Setting] = name }).Build(),
            _refresh, NullLogger<RefreshOnSignal>.Instance);

    [Fact]
    public async Task Setting_the_launchers_event_asks_for_a_refresh()
    {
        var service = Service(_name);
        await service.StartAsync(CancellationToken.None);
        try
        {
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, _name);
            signal.Set();
            await Awaits.For(_refresh.WhenRequests(1), "the refresh to be asked for");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
        Assert.Equal(1, _refresh.Requests);
    }

    [Fact]
    public async Task Each_signal_asks_once()
    {
        var service = Service(_name);
        await service.StartAsync(CancellationToken.None);
        try
        {
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, _name);
            signal.Set();
            await Awaits.For(_refresh.WhenRequests(1), "the first refresh");
            signal.Set();
            await Awaits.For(_refresh.WhenRequests(2), "the second refresh");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);   // waits for its thread to end: no more can be asked after
        }
        Assert.Equal(2, _refresh.Requests);
    }

    [Fact]
    public async Task With_no_event_named_nothing_listens()
    {
        var service = Service(null);

        await service.StartAsync(CancellationToken.None);

        // It starts on another thread; one that listens never ends, so this would time out.
        await Awaits.For(service.ExecuteTask!, "the service to see there's nothing to listen for");
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Stopping_the_app_stops_the_wait()
    {
        var service = Service(_name);
        await service.StartAsync(CancellationToken.None);
        using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, _name))
        {
            signal.Set();
            await Awaits.For(_refresh.WhenRequests(1), "the service to be listening");   // it is: it answered
        }

        using var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(5));   // a stop that isn't heard fails, not hangs
        await service.StopAsync(giveUp.Token);

        Assert.True(service.ExecuteTask!.IsCompleted);
    }

    [Fact]
    public void The_web_app_runs_it()
    {
        using var app = new TestApp(FakeSites.Create());

        Assert.Contains(app.Services.GetServices<IHostedService>(), s => s is RefreshOnSignal);
    }
}
