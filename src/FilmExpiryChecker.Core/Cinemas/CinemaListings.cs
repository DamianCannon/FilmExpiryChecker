using System.Text.Json;
using FilmExpiryChecker.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Cinemas;

/// <summary>A cinema whose listings couldn't be read, and why (shown by name; the others still show).</summary>
public sealed record CinemaProblem(string Cinema, string Reason);

/// <summary>Every cinema's screenings over the coming days, and any cinema that couldn't be read.</summary>
public sealed record CinemaWeek(IReadOnlyList<Screening> Screenings, IReadOnlyList<CinemaProblem> Problems);

/// <summary>
/// Reads each cinema's next 14 days (#56), each on its own: one failing never hides the others. A cinema's listings
/// are kept in the data folder for a day; when it can't be read, the last kept listings still show, and the
/// cinema is named with the reason.
/// </summary>
public sealed class CinemaListings(IEnumerable<ICinemaListings> cinemas, DataFolder data, TimeProvider? time = null, ILogger? log = null)
{
    public static readonly TimeSpan Ahead = TimeSpan.FromDays(14);

    /// <summary>The owner's five cinemas, all from Clusterflick; the Phoenix's own page if Clusterflick can't be read.</summary>
    public static IReadOnlyList<ICinemaListings> Nearby(HttpClient http) =>
        ClusterflickListings.Venues.Select(v => v.Cinema == "Phoenix"
                ? (ICinemaListings)new WithFallback(new ClusterflickListings(http, v.Cinema, v.VenueId), new PhoenixListings(http))
                : new ClusterflickListings(http, v.Cinema, v.VenueId))
            .ToList();
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _log = log ?? NullLogger.Instance;

    private sealed record Kept(DateTimeOffset ReadAt, List<Screening> Screenings);

    private string FileOf(string cinema) =>
        Path.Combine(data.CacheFolder, "cinemas", string.Concat(cinema.Where(char.IsLetterOrDigit)).ToLowerInvariant() + ".json");

    public async Task<CinemaWeek> ReadAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var results = await Task.WhenAll(cinemas.Select(c => ReadOneAsync(c, now, ct)));
        return new CinemaWeek(
            results.SelectMany(r => r.Screenings).Where(s => s.Start >= now && s.Start < now + Ahead).OrderBy(s => s.Start).ToList(),
            results.Where(r => r.Problem is not null).Select(r => r.Problem!).ToList());
    }

    private async Task<(IReadOnlyList<Screening> Screenings, CinemaProblem? Problem)> ReadOneAsync(ICinemaListings cinema, DateTimeOffset now, CancellationToken ct)
    {
        var kept = Load(cinema.Cinema);
        if (kept is not null && now - kept.ReadAt < KeptFor) return (kept.Screenings, null);
        try
        {
            var screenings = await cinema.ReadAsync(now, now + Ahead, ct);
            Save(cinema.Cinema, new Kept(now, screenings.ToList()));
            return (screenings, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Couldn't read {Cinema}'s listings.", cinema.Cinema);
            var reason = ex is HttpRequestException or TaskCanceledException
                ? "its website couldn't be reached"
                : "its website has changed, so its listings couldn't be read";
            return kept is null
                ? ([], new CinemaProblem(cinema.Cinema, $"{cinema.Cinema}: {reason}."))
                : (kept.Screenings, new CinemaProblem(cinema.Cinema,
                    $"{cinema.Cinema}: {reason}; showing its listings as read on {TimeZoneInfo.ConvertTime(kept.ReadAt, _time.LocalTimeZone).ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)}."));
        }
    }

    private Kept? Load(string cinema)
    {
        var path = FileOf(cinema);
        SafeFile.DiscardLeftover(path);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<Kept>(File.ReadAllText(path)); }
        catch (JsonException) { return null; }
    }

    private void Save(string cinema, Kept kept)
    {
        var path = FileOf(cinema);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SafeFile.WriteAllText(path, JsonSerializer.Serialize(kept));
    }
}
