using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>An In cinemas service that finds nothing, for pages that use it in passing (Settings tells it of an import).</summary>
internal static class IdleCinemas
{
    public static CinemaService For(DataFolder data) =>
        new((_, _) => Task.FromResult(new CinemaSuggestionsResult(new WorthSeeingResult([], [], [], [], []), [])),
            new CurrentSettings(data), new LatestResults(data), TimeProvider.System, NullLogger<CinemaService>.Instance);
}
