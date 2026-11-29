using FilmExpiryChecker.Running;

namespace FilmExpiryChecker.Web.Refresh;

/// <summary>What the refresh is doing. Immutable: the service swaps in a new one each time anything changes.</summary>
/// <param name="LastSuccess">When the last refresh that finished successfully ran, if there has ever been one.</param>
public abstract record RefreshState(DateTimeOffset? LastSuccess)
{
    /// <summary>Nothing running.</summary>
    public sealed record Idle(DateTimeOffset? LastSuccess) : RefreshState(LastSuccess);

    /// <summary>A refresh under way, and how far it has got. <c>Total</c> is null where it isn't known yet.</summary>
    public sealed record Running(RunStep Step, int Done, int? Total, DateTimeOffset StartedAt, DateTimeOffset? LastSuccess)
        : RefreshState(LastSuccess);

    /// <summary>The last refresh failed, for <paramref name="Reason"/> (plain words, fit to show).</summary>
    /// <param name="FixInSettings">Whether it's put right in Settings (no username, say), not by trying again (#84).</param>
    public sealed record Failed(string Reason, DateTimeOffset At, DateTimeOffset? LastSuccess, bool FixInSettings = false)
        : RefreshState(LastSuccess);
}
