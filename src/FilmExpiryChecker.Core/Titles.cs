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

    /// <summary>
    /// A title for finding as you type (#90): <see cref="Normalise"/>d, and without accents, so "amelie" finds
    /// "Amélie". Only for searching: matching keys stay as <see cref="Normalise"/> makes them.
    /// </summary>
    public static string ForSearch(string title)
    {
        var plain = new System.Text.StringBuilder();
        foreach (var c in title.Normalize(System.Text.NormalizationForm.FormD))
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                plain.Append(c);
        return Normalise(plain.ToString().Normalize(System.Text.NormalizationForm.FormC));
    }
}