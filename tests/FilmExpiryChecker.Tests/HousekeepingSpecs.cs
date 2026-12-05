using System.Net;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>Keeping the data folder in order: old logs go, a locked file is skipped, and a fetch that failed is tried again.</summary>
public sealed class HousekeepingSpecs : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private DataFolder Data => new(_temp.Path);

    private string OldLog(string name, int daysOld)
    {
        Directory.CreateDirectory(Data.LogsFolder);
        var path = Path.Combine(Data.LogsFolder, name);
        File.WriteAllText(path, "a line");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysOld));
        return path;
    }

    [Fact]
    public async Task Starting_the_app_deletes_logs_over_30_days_old_and_keeps_the_rest()
    {
        Data.Prepare([]);
        var old = OldLog("app-2026-09-01.log", 31);
        var oldOutput = OldLog("app-output-2026-09-01-0900.log", 45);
        var recent = OldLog("launcher-2026-11-01.log", 29);

        using var app = new TestApp(dataRoot: _temp.Path);
        await app.CreateClient().GetAsync("/");

        Assert.False(File.Exists(old));
        Assert.False(File.Exists(oldOutput));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void A_log_still_in_use_is_left_for_next_time()
    {
        var old = OldLog("launcher-2026-09-01.log", 40);
        using (File.Open(old, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Empty(LogFiles.Prune(Data, DateTimeOffset.UtcNow));

        Assert.Equal(["launcher-2026-09-01.log"], LogFiles.Prune(Data, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void A_run_file_another_program_has_locked_is_skipped_not_thrown()
    {
        Data.Prepare([]);
        var store = new RunStore(Data);
        var older = store.Save(new SavedRun { RanAt = DateTimeOffset.UtcNow.AddDays(-1) });
        var newer = store.Save(new SavedRun { RanAt = DateTimeOffset.UtcNow });

        using var locked = File.Open(Path.Combine(Data.RunsFolder, newer.Id + ".json"), FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Null(store.Load(newer.Id));
        Assert.Equal(older.Id, store.Latest()?.Id);
    }

    [Fact]
    public async Task A_countrys_services_that_couldnt_be_fetched_are_tried_again_next_time()
    {
        var up = false;
        var http = new FakeHttp(_ => up
            ? FakeHttp.Json("""{"data":{"packages":[{"id":"p8","packageId":8,"clearName":"Netflix","technicalName":"netflix","icon":""}]}}""")
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        Data.Prepare([]);
        var catalog = new ServiceCatalog(new HttpClient(http), Data, NullLoggerFactory.Instance);

        var whileDown = await catalog.ServicesIn("GB");
        up = true;
        var afterwards = await catalog.ServicesIn("GB");

        Assert.Empty(whileDown);
        Assert.Equal(["Netflix"], afterwards.Select(s => s.Name));
    }
}
