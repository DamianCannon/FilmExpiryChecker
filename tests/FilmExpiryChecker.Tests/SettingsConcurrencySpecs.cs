using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Settings;

namespace FilmExpiryChecker.Tests;

/// <summary>
/// settings.json is read and written from several threads at once (#134): pages saving, the phone remembering its
/// filters, the refresh and the hourly batch reading it. No save may fail, and none may undo another's change.
/// </summary>
public sealed class SettingsConcurrencySpecs : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private DataFolder Data
    {
        get
        {
            var data = new DataFolder(_temp.Path);
            data.Prepare([]);
            return data;
        }
    }

    [Fact]
    public async Task Reads_alongside_saves_and_remembered_changes_never_break_a_save_or_lose_a_change()
    {
        var data = Data;
        var current = new CurrentSettings(data);
        using var stop = new CancellationTokenSource();
        const int Changes = 60;

        // The refresh and the hourly batch read the file directly; the status bar reads it through CurrentSettings.
        var readers = Enumerable.Range(0, 3).Select(i => Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
                _ = i == 0 ? current.Load() : SettingsStore.Load(data.SettingsFile);
        })).ToList();
        var saves = Task.Run(() =>
        {
            for (var i = 0; i < Changes; i++)
            {
                var settings = current.Load();
                settings.Letterboxd.Username = $"user-{i}";
                current.Save(settings);
            }
        });
        var remembered = Task.Run(() =>
        {
            for (var i = 0; i < Changes; i++)
            {
                var name = $"group-{i}";
                current.Remember(d => d.FoldedGroups = [.. d.FoldedGroups ?? [], name]);
            }
        });

        await Task.WhenAll(saves, remembered);   // either throws if a save failed
        await stop.CancelAsync();
        await Task.WhenAll(readers);

        var final = SettingsStore.Load(data.SettingsFile);
        Assert.Equal(($"user-{Changes - 1}", Changes), (final.Letterboxd.Username, final.Display.FoldedGroups!.Distinct().Count()));
    }

    [Fact]
    public void A_settings_file_that_cant_be_opened_gives_the_defaults_and_says_so_rather_than_throwing()
    {
        var data = Data;
        var settings = SettingsStore.Load(data.SettingsFile);
        settings.Letterboxd.Username = "example-user";
        SettingsStore.Save(data.SettingsFile, settings);

        using (new FileStream(data.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(("", "it can't be opened"), (SettingsStore.Load(data.SettingsFile).Letterboxd.Username, SettingsStore.Problem(data.SettingsFile)));
        }
    }

    [Fact]
    public void Saving_settings_keeps_a_filter_changed_on_the_phone_while_the_settings_page_was_open()
    {
        var current = new CurrentSettings(Data);
        var opened = current.Load();   // the Settings page, as it opened
        current.Remember(d => d.DiscoverMinScore = 7.0);   // the phone

        opened.JustWatch.ExpiringSoonDays = 21;
        current.Save(opened);

        var saved = current.Load();
        Assert.Equal((7.0, 21), (saved.Display.DiscoverMinScore, saved.JustWatch.ExpiringSoonDays));
    }
}
