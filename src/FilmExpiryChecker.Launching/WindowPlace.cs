namespace FilmExpiryChecker.Launching;

/// <summary>A rectangle on the desktop, in pixels.</summary>
public readonly record struct Area(int X, int Y, int Width, int Height)
{
    public bool Overlaps(Area other) =>
        X < other.X + other.Width && other.X < X + Width && Y < other.Y + other.Height && other.Y < Y + Height;
}

/// <summary>Where the window opens: a place it was kept at (null: centred, at the first-run size) and whether maximised.</summary>
public sealed record Opening(Area? Bounds, bool Maximised);

/// <summary>
/// How big the app window is and where it opens (#80), free of Windows Forms so it can be specified. The pages are
/// laid out for at least 800 × 500, so the window is never smaller.
/// </summary>
public static class WindowPlace
{
    public const int MinimumWidth = 800, MinimumHeight = 500;

    /// <summary>The size of the window the first time.</summary>
    public const int FirstWidth = 1400, FirstHeight = 900;

    /// <summary>
    /// From where the window was kept (if anywhere) and the screens there are now: back where it was, at least the
    /// minimum size, if that's still on a screen; otherwise centred at the first-run size.
    /// </summary>
    public static Opening Choose(Area? kept, bool maximised, IEnumerable<Area> screens)
    {
        if (kept is not { } was) return new(null, false);
        var bounds = was with { Width = Math.Max(was.Width, MinimumWidth), Height = Math.Max(was.Height, MinimumHeight) };
        return new(screens.Any(s => s.Overlaps(bounds)) ? bounds : null, maximised);
    }
}
