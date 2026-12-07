using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;

namespace FilmExpiryChecker.Cinemas;

/// <summary>A time the family calendar is busy.</summary>
public sealed record BusyTime(DateTimeOffset Start, DateTimeOffset End, string What);

/// <summary>
/// The busy times in a calendar's iCal file (#60), with recurring events expanded. A timed event is busy unless it's
/// marked free; an all-day event is busy only if it's marked busy (Google marks all-day events free unless told).
/// </summary>
public static class BusyTimes
{
    public static IReadOnlyList<BusyTime> Read(string ics, DateTimeOffset from, DateTimeOffset until)
    {
        var calendar = Calendar.Load(ics) ?? throw new FormatException("That isn't a calendar.");
        var busy = new List<BusyTime>();
        foreach (var occurrence in calendar.GetOccurrences<CalendarEvent>(new CalDateTime(from.UtcDateTime, "UTC"))
                     .TakeWhile(o => o.Period.StartTime.AsUtc < until.UtcDateTime))
        {
            var e = (CalendarEvent)occurrence.Source;
            var allDay = !occurrence.Period.StartTime.HasTime;
            var free = string.Equals(e.Transparency, "TRANSPARENT", StringComparison.OrdinalIgnoreCase);
            var markedBusy = string.Equals(e.Transparency, "OPAQUE", StringComparison.OrdinalIgnoreCase);
            if (allDay ? !markedBusy : free) continue;

            DateTimeOffset At(CalDateTime t) => allDay
                ? LondonTime.At(DateOnly.FromDateTime(t.Value), TimeOnly.MinValue)
                : new DateTimeOffset(t.AsUtc, TimeSpan.Zero);
            var start = At(occurrence.Period.StartTime);
            var end = occurrence.Period.EffectiveEndTime is { } stop ? At(stop) : start.AddHours(allDay ? 24 : 1);
            if (end <= from) continue;
            busy.Add(new BusyTime(start, end, string.IsNullOrWhiteSpace(e.Summary) ? "Busy" : e.Summary.Trim()));
        }
        return busy.OrderBy(b => b.Start).ToList();
    }

    /// <summary>
    /// The calendar event that is this showing, if it's already in the calendar (#147): one starting at the same
    /// minute whose name shares a word with the film's title ("Dr Zhivago Film" at 12:30 is the 12:30 Doctor Zhivago).
    /// The calendar is shared, so anything else in it, overlapping or not, is someone else's plan and hides nothing.
    /// </summary>
    /// <param name="titles">The film's names: the cinema's title, and Letterboxd's if known.</param>
    public static BusyTime? BookingOf(Screening showing, IEnumerable<BusyTime> busy, params string?[] titles) =>
        busy.FirstOrDefault(b => b.Start == showing.Start && titles.Any(t => t is { Length: > 0 } && Names(t, b.What)));

    /// <summary>Words too common to say an event is this film on their own.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "from", "film", "films", "movie", "movies", "cinema", "screening", "showing",
        "watch", "see", "trip", "night", "day", "part", "new", "old", "classics", "anniversary",
    };

    private static string[] Words(string text) =>
        System.Text.RegularExpressions.Regex.Split(Titles.ForSearch(text), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToArray();

    /// <summary>Whether an event's name names the film: a telling word (three letters or more, not common) of the
    /// title is one of its words; a title with none ("Up", "It") must appear whole.</summary>
    private static bool Names(string title, string what)
    {
        var said = Words(what);
        var telling = Words(title).Where(w => w.Length >= 3 && !Common.Contains(w)).ToArray();
        return telling.Length > 0
            ? telling.Any(said.Contains)
            : $" {string.Join(' ', said)} ".Contains($" {string.Join(' ', Words(title))} ", StringComparison.Ordinal);
    }
}
