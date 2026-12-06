namespace FilmExpiryChecker.Config;

/// <summary>The user's settings, kept in the data folder's settings.json.</summary>
public class AppSettings
{
    public LetterboxdSettings Letterboxd { get; set; } = new();
    public JustWatchSettings JustWatch { get; set; } = new();
    public CacheSettings Cache { get; set; } = new();
    public OutputSettings Output { get; set; } = new();
    public CinemaSettings Cinemas { get; set; } = new();
    public DisplaySettings Display { get; set; } = new();
    public DiscoverSettings Discover { get; set; } = new();
    public BackgroundSettings Background { get; set; } = new();
    public PhoneSettings Phone { get; set; } = new();
}

/// <summary>
/// Discover on a phone on the home Wi-Fi (#113). Read as the app starts: a change takes effect the next time it starts.
/// </summary>
public class PhoneSettings
{
    /// <summary>The app also listens on the home network, on <see cref="Port"/>, for the phone pages only.</summary>
    public bool Enabled { get; set; }

    /// <summary>The home-network port; the Windows firewall rule allows 5081 on private networks.</summary>
    public int Port { get; set; } = 5081;
}

/// <summary>
/// Whether the app keeps running with its window closed (#114). Read by the desktop launcher, from settings.json, when
/// the window closes and as it starts: the names are part of that contract.
/// </summary>
public class BackgroundSettings
{
    /// <summary>Closing the window leaves the app running, with an icon in the notification area.</summary>
    public bool KeepRunning { get; set; }

    /// <summary>The app starts when the owner signs in to Windows, in the notification area with no window.</summary>
    public bool StartAtSignIn { get; set; }
}

/// <summary>What Discover suggests from (#109).</summary>
public class DiscoverSettings
{
    /// <summary>Only films with at least this many IMDb votes are fetched: fewer, and the score means little.</summary>
    public int MinImdbVotes { get; set; } = 5000;

    /// <summary>How many Letterboxd film pages one batch reads for Discover's ratings and trailers (#110): a batch runs
    /// after each refresh and each hour, so a few a time keeps the app polite to Letterboxd.</summary>
    public int RatingsPerBatch { get; set; } = 25;
}

public class LetterboxdSettings
{
    public string Username { get; set; } = string.Empty;
}

public class JustWatchSettings
{
    public string Region { get; set; } = "GB";
    public List<string> MyServices { get; set; } = new();
    public int ExpiringSoonDays { get; set; } = 60;
}

public class CacheSettings
{
    public int ExpiryDays { get; set; } = 7;
}

/// <summary>Which report files the command line writes (into the data folder's reports folder).</summary>
public class OutputSettings
{
    public bool Html { get; set; } = true;
    public bool Csv { get; set; } = true;
}

/// <summary>
/// How the pages were last left, so they open the same way (#88): kept as names, so a value from an older or newer
/// version that isn't known falls back to the usual order.
/// </summary>
public class DisplaySettings
{
    /// <summary>The order within each group on Results: Usual, Imdb or Letterboxd.</summary>
    public string ResultsOrder { get; set; } = "Usual";

    /// <summary>
    /// The order of the films on In cinemas: Soonest (the usual, as on Results) or Rating. Named afresh when Soonest
    /// became the usual order, so the earlier default that every settings file saved ("Rating") isn't taken as a choice.
    /// </summary>
    public string InCinemasOrder { get; set; } = "Soonest";

    /// <summary>The Results groups folded away, by name (#90); null until one is opened or folded, for the usual ones.</summary>
    public List<string>? FoldedGroups { get; set; }

    /// <summary>Discover's filters, as last left (#112): a service's package ID, the longest running time in minutes,
    /// and the lowest score out of 10. Null for any.</summary>
    public int? DiscoverService { get; set; }

    public int? DiscoverMaxMinutes { get; set; }

    public double? DiscoverMinScore { get; set; }

    /// <summary>Discover shows only the pinned films (#122).</summary>
    public bool DiscoverPinnedOnly { get; set; }

    /// <summary>Discover shows only the films leaving one of your services within the "leaving soon" days (#144).</summary>
    public bool DiscoverLeavingOnly { get; set; }

    /// <summary>Discover's SP and LP toggles (#123), stored as "hidden" so both start lit. Never both true.</summary>
    public bool DiscoverHideShorts { get; set; }

    public bool DiscoverHideFeatures { get; set; }

    /// <summary>The named value, or <paramref name="usual"/> if it isn't one.</summary>
    public static T Parse<T>(string name, T usual) where T : struct, Enum =>
        Enum.TryParse<T>(name, ignoreCase: true, out var value) && Enum.IsDefined(value) ? value : usual;
}

/// <summary>What In cinemas suggests (#58).</summary>
public class CinemaSettings
{
    /// <summary>A film released fewer than this many months before it's shown is a current release, and left out.</summary>
    public int CurrentReleaseMonths { get; set; } = 12;

    /// <summary>The earliest start that suits on a weekday, and at a weekend, as "HH:mm" (#59): "00:00" is any time.</summary>
    public string WeekdaysFrom { get; set; } = "19:00";

    public string WeekendsFrom { get; set; } = "00:00";

    /// <summary>The family calendar's secret iCal address (#60). A secret: kept only here, never logged or shown.</summary>
    public string CalendarAddress { get; set; } = string.Empty;

    /// <summary>Time to get to and from the cinema, either side of a showing, that must be free too.</summary>
    public int TravelMinutes { get; set; } = 30;

    /// <summary>What to do with a showing that clashes with the calendar.</summary>
    public ClashDisplay Clashes { get; set; } = ClashDisplay.Hide;
}

public enum ClashDisplay
{
    /// <summary>Leave it out.</summary>
    Hide,

    /// <summary>Show it greyed, with what it clashes with.</summary>
    Grey,
}