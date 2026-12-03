using FilmExpiryChecker.Web.Refresh;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>"Refresh now" from the launcher's notification-area menu, by a named Windows event (#114).</summary>
public sealed class RefreshOnSignalSpecs
{
    private readonly FakeRefreshStatus _refresh = new();
    private readonly string _name = $@"Local\FilmExpiryChecker.Tests.Refresh.{Guid.NewGuid():N}";

    private RefreshOnSignal Service(string? name) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [RefreshOnSignal.Setting] = name }).Build(),
            _refresh, NullLogger<RefreshOnSignal>.Instance);

    private async Task<int> RequestsAfterSignal(string? listening)
    {
        var service = Service(listening);
        await service.StartAsync(CancellationToken.None);
        try
        {
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, _name);
            await Task.Delay(100);   // the service is waiting on the same event by now
            signal.Set();
            for (var waited = 0; _refresh.Requests == 0 && waited < 2000; waited += 20) await Task.Delay(20);
            return _refresh.Requests;
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Setting_the_launchers_event_asks_for_a_refresh() =>
        Assert.Equal(1, await RequestsAfterSignal(_name));

    [Fact]
    public async Task Each_signal_asks_once()
    {
        var service = Service(_name);
        await service.StartAsync(CancellationToken.None);
        try
        {
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, _name);
            await Task.Delay(100);
            signal.Set();
            for (var waited = 0; _refresh.Requests < 1 && waited < 2000; waited += 20) await Task.Delay(20);
            signal.Set();
            for (var waited = 0; _refresh.Requests < 2 && waited < 2000; waited += 20) await Task.Delay(20);
            await Task.Delay(100);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
        Assert.Equal(2, _refresh.Requests);
    }

    [Fact]
    public async Task With_no_event_named_nothing_listens()
    {
        var service = Service(null);

        await service.StartAsync(CancellationToken.None);
        await Task.WhenAny(service.ExecuteTask!, Task.Delay(2000));   // it starts on another thread; one that listens never ends

        Assert.True(service.ExecuteTask!.IsCompleted);
        await service.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(1)).Token);
    }

    [Fact]
    public async Task Stopping_the_app_stops_the_wait()
    {
        var service = Service(_name);
        await service.StartAsync(CancellationToken.None);

        await Task.Delay(100);   // waiting on the event by now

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
