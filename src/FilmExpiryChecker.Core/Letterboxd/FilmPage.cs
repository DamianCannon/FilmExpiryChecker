using System.Globalization;
using System.Text.RegularExpressions;

namespace FilmExpiryChecker.Letterboxd;

/// <summary>
/// What a Letterboxd film page says about the film (#52). <paramref name="Answered"/> is false when the page couldn't
/// be loaded, so a passing fault isn't remembered as "no IMDb ID" or "no rating".
/// </summary>
/// <param name="Rating">The average rating out of 5; null when Letterboxd shows none (too few ratings).</param>
/// <param name="Ratings">How many ratings the average is from.</param>
public sealed record FilmPage(bool Answered, string? ImdbId, double? Rating, int? Ratings)
{
    public static FilmPage Read(string html)
    {
        var imdb = Regex.Match(html, @"imdb\.com/title/(tt\d+)");
        // Only the JSON-LD's aggregate rating: elsewhere the page has members' own ratings.
        var data = Regex.Match(html, @"<script type=""application/ld\+json"">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;
        var rating = Regex.Match(data, @"""ratingValue""\s*:\s*([\d.]+)");
        var count = Regex.Match(data, @"""ratingCount""\s*:\s*(\d+)");
        return new FilmPage(
            true,
            imdb.Success ? imdb.Groups[1].Value : null,
            rating.Success ? double.Parse(rating.Groups[1].Value, CultureInfo.InvariantCulture) : null,
            count.Success ? int.Parse(count.Groups[1].Value, CultureInfo.InvariantCulture) : null);
    }
}
