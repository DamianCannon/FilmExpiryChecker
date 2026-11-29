using System.Text.Json;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Letterboxd;

/// <summary>A film's Letterboxd average, and when it was read.</summary>
public sealed record CachedRating(double? Rating, int? Ratings, DateTimeOffset ReadAt);

/// <summary>
/// Letterboxd averages by film (slug), kept for 30 days (#52). Averages move slowly, and reading one means loading
/// the film's page, so a refresh reads only a limited number of new or old ones: the rest follow on later days.
/// </summary>
public sealed class RatingCache
{
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    private readonly string _filePath;
    private Dictionary<string, CachedRating> _store = new();

    public RatingCache(string filePath)
    {
        _filePath = filePath;
        SafeFile.DiscardLeftover(filePath);
        if (!File.Exists(filePath)) return;
        try
        {
            _store = JsonSerializer.Deserialize<Dictionary<string, CachedRating>>(File.ReadAllText(filePath)) ?? new();
        }
        catch (JsonException)
        {
            _store = new();
        }
    }

    public void Save() => SafeFile.WriteAllText(_filePath, JsonSerializer.Serialize(_store));

    /// <summary>The last average read for this film, however old (an old one is better than none).</summary>
    public CachedRating? Get(string slug) => _store.GetValueOrDefault(slug);

    /// <summary>Whether this film's average should be read again: never read, or read 30 or more days ago.</summary>
    public bool IsDue(string slug, DateTimeOffset now) =>
        !_store.TryGetValue(slug, out var cached) || now - cached.ReadAt >= KeptFor;

    public void Set(string slug, double? rating, int? ratings, DateTimeOffset readAt) =>
        _store[slug] = new CachedRating(rating, ratings, readAt);
}
