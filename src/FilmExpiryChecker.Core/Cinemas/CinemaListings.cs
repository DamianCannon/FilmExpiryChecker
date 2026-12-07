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
/// Reads each cinema's next <see cref="Ahead"/> (#56), each on its own: one failing never hides the others. A cinema's
/// listings are kept in the data folder for a day; when it can't be read, the last kept listings still show, and the
/// cinema is named with the reason.
/// </summary>
public sealed class CinemaListings(IEnumerable<ICinemaListings> cinemas, DataFolder data, TimeProvider? time = null, ILogger? log = null)
{
    /// <summary>How far ahead In cinemas looks: older films are worth planning months out (#146; was 14 days).</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromDays(90);

    /// <summary>The window in words, as the pages say it: "in the next 90 days".</summary>
    public static string InTheNext => $"in the next {Ahead.Days} days";

    /// <summary>The owner's cinemas, all from Clusterflick; the Phoenix's own page if Clusterflick can't be read.</summary>
    public static IReadOnlyList<ICinemaListings> Nearby(HttpClient http) =>
        ClusterflickListings.Venues.Select(v => v.Cinema == "Phoenix"
                ? (ICinemaListings)new WithFallback(new ClusterflickListings(http, v.Cinema, v.VenueId), new PhoenixListings(http))
                : new ClusterflickListings(http, v.Cinema, v.VenueId))
            .ToList();
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _log = log ?? NullLogger.Instance;

    /// <param name="Until">How far ahead it was read to; none in a copy kept before the window grew (#146).</param>
    private sealed record Kept(DateTimeOffset ReadAt, List<Screening> Screenings, DateTimeOffset? Until = null)
    {
        /// <summary>Read today, over the whole window: a copy read over a shorter one is read again, not kept for its day.</summary>
        public bool Fresh(DateTimeOffset now) => now - ReadAt < KeptFor && Until is { } until && until - ReadAt >= Ahead;
    }

    private static string FolderOf(DataFolder data) => Path.Combine(data.CacheFolder, "cinemas");

    private string FileOf(string cinema) =>
        Path.Combine(FolderOf(data), string.Concat(cinema.Where(char.IsLetterOrDigit)).ToLowerInvariant() + ".json");

    /// <summary>
    /// Refresh: the next read goes to every cinema, not to the copies kept today. The copies stay, so a cinema that
    /// can't be reached still shows its last listings.
    /// </summary>
    public static void ReadAllNextTime(DataFolder data, ILogger? log = null)
    {
        if (!Directory.Exists(FolderOf(data))) return;
        foreach (var file in Directory.EnumerateFiles(FolderOf(data), "*.json"))
            if (JsonFile.Load<Kept?>(file, () => null, log ?? NullLogger.Instance) is { } kept)
                JsonFile.Save(file, kept with { Until = null });
    }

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
        if (kept is not null && kept.Fresh(now)) return (kept.Screenings, null);
        try
        {
            var screenings = await cinema.ReadAsync(now, now + Ahead, ct);
            Save(cinema.Cinema, new Kept(now, screenings.ToList(), now + Ahead));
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

    private Kept? Load(string cinema) => JsonFile.Load<Kept?>(FileOf(cinema), () => null, _log);

    private void Save(string cinema, Kept kept) => JsonFile.Save(FileOf(cinema), kept);
}
