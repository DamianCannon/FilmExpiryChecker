using System.Globalization;
using System.Text.RegularExpressions;

namespace FilmExpiryChecker.Letterboxd;

/// <summary>
/// What a Letterboxd film page says about the film (#52). <paramref name="Answered"/> is false when the page couldn't
/// be loaded, so a passing fault isn't remembered as "no IMDb ID" or "no rating".
/// </summary>
/// <param name="Rating">The average rating out of 5; null when Letterboxd shows none (too few ratings).</param>
/// <param name="Ratings">How many ratings the average is from.</param>
/// <param name="Name">The film's name and slug as Letterboxd has them (#58): the name is what the export of films seen uses.</param>
/// <param name="TmdbId">The film's TMDb ID, from the page's "More at TMDB" link (#110).</param>
/// <param name="TrailerId">The YouTube ID of the trailer the page plays, if it has one (#110).</param>
public sealed record FilmPage(bool Answered, string? ImdbId, double? Rating, int? Ratings, string? Name = null, string? Slug = null,
    string? TmdbId = null, string? TrailerId = null)
{
    /// <summary>Letterboxd answered that there's no such page (404): an answer, unlike a page that failed to load.</summary>
    public bool NotFound { get; init; }

    public static FilmPage Read(string html)
    {
        var imdb = Regex.Match(html, @"imdb\.com/title/(tt\d+)");
        var tmdb = Regex.Match(html, @"themoviedb\.org/movie/(\d+)");
        // The trailer plays from YouTube's no-cookie address; Letterboxd's own YouTube channel link isn't one.
        var trailer = Regex.Match(html, @"youtube(?:-nocookie)?\.com/embed/([A-Za-z0-9_-]{6,})");
        // Only the JSON-LD's aggregate rating: elsewhere the page has members' own ratings.
        var data = Regex.Match(html, @"<script type=""application/ld\+json"">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;
        var rating = Regex.Match(data, @"""ratingValue""\s*:\s*([\d.]+)");
        var count = Regex.Match(data, @"""ratingCount""\s*:\s*(\d+)");
        var (name, slug) = NameAndSlug(data);
        return new FilmPage(
            true,
            imdb.Success ? imdb.Groups[1].Value : null,
            rating.Success ? double.Parse(rating.Groups[1].Value, CultureInfo.InvariantCulture) : null,
            count.Success ? int.Parse(count.Groups[1].Value, CultureInfo.InvariantCulture) : null,
            name, slug,
            tmdb.Success ? tmdb.Groups[1].Value : null,
            trailer.Success ? trailer.Groups[1].Value : null);
    }

    /// <summary>The film's own name and page from the JSON-LD (inside a CDATA comment); its director has a name too.</summary>
    private static (string? Name, string? Slug) NameAndSlug(string data)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(Regex.Replace(data, @"/\*.*?\*/", "", RegexOptions.Singleline));
            var root = json.RootElement;
            var name = root.TryGetProperty("name", out var n) ? System.Net.WebUtility.HtmlDecode(n.GetString()) : null;
            var url = root.TryGetProperty("url", out var u) ? u.GetString() : null;
            var slug = url is null ? null : Regex.Match(url, @"/film/([^/]+)/").Groups[1].Value is { Length: > 0 } s ? s : null;
            return (name, slug);
        }
        catch (System.Text.Json.JsonException)
        {
            return (null, null);
        }
    }
}
