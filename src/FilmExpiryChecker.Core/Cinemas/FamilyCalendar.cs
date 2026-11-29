using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Cinemas;

/// <summary>The family calendar's busy times, or why it couldn't be read (a short reason, such as "it answered 404").</summary>
public sealed record CalendarRead(IReadOnlyList<BusyTime> Busy, string? Problem);

/// <summary>
/// Reads the family calendar through its secret iCal address (#60), for In cinemas and for checking it when it's
/// saved in Settings (#79). The address is a secret: it's never logged and never put in a message.
/// </summary>
public sealed class FamilyCalendar(HttpClient http, TimeProvider? time = null, ILogger? log = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The busy times over the days In cinemas looks at.</summary>
    public async Task<CalendarRead> ReadAsync(string address, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        try
        {
            using var response = await http.GetAsync(address.Trim(), ct);
            if (!response.IsSuccessStatusCode)
            {
                log?.LogWarning("The calendar answered {Status}.", (int)response.StatusCode);
                return new([], $"it answered {(int)response.StatusCode}");
            }
            return new(BusyTimes.Read(await response.Content.ReadAsStringAsync(ct), now, now + CinemaListings.Ahead), null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The exception's own message could carry the address: only its kind is logged.
            log?.LogWarning("The calendar couldn't be read: {Kind}.", ex.GetType().Name);
            return new([], ex is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException
                ? "it couldn't be reached"
                : "what it gave isn't a calendar");
        }
    }
}
