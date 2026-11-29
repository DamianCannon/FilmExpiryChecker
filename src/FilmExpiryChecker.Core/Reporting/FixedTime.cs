namespace FilmExpiryChecker.Reporting;

/// <summary>
/// The clock stopped at one moment: for grouping a saved run as it was when it ran (what was "leaving soon"
/// then), not as it would look today (#50).
/// </summary>
public sealed class FixedTime(DateTimeOffset at, TimeZoneInfo zone) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => at.ToUniversalTime();

    public override TimeZoneInfo LocalTimeZone => zone;
}
