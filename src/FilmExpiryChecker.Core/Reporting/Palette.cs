using System.Text;

namespace FilmExpiryChecker.Reporting;

/// <summary>
/// The colours of the app and of the HTML report, as CSS variables (#76). The app's <c>wwwroot/app.css</c> repeats
/// them in its <c>:root</c> rule (a spec keeps the two the same); the report writes them from here. Every text colour
/// is chosen to have at least 4.5:1 contrast with what it sits on (WCAG AA), which a spec checks too.
/// </summary>
public static class Palette
{
    public static readonly IReadOnlyList<(string Name, string Hex)> Colours =
    [
        ("ink", "#1a1a2e"),          // the header; dark text on the light heading bands
        ("paper", "#ffffff"),
        ("text", "#222222"),
        ("muted", "#555555"),        // hints, counts, years
        ("panel", "#f8f9fa"),        // the summary box and every other table row
        ("line", "#dee2e6"),
        ("table-head", "#343a40"),
        ("accent", "#d62839"),       // red: buttons, urgent, last chance (white on it: 4.97)
        ("teal", "#238276"),         // white on it: 4.64
        ("teal-dark", "#1d6b62"),
        ("teal-light", "#eef6f5"),
        ("amber", "#f4a261"),        // a band or border only: too light for text, or white text on it
        ("amber-text", "#b45309"),   // amber as text: "leaving soon"
        ("amber-dark", "#7a4a00"),
        ("amber-light", "#fff4e0"),
        ("red-dark", "#8a1c26"),
        ("red-light", "#fdecee"),
        ("blue", "#457b9d"),         // white on it: 4.59
        ("grey", "#adb5bd"),         // a band or border only
        ("grey-dark", "#6c757d"),
    ];

    /// <summary>The <c>:root { --ink: #1a1a2e; … }</c> rule.</summary>
    public static string RootRule()
    {
        var css = new StringBuilder(":root {\n");
        foreach (var (name, hex) in Colours) css.Append($"    --{name}: {hex};\n");
        return css.Append('}').ToString();
    }
}
