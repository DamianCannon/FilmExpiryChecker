namespace FilmExpiryChecker.Cinemas;

/// <summary>One showing of a film at a cinema (#56). Times are local to the cinema, with the offset of that day.</summary>
/// <param name="Kind">What the cinema calls it: "Film", "Phoenix Classics", "Documentaries"…</param>
/// <param name="Notes">Anything to know: "Subtitled", "Q&amp;A", "Sold out"…</param>
/// <param name="TmdbId">The film's TMDB ID and first release date, when the source knows them (#58).</param>
public sealed record Screening(
    string Cinema,
    string Title,
    int? Year,
    DateTimeOffset Start,
    string? BookingUrl,
    string Kind = "Film",
    IReadOnlyList<string>? Notes = null,
    int? RunningMinutes = null,
    string? Director = null,
    int? TmdbId = null,
    DateOnly? Released = null)
{
    public IReadOnlyList<string> NotesOrNone => Notes ?? [];
}

/// <summary>One cinema's listings, read on their own so each can be tested from its fixture and fail on its own.</summary>
public interface ICinemaListings
{
    /// <summary>The cinema's name, as shown and as named when it can't be read.</summary>
    string Cinema { get; }

    /// <summary>Its screenings starting from <paramref name="from"/> up to, not including, <paramref name="until"/>.
    /// Throws when the listings can't be read.</summary>
    Task<IReadOnlyList<Screening>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default);
}

/// <summary>London time, for cinemas that give a local date and time without an offset.</summary>
public static class LondonTime
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "GMT Standard Time" : "Europe/London");

    /// <summary>A London wall-clock time with the right offset for that day: +00:00 in winter, +01:00 in summer.</summary>
    public static DateTimeOffset At(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        // A time in the hour skipped when the clocks go forward doesn't exist: read it as an hour later.
        if (Zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }
}
