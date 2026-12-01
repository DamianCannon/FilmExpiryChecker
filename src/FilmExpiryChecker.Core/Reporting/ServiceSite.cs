using FilmExpiryChecker.JustWatch;

namespace FilmExpiryChecker.Reporting;

/// <summary>Where to go to look a service over: its own site's joining page, else its list on JustWatch.</summary>
public static class ServiceSite
{
    /// <summary>Null if the run didn't record where (runs from before services had addresses).</summary>
    public static string? For(Package? service, string region)
    {
        if (service is null) return null;
        if (Uri.TryCreate(service.SiteUrl, UriKind.Absolute, out var site) && site.Scheme == Uri.UriSchemeHttps) return site.ToString();
        if (service.Slug.Length == 0) return null;
        // JustWatch calls the United Kingdom "uk" in its addresses; every other country by its own code.
        var country = region.Equals("GB", StringComparison.OrdinalIgnoreCase) ? "uk" : region.ToLowerInvariant();
        return $"https://www.justwatch.com/{country}/provider/{Uri.EscapeDataString(service.Slug)}";
    }
}
