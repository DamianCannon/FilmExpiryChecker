namespace FilmExpiryChecker.JustWatch;

// ── Request ──────────────────────────────────────────────────────────────────

public class GraphQlRequest
{
    public string Query { get; set; } = string.Empty;
    public object? Variables { get; set; }
}

// ── Provider list response ────────────────────────────────────────────────────

public class ProvidersResponse
{
    public ProvidersData? Data { get; set; }
}

public class ProvidersData
{
    public List<Package> Packages { get; set; } = new();
}

public class Package
{
    public string Id { get; set; } = string.Empty;
    public int PackageId { get; set; }
    public string ClearName { get; set; } = string.Empty;
    public string TechnicalName { get; set; } = string.Empty;
    public string Icon { get; set; } = string.Empty;

    /// <summary>JustWatch's short code for the service ("nfx"), which its title lists filter by (#109).</summary>
    public string ShortName { get; set; } = string.Empty;

    /// <summary>JustWatch's name for the service in its addresses, e.g. "curzon-home-cinema".</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>The service's own page for joining, a trial's if there is one; empty if JustWatch gives none.</summary>
    public string SiteUrl { get; set; } = string.Empty;
}

/// <summary>Each service's address and its plans (one request for them all), read after the list.</summary>
public class PackageSitesResponse
{
    public PackageSitesData? Data { get; set; }
}

public class PackageSitesData
{
    public List<PackageSite> Packages { get; set; } = new();
}

public class PackageSite
{
    public int PackageId { get; set; }
    public string Slug { get; set; } = string.Empty;
    public List<PlanOffer>? PlanOffers { get; set; }

    /// <summary>The page a trial starts from if a plan is a trial, else the first plan's page; empty if none.</summary>
    public string SiteUrl =>
        (PlanOffers ?? []).Where(p => !string.IsNullOrWhiteSpace(p.StandardWebUrl))
            .OrderByDescending(p => p.Title.Contains("trial", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.StandardWebUrl!)
            .FirstOrDefault() ?? string.Empty;
}

public class PlanOffer
{
    public string Title { get; set; } = string.Empty;
    public string? StandardWebUrl { get; set; }
}

// ── Film lookup response ──────────────────────────────────────────────────────

public class FilmSearchResponse
{
    public FilmSearchData? Data { get; set; }

    /// <summary>GraphQL errors: JustWatch answers 200 with these (and no data) when a query no longer fits its API.</summary>
    public List<System.Text.Json.JsonElement>? Errors { get; set; }
}

public class FilmSearchData
{
    public NodeList? PopularTitles { get; set; }
}

public class NodeList
{
    public List<TitleNode> Edges { get; set; } = new();
}

public class TitleNode
{
    public TitleDetail? Node { get; set; }
}

public class TitleDetail
{
    public string Id { get; set; } = string.Empty;
    public string ObjectType { get; set; } = string.Empty;
    public Content? Content { get; set; }
    public List<Offer> Offers { get; set; } = new();
}

public class Content
{
    public Scoring? Scoring { get; set; }
    public string Title { get; set; } = string.Empty;
    public int? OriginalReleaseYear { get; set; }
    public ExternalIds? ExternalIds { get; set; }
}

/// <summary>Ratings JustWatch gives with a title (#52). Votes come as a number that may have a fraction.</summary>
public class Scoring
{
    public double? ImdbScore { get; set; }
    public double? ImdbVotes { get; set; }
}

public class ExternalIds
{
    public string? ImdbId { get; set; }
    public int? TmdbId { get; set; }
}

public class Offer
{
    public string MonetizationType { get; set; } = string.Empty;
    public OfferPackage? Package { get; set; }
    public string? AvailableTo { get; set; }
    /// <summary>The film's page on the service (asked for only by the catalogue, #124).</summary>
    public string? StandardWebUrl { get; set; }

    public int PackageId => Package?.PackageId ?? 0;
    /// <summary>
    /// The day it leaves, as a calendar date (midnight, <see cref="DateTimeKind.Utc"/> so nothing shifts it).
    /// JustWatch gives a date only ("2027-08-30"): read as the machine's local time, it showed a day early in
    /// summer (#46).
    /// </summary>
    public DateTime? ExpiryDate =>
        DateTime.TryParse(AvailableTo, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d)
            ? DateTime.SpecifyKind(d.Date, DateTimeKind.Utc)
            : null;
}

public class OfferPackage
{
    public string Id { get; set; } = string.Empty;
    public int PackageId { get; set; }
}

// ── Catalogue response (#109) ─────────────────────────────────────────────────

public class CatalogueResponse
{
    public CatalogueData? Data { get; set; }
    public List<System.Text.Json.JsonElement>? Errors { get; set; }
}

public class CatalogueData
{
    public CataloguePage? PopularTitles { get; set; }
}

public class CataloguePage
{
    public int TotalCount { get; set; }
    public PageInfo? PageInfo { get; set; }
    public List<CatalogueEdge> Edges { get; set; } = new();
}

public class PageInfo
{
    public bool HasNextPage { get; set; }
    public string? EndCursor { get; set; }
}

public class CatalogueEdge
{
    public CatalogueNode? Node { get; set; }
}

public class CatalogueNode
{
    public string Id { get; set; } = string.Empty;
    public CatalogueContent? Content { get; set; }

    /// <summary>Every offer for the film, on any service (#112): only the owner's are kept, for their leaving dates.</summary>
    public List<Offer>? Offers { get; set; }
}

public class CatalogueContent
{
    public string Title { get; set; } = string.Empty;
    public int? OriginalReleaseYear { get; set; }
    public int? Runtime { get; set; }
    public string? ShortDescription { get; set; }
    public string? PosterUrl { get; set; }
    public string? FullPath { get; set; }
    public List<CatalogueGenre>? Genres { get; set; }
    public CatalogueIds? ExternalIds { get; set; }
    public Scoring? Scoring { get; set; }
}

public class CatalogueGenre
{
    public string ShortName { get; set; } = string.Empty;
}

/// <summary>As <see cref="ExternalIds"/>, but JustWatch sends the TMDb ID as a string.</summary>
public class CatalogueIds
{
    public string? ImdbId { get; set; }
    public string? TmdbId { get; set; }
}

// ── Cached entry ──────────────────────────────────────────────────────────────

public class CachedFilmData
{
    public DateTime CachedAt { get; set; }

    /// <summary>Written since JustWatch was asked for ratings (#52). An entry from before is looked up again once,
    /// so every film gets its IMDb rating (and #48's matching) at the next refresh, not over a week.</summary>
    public bool Scored { get; set; }

    /// <summary>Null means JustWatch returned no match for this film.</summary>
    public List<Offer>? Offers { get; set; }

    /// <summary>Which JustWatch title the film was matched to, so a wrong match can be seen (#48).</summary>
    public TitleMatch? Match { get; set; }
}

/// <summary>The JustWatch title a watchlist film was matched to.</summary>
/// <param name="ImdbId">The title's IMDb ID, for a link (#52).</param>
/// <param name="ImdbScore">Its IMDb rating out of 10, and how many votes, if JustWatch has them.</param>
public sealed record TitleMatch(string JustWatchId, string Title, int? Year,
    string? ImdbId = null, double? ImdbScore = null, int? ImdbVotes = null);

/// <summary>A film looked up on JustWatch: its offers (null if no match) and what it was matched to.</summary>
public sealed record FilmLookup(List<Offer>? Offers, TitleMatch? Match);