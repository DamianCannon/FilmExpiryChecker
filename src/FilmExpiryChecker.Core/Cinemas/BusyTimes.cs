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

    /// <summary>What a showing clashes with, if anything: from travel time before it starts until travel time after
    /// it ends (two hours if its length isn't known).</summary>
    public static BusyTime? ClashOf(Screening showing, IEnumerable<BusyTime> busy, int travelMinutes)
    {
        var travel = TimeSpan.FromMinutes(travelMinutes);
        var leave = showing.Start - travel;
        var back = showing.Start + TimeSpan.FromMinutes(showing.RunningMinutes ?? 120) + travel;
        return busy.FirstOrDefault(b => b.Start < back && b.End > leave);
    }
}
