namespace FilmExpiryChecker.Running;

/// <summary>
/// Passes each report straight on, on the reporting thread (#84). Unlike <see cref="Progress{T}"/>, which posts to a
/// synchronisation context, reports arrive in order and at once: a refresh's progress and the watchlist's pages.
/// </summary>
public sealed class Relay<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
