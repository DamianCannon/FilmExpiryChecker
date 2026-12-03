using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Running;

namespace FilmExpiryChecker.Web.Refresh;

/// <summary>How fresh the shown results are, in numbers: when they're from, how many films, how many leaving soon.</summary>
/// <param name="LastChances">Leaving every service of mine that has them (#50).</param>
public sealed record ResultsSummary(DateTimeOffset RanAt, int Films, int LeavingSoon, int LastChances = 0);

/// <summary>One line for the status bar, with what goes beside it.</summary>
/// <param name="Progress">0–1 for a progress bar; null for no bar; <see cref="double.NaN"/> for one that just moves.</param>
public sealed record StatusLine(string Text, double? Progress = null, bool OfferRetry = false, bool PointToSettings = false);

/// <summary>Words the status bar's line. Pure, so every case can be specified.</summary>
public static class StatusText
{
    /// <param name="shown">The results on screen, if any.</param>
    /// <param name="usernameSet">Whether there's a Letterboxd username to refresh with.</param>
    /// <param name="zone">The user's time zone, for "today" and "yesterday" and the times shown.</param>
    public static StatusLine For(RefreshState state, ResultsSummary? shown, bool usernameSet, DateTimeOffset now, TimeZoneInfo zone) => state switch
    {
        RefreshState.Running running => Running(running),
        RefreshState.Failed failed => Failed(failed, shown, now, zone),
        _ when shown is not null => new StatusLine(
            $"Updated {When(shown.RanAt, now, zone)} · {Words.Count(shown.Films, "film")} · {shown.LeavingSoon} leaving soon{LastChances(shown.LastChances)}"),
        _ when !usernameSet => new StatusLine("No results yet. Set your Letterboxd username in Settings.", PointToSettings: true),
        _ => new StatusLine("No results yet. Press Refresh to check your watchlist."),
    };

    private static StatusLine Running(RefreshState.Running r) => r.Step switch
    {
        RunStep.ReadingWatchlist when r.Done == 0 => new("Reading your Letterboxd watchlist…", double.NaN),
        RunStep.ReadingWatchlist => new($"Reading your Letterboxd watchlist… page {r.Done}", double.NaN),
        RunStep.FetchingServices => new("Fetching the list of streaming services…", double.NaN),
        RunStep.CheckingFilms when r.Total is > 0 => new(
            $"Checking films {r.Done} / {r.Total}…", Math.Clamp((double)r.Done / r.Total.Value, 0, 1)),
        RunStep.CheckingFilms => new("Checking films…", double.NaN),
        RunStep.ReadingRatings when r.Total is > 0 => new(
            $"Reading Letterboxd ratings {r.Done} / {r.Total}…", Math.Clamp((double)r.Done / r.Total.Value, 0, 1)),
        RunStep.ReadingRatings => new("Reading Letterboxd ratings…", double.NaN),
        RunStep.FetchingCatalogue when r.Total is > 0 => new(
            $"Listing your services' films {r.Done} / {r.Total}…", Math.Clamp((double)r.Done / r.Total.Value, 0, 1)),
        RunStep.FetchingCatalogue => new("Listing your services' films…", double.NaN),
        RunStep.ReadingDiscoverRatings when r.Total is > 0 => new(
            $"Discover ratings: {r.Done:N0} of {r.Total.Value:N0}…", Math.Clamp((double)r.Done / r.Total.Value, 0, 1)),
        RunStep.ReadingDiscoverRatings => new("Reading Discover ratings…", double.NaN),
        _ => new("Saving…", 1),
    };

    private static StatusLine Failed(RefreshState.Failed f, ResultsSummary? shown, DateTimeOffset now, TimeZoneInfo zone)
    {
        var text = $"Last refresh failed: {f.Reason}";
        if (shown is not null) text += $" Showing results from {Day(shown.RanAt, now, zone)}.";
        // Said by whoever raised it, not guessed from the wording (#84).
        return new StatusLine(text, OfferRetry: !f.FixInSettings, PointToSettings: f.FixInSettings);
    }

    /// <summary>"today at 07:12", "yesterday at 21:40", "on 25 Nov at 19:46" (with the year if it isn't this one).</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone) => Dates.When(at, now, zone);

    private static string Day(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone) => Dates.RelativeDay(at, now, zone);

    private static string LastChances(int count) => count switch
    {
        0 => "",
        1 => " (1 last chance)",
        _ => $" ({count} last chances)",
    };
}
