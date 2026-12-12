using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Tests;

/// <summary>
/// Where the app's log goes (#150): its file in the data folder and the console, never the Windows event log,
/// which routine warnings (a site that couldn't be read) would flood, and which the tests would write into too.
/// </summary>
public sealed class AppLoggingSpecs
{
    [Fact]
    public void The_app_does_not_log_to_the_Windows_event_log()
    {
        using var app = new TestApp();

        var providers = app.Services.GetServices<ILoggerProvider>().Select(p => p.GetType().Name);

        Assert.DoesNotContain("EventLogLoggerProvider", providers);
    }

    [Fact]
    public void A_warning_is_written_to_the_app_log_in_the_data_folder()
    {
        using var app = new TestApp();
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FilmExpiryChecker.Check");

        log.LogWarning("Couldn't read the test site");

        var written = Directory.GetFiles(app.Data.LogsFolder, "app-*.log").Select(File.ReadAllText);
        Assert.Contains(written, text => text.Contains("[Warning] FilmExpiryChecker.Check: Couldn't read the test site"));
    }
}
