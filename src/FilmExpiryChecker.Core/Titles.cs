namespace FilmExpiryChecker;

/// <summary>Film titles compared the same way everywhere: JustWatch matching, films seen, cinema listings.</summary>
public static class Titles
{
    /// <summary>Lower case, without punctuation that sites write differently, and without a leading "The" or "A".</summary>
    public static string Normalise(string title)
    {
        var s = title.ToLowerInvariant()
                     .Replace('–', '-')
                     .Replace('—', '-')
                     .Replace(":", "")
                     .Replace("'", "")
                     .Replace(",", "")
                     .Replace("!", "")
                     .Replace("?", "")
                     .Replace(".", "")
                     .Replace("  ", " ")
                     .Trim();
        if (s.StartsWith("the ")) s = s[4..];
        else if (s.StartsWith("a ")) s = s[2..];
        return s;
    }
}
