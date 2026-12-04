using System.Text.Json;
using FilmExpiryChecker.Storage;
using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Discover;

/// <summary>
/// Every film on the owner's services with enough IMDb votes, as JustWatch listed them (#109): what Discover suggests
/// from. Fetched at most once a day, and again at once if the services, country or vote threshold change.
/// </summary>
public sealed class Catalogue
{
    /// <summary>What this version of the app fetches. 2: with each film's leaving dates (#112); 3: and its page on
    /// each service (#124).</summary>
    public const int CurrentFormat = 3;

    /// <summary>The format it was fetched in. A file saved before there was a format reads as 0, so it's fetched again.</summary>
    public int Format { get; set; }

    public DateTimeOffset FetchedAt { get; set; }
    public string Region { get; set; } = string.Empty;

    /// <summary>The services it was fetched for, as package IDs.</summary>
    public List<string> Services { get; set; } = new();

    public int MinImdbVotes { get; set; }
    public List<CatalogueFilm> Films { get; set; } = new();

    /// <summary>Films found on each service, by the service's name, for the log and the manual check.</summary>
    public Dictionary<string, int> PerService { get; set; } = new();

    /// <summary>
    /// Whether this catalogue still answers for these settings: fetched on the same local day, for the same country,
    /// services and threshold.
    /// </summary>
    public bool IsCurrent(string region, IEnumerable<string> services, int minImdbVotes, TimeProvider time)
    {
        var zone = time.LocalTimeZone;
        return Films.Count > 0
            && Format == CurrentFormat
            && string.Equals(Region, region, StringComparison.OrdinalIgnoreCase)
            && MinImdbVotes == minImdbVotes
            && Services.Order().SequenceEqual(services.Order())
            && TimeZoneInfo.ConvertTime(FetchedAt, zone).Date == TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).Date;
    }
}

/// <summary>One film in the catalogue.</summary>
public sealed class CatalogueFilm
{
    /// <summary>JustWatch's ID, e.g. "tm162277".</summary>
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; }
    public string? ImdbId { get; set; }
    public double? ImdbScore { get; set; }
    public int? ImdbVotes { get; set; }
    public string? TmdbId { get; set; }

    /// <summary>Running time in minutes.</summary>
    public int? Runtime { get; set; }

    public string? Synopsis { get; set; }

    /// <summary>JustWatch's genre codes ("drm", "hrr"), in JustWatch's order, which is alphabetical by code.</summary>
    public List<string> Genres { get; set; } = new();

    /// <summary>JustWatch's poster path, with <c>{profile}</c> and <c>{format}</c> to fill in.</summary>
    public string? Poster { get; set; }

    /// <summary>The film's page on JustWatch, e.g. "/uk/movie/united".</summary>
    public string? Path { get; set; }

    /// <summary>Which of the owner's services have it, as package IDs.</summary>
    public List<int> Services { get; set; } = new();

    /// <summary>
    /// When it leaves each of the owner's services that JustWatch gives a date for (#112), by package ID: the day
    /// itself, as <see cref="JustWatch.Offer.ExpiryDate"/> reads it.
    /// </summary>
    public Dictionary<int, DateTime> Leaving { get; set; } = new();

    /// <summary>The film's page on each of the owner's services that JustWatch gives one for (#124), by package ID.</summary>
    public Dictionary<int, string> Links { get; set; } = new();
}

/// <summary>Keeps the catalogue in the data folder.</summary>
public sealed class CatalogueStore(DataFolder data, ILogger? log = null)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public Catalogue Load() => JsonFile.Load(data.CatalogueFile, () => new Catalogue(), log, Json);

    public void Save(Catalogue catalogue) => JsonFile.Save(data.CatalogueFile, catalogue, Json);
}
