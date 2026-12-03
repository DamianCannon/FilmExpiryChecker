using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FilmExpiryChecker.Launching;

/// <summary>What closing the app's window does (#114).</summary>
public enum OnClose
{
    /// <summary>The app keeps running, with an icon in the notification area to open it again or quit.</summary>
    ToTray,

    /// <summary>The launcher stops the app it started, as it always did.</summary>
    StopTheApp,

    /// <summary>The app was started some other way: the launcher leaves it running and goes.</summary>
    LeaveRunning,
}

/// <summary>The settings the launcher reads from the app's settings.json (the app's <c>Background</c> section).</summary>
public sealed record BackgroundChoice(bool KeepRunning, bool StartAtSignIn)
{
    public static readonly BackgroundChoice Off = new(false, false);
}

/// <summary>Keeping the app running in the background (#114): the launcher's decisions about it.</summary>
public static class Background
{
    /// <summary>The launcher argument that starts the app straight into the notification area, as at sign-in.</summary>
    public const string Argument = "--background";

    /// <summary>The name of the launcher's value under the user's Run key.</summary>
    public const string RunValueName = "FilmExpiryChecker";

    /// <summary>
    /// The notification area only for an app the launcher started: one started some other way can't be stopped from
    /// there, so a Quit in its menu would do nothing. Windows shutting down or signing out stops it, whatever the setting.
    /// </summary>
    public static OnClose WhenWindowCloses(bool keepRunning, bool launcherStartedIt, bool windowsEnding = false) =>
        !launcherStartedIt ? OnClose.LeaveRunning
        : keepRunning && !windowsEnding ? OnClose.ToTray
        : OnClose.StopTheApp;

    /// <summary>The choices in settings.json; off if the file is missing or can't be read.</summary>
    public static BackgroundChoice Read(string? settingsJson)
    {
        if (string.IsNullOrWhiteSpace(settingsJson)) return BackgroundChoice.Off;
        try
        {
            using var document = JsonDocument.Parse(settingsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || Property(document.RootElement, "Background") is not { ValueKind: JsonValueKind.Object } background)
                return BackgroundChoice.Off;
            return new BackgroundChoice(Flag(background, "KeepRunning"), Flag(background, "StartAtSignIn"));
        }
        catch (JsonException)
        {
            return BackgroundChoice.Off;
        }

        static bool Flag(JsonElement section, string name) => Property(section, name) is { ValueKind: JsonValueKind.True };
    }

    private static JsonElement? Property(JsonElement element, string name) =>
        element.EnumerateObject().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            .Select(p => (JsonElement?)p.Value).FirstOrDefault();

    /// <summary>
    /// A name for the launcher's mutex and events: as it always was for the usual data folder, and with the folder's
    /// own mark for any other, so a hand test with a scratch folder never reaches the owner's own app.
    /// </summary>
    public static string Scoped(string name, string dataFolder, string localAppData)
    {
        var usual = Path.GetFullPath(Path.Combine(localAppData, "FilmExpiryChecker"));
        var folder = Path.GetFullPath(dataFolder);
        if (string.Equals(folder.TrimEnd('\\', '/'), usual.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return name;
        var mark = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.TrimEnd('\\', '/').ToUpperInvariant())))[..12];
        return $"{name}.{mark}";
    }

    /// <summary>
    /// What Windows runs at sign-in: this launcher, straight into the notification area. Null (nothing registered)
    /// unless the launcher runs as the owner's own, with no arguments for the app: a hand test with a scratch folder or
    /// another address must never start at the owner's next sign-in.
    /// </summary>
    public static string? SignInCommand(string launcherExe, IReadOnlyList<string> appArguments)
    {
        ArgumentNullException.ThrowIfNull(appArguments);
        return appArguments.Count == 0 ? $"\"{launcherExe}\" {Argument}" : null;
    }
}
