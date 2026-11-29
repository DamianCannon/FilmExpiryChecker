using System.Globalization;

namespace FilmExpiryChecker.Reporting;

/// <summary>
/// Dates and times, said the same way everywhere: the pages, the CSV and the command line's report (#81). Month names
/// are invariant, so always three letters (en-GB would give "Sept").
/// </summary>
public static class Dates
{
    private static readonly CultureInfo English = CultureInfo.InvariantCulture;

    /// <summary>A leaving date, "07 Sep 2027": two-digit days, so a column of them lines up.</summary>
    public static string Day(DateTime date) => date.ToString("dd MMM yyyy", English);

    /// <summary>A date, "7 Sep 2027", where the user is.</summary>
    public static string Date(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).ToString("d MMM yyyy", English);

    /// <summary>A date and time, "7 Sep 2027, 07:12", where the user is.</summary>
    public static string DayAndTime(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("d MMM yyyy, HH:mm", English);

    /// <summary>A day in the next fortnight, "Sat 5 Dec".</summary>
    public static string ShortDay(DateOnly day) => day.ToString("ddd d MMM", English);

    /// <summary>A time of day, "19:30", as given (a screening's time is already the cinema's).</summary>
    public static string Time(DateTimeOffset at) => at.ToString("HH:mm", English);

    /// <summary>"today at 07:12", "yesterday at 21:40", "on 25 Nov at 19:46" (with the year if it isn't this one).</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var day = RelativeDay(at, now, zone);
        var time = Time(TimeZoneInfo.ConvertTime(at, zone));
        return day is "today" or "yesterday" ? $"{day} at {time}" : $"on {day} at {time}";
    }

    /// <summary>"today", "yesterday", "25 Nov", or "25 Nov 2025": each moment converted with its own offset, so a clocks change is right.</summary>
    public static string RelativeDay(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        return local.Date == today ? "today"
             : local.Date == today.AddDays(-1) ? "yesterday"
             : local.Year == today.Year ? local.ToString("d MMM", English)
             : local.ToString("d MMM yyyy", English);
    }

    /// <summary>Today's date where the user is.</summary>
    public static DateTime Today(DateTimeOffset now, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(now, zone).Date;

    /// <summary>Whole calendar days from today until <paramref name="leaving"/>: 0 is its last day.</summary>
    public static int DaysUntil(DateTime leaving, DateTimeOffset now, TimeZoneInfo zone) =>
        (leaving.Date - Today(now, zone)).Days;
}

/// <summary>Counted words, said the same way everywhere (#81): "1 film", "2 films", "1 recorded stage show".</summary>
public static class Words
{
    /// <param name="many">The plural, when it isn't <paramref name="one"/> + "s".</param>
    public static string Count(int n, string one, string? many = null) =>
        n == 1 ? $"1 {one}" : $"{n.ToString("N0", CultureInfo.InvariantCulture)} {many ?? one + "s"}";
}
