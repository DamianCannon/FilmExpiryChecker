using System.Globalization;
using FilmExpiryChecker.Reporting;

namespace FilmExpiryChecker.Cinemas;

/// <summary>
/// A link that opens Google Calendar's new-event page filled in with a showing (#89): the film, the cinema's name and
/// address, start to end, and in the details when to leave and where to book. Nothing is sent anywhere until the owner
/// saves the event there, and the app needs no Google sign-in.
/// </summary>
public static class CalendarLink
{
    /// <summary>When a film's running time isn't known, this much is allowed (and the event says so).</summary>
    public const int UnknownRunningMinutes = 120;

    public static string For(Screening showing, string title, int travelMinutes)
    {
        var minutes = showing.RunningMinutes ?? UnknownRunningMinutes;
        var start = showing.Start.ToUniversalTime();
        var end = start.AddMinutes(minutes);
        var details = string.Join("\n", new[]
        {
            $"Leave by {Dates.Time(showing.Start.AddMinutes(-travelMinutes))} ({travelMinutes} minutes to get there).",
            showing.RunningMinutes is null ? $"Running time not known: {UnknownRunningMinutes / 60} hours allowed." : null,
            showing.BookingUrl is { } book ? $"Book: {book}" : null,
        }.Where(line => line is not null));

        return "https://calendar.google.com/calendar/render?action=TEMPLATE"
            + "&text=" + Uri.EscapeDataString(title)
            + "&dates=" + Utc(start) + "/" + Utc(end)
            + "&location=" + Uri.EscapeDataString(ClusterflickListings.PlaceOf(showing.Cinema))
            + "&details=" + Uri.EscapeDataString(details);
    }

    /// <summary>"20261205T200000Z", as Google wants it.</summary>
    private static string Utc(DateTimeOffset at) => at.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
}
