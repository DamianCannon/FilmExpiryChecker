using FilmExpiryChecker.Config;
using FilmExpiryChecker.Launching;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Tests;

/// <summary>The launcher's decisions about keeping the app running in the background (#114).</summary>
public sealed class BackgroundLaunchingSpecs : IDisposable
{
    private const string LocalAppData = @"C:\Users\someone\AppData\Local";

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    // ── Closing the window ─────────────────────────────────────────────────────

    [Fact] public void With_keep_running_on_closing_the_window_goes_to_the_tray() =>
        Assert.Equal(OnClose.ToTray, Background.WhenWindowCloses(keepRunning: true, launcherStartedIt: true));

    [Fact] public void With_keep_running_off_closing_the_window_stops_the_app() =>
        Assert.Equal(OnClose.StopTheApp, Background.WhenWindowCloses(keepRunning: false, launcherStartedIt: true));

    [Fact] public void Windows_shutting_down_stops_the_app_even_with_keep_running_on() =>
        Assert.Equal(OnClose.StopTheApp, Background.WhenWindowCloses(keepRunning: true, launcherStartedIt: true, windowsEnding: true));

    [Fact] public void An_app_started_some_other_way_is_left_running_whatever_the_setting() =>
        Assert.Equal(OnClose.LeaveRunning, Background.WhenWindowCloses(keepRunning: true, launcherStartedIt: false));

    // ── Reading the setting ────────────────────────────────────────────────────

    [Fact]
    public void The_choices_are_read_from_settings_as_the_app_saves_them()
    {
        var settings = new AppSettings { Background = { KeepRunning = true, StartAtSignIn = true } };
        SettingsStore.Save(_temp.File("settings.json"), settings);

        Assert.Equal(new BackgroundChoice(true, true), Background.Read(File.ReadAllText(_temp.File("settings.json"))));
    }

    [Fact]
    public void Settings_saved_with_both_off_read_as_off()
    {
        SettingsStore.Save(_temp.File("settings.json"), new AppSettings());

        Assert.Equal(BackgroundChoice.Off, Background.Read(File.ReadAllText(_temp.File("settings.json"))));
    }

    [Fact] public void Keep_running_alone_is_read_as_such() =>
        Assert.Equal(new BackgroundChoice(true, false), Background.Read("""{"Background":{"KeepRunning":true,"StartAtSignIn":false}}"""));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("""{"Letterboxd":{"Username":"x"}}""")]
    [InlineData("""{"Background":"yes"}""")]
    [InlineData("[]")]
    public void Missing_or_unreadable_settings_read_as_off(string? json) =>
        Assert.Equal(BackgroundChoice.Off, Background.Read(json));

    // ── Names scoped to the data folder ────────────────────────────────────────

    [Fact] public void For_the_usual_data_folder_the_names_are_unchanged() =>
        Assert.Equal(@"Local\FilmExpiryChecker.Launcher",
            Background.Scoped(@"Local\FilmExpiryChecker.Launcher", LocalAppData + @"\FilmExpiryChecker", LocalAppData));

    [Fact] public void The_usual_folder_written_another_way_is_still_the_usual_one() =>
        Assert.Equal(@"Local\FilmExpiryChecker.Launcher",
            Background.Scoped(@"Local\FilmExpiryChecker.Launcher", LocalAppData.ToUpperInvariant() + @"\FilmExpiryChecker\", LocalAppData));

    [Fact] public void Another_data_folder_gets_names_of_its_own() =>
        Assert.NotEqual(@"Local\FilmExpiryChecker.Launcher",
            Background.Scoped(@"Local\FilmExpiryChecker.Launcher", @"C:\Temp\scratch-data", LocalAppData));

    [Fact] public void Two_other_folders_get_different_names() =>
        Assert.NotEqual(Background.Scoped("n", @"C:\Temp\one", LocalAppData), Background.Scoped("n", @"C:\Temp\two", LocalAppData));

    [Fact] public void The_same_other_folder_always_gets_the_same_name() =>
        Assert.Equal(Background.Scoped("n", @"C:\Temp\one", LocalAppData), Background.Scoped("n", @"c:\temp\ONE\", LocalAppData));

    // ── Start at sign-in ───────────────────────────────────────────────────────

    [Fact] public void At_sign_in_the_launcher_starts_straight_into_the_tray() =>
        Assert.Equal("\"C:\\Apps\\FilmExpiryChecker.Launcher.exe\" --background",
            Background.SignInCommand(@"C:\Apps\FilmExpiryChecker.Launcher.exe", []));

    [Fact] public void A_launcher_run_with_arguments_for_the_app_is_never_registered() =>
        Assert.Null(Background.SignInCommand(@"C:\Apps\FilmExpiryChecker.Launcher.exe", ["--data", @"C:\Temp\scratch"]));
}
