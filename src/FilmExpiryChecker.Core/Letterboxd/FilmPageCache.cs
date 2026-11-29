using FilmExpiryChecker.Storage;
using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Letterboxd;

/// <summary>A film's Letterboxd average, and when it was read.</summary>
public sealed record CachedRating(double? Rating, int? Ratings, DateTimeOffset ReadAt);

/// <summary>What one Letterboxd film page said: its IMDb ID (null: the page has none) and its average, and when.</summary>
public sealed record FilmPageEntry(string? ImdbId, double? Rating = null, int? Ratings = null, DateTimeOffset? ReadAt = null)
{
    /// <summary>False for an entry carried over from the old IMDb-ID-only cache: its average was never read.</summary>
    public bool HasRating => ReadAt is not null;
}

/// <summary>
/// What each Letterboxd film page said, by slug (#83): the IMDb ID, for matching films whose titles differ on
/// JustWatch, and the average (#52), kept 30 days. One cache, where there were two filled from the same page, and
/// saved only when it has changed, not after every page. On first use it takes in the two old files.
/// </summary>
public sealed class FilmPageCache
{
    public static readonly TimeSpan RatingKeptFor = TimeSpan.FromDays(30);

    private readonly string _path;
    private readonly ILogger? _log;
    private readonly Dictionary<string, FilmPageEntry> _store;
    private bool _changed;

    public FilmPageCache(DataFolder data, ILogger? log = null)
    {
        _path = data.FilmPageCacheFile;
        _log = log;
        _store = File.Exists(_path) || File.Exists(SafeFile.PartPath(_path))
            ? JsonFile.Load(_path, () => new Dictionary<string, FilmPageEntry>(), log)
            : CarriedOver(data, log);
    }

    /// <summary>The old slug → IMDb ID and slug → average caches, merged (#83): nothing read before is lost.</summary>
    private Dictionary<string, FilmPageEntry> CarriedOver(DataFolder data, ILogger? log)
    {
        var imdbIds = JsonFile.Load(data.ImdbCacheFile, () => new Dictionary<string, string?>(), log);
        var ratings = JsonFile.Load(data.RatingCacheFile, () => new Dictionary<string, CachedRating>(), log);
        var merged = imdbIds.ToDictionary(kv => kv.Key, kv => new FilmPageEntry(kv.Value));
        foreach (var (slug, rating) in ratings)
            if (merged.TryGetValue(slug, out var known))
                merged[slug] = known with { Rating = rating.Rating, Ratings = rating.Ratings, ReadAt = rating.ReadAt };
        // An average with no IMDb ID kept beside it can't say the page had none: it's left for the page to be read again.
        _changed = merged.Count > 0;
        return merged;
    }

    public int Count => _store.Count;

    /// <summary>Whether this film's page has been read, and if so its IMDb ID (null if it has none).</summary>
    public bool TryGetImdbId(string slug, out string? imdbId)
    {
        var known = _store.TryGetValue(slug, out var entry);
        imdbId = entry?.ImdbId;
        return known;
    }

    /// <summary>The last average read for this film, however old (an old one is better than none).</summary>
    public CachedRating? Rating(string slug) =>
        _store.TryGetValue(slug, out var e) && e.ReadAt is { } at ? new CachedRating(e.Rating, e.Ratings, at) : null;

    /// <summary>Whether this film's average should be read again: never read, or read 30 or more days ago.</summary>
    public bool IsRatingDue(string slug, DateTimeOffset now) => Rating(slug) is not { } r || now - r.ReadAt >= RatingKeptFor;

    /// <summary>A film page that loaded: its IMDb ID and average, read <paramref name="now"/>.</summary>
    public void Set(string slug, string? imdbId, double? rating, int? ratings, DateTimeOffset now)
    {
        _store[slug] = new FilmPageEntry(imdbId, rating, ratings, now);
        _changed = true;
    }

    /// <summary>Saves, if anything has changed since it was loaded or last saved.</summary>
    public void SaveIfChanged()
    {
        if (!_changed) return;
        JsonFile.Save(_path, _store);
        _changed = false;
        _log?.LogDebug("Saved {Count} Letterboxd film pages.", _store.Count);
    }
}
