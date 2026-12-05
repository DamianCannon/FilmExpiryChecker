using System.Text;

namespace FilmExpiryChecker.Reporting;

/// <summary>
/// The colours of the app and of the HTML report, as CSS variables (#76). The app's <c>wwwroot/app.css</c> repeats
/// them in its <c>:root</c> rule (a spec keeps the two the same); the report writes them from here. Every text colour
/// is chosen to have at least 4.5:1 contrast with what it sits on (WCAG AA), which a spec checks too.
/// </summary>
/// <remarks>
/// One colour per state, on every page (#135): a film's state is a <c>state-*</c> colour, and nothing else uses one.
/// Red is leaving your services, amber leaving but less pressing, gold your watchlist, ink pinned, grey no state.
/// Buttons, links and toggles are teal. An edge or border state is at least 3:1 against white (WCAG 1.4.11); the
/// phone's page renders this same rule, so it can't drift.
/// </remarks>
public static class Palette
{
    public static readonly IReadOnlyList<(string Name, string Hex)> Colours =
    [
        ("ink", "#1a1a2e"),   // the header; dark text on the light heading bands
        ("paper", "#ffffff"),
        ("text", "#222222"),
        ("muted", "#555555"),   // hints, counts, years
        ("panel", "#f8f9fa"),   // the summary box and every other table row
        ("line", "#dee2e6"),
        ("table-head", "#343a40"),
        ("teal", "#238276"),   // buttons, links, toggles, the brand: white on it 4.64
        ("teal-dark", "#1d6b62"),   // teal as text: links
        ("teal-light", "#eef6f5"),
        ("state-leaving", "#dc143c"),   // leaving your services: a bright crimson (4.99 on white, 4.75 on the panel; white on it too)
        ("state-leaving-tint", "#fdecee"),   // behind leaving or error text
        ("state-leaving-ink", "#8a1c26"),   // leaving or error text on the tint (8.09)
        ("state-soon", "#b45309"),   // leaving, less pressing: edges and text (5.02)
        ("state-soon-band", "#f4a261"),   // a band only: too light for an edge or text (ink on it 8.27)
        ("state-soon-tint", "#fff4e0"),
        ("state-soon-ink", "#7a4a00"),   // text on the soon tint
        ("state-mine", "#238276"),   // available on your services
        ("state-elsewhere", "#2563eb"),   // only on services you do not have (5.17)
        ("state-rent", "#495057"),   // rent or buy only (8.18)
        ("state-gone", "#adb5bd"),   // a band only: not on any service
        ("state-unknown", "#dee2e6"),   // a band only: not found
        ("state-watchlist", "#b8860b"),   // on your watchlist: dark goldenrod (3.25 on white), apart from pinned ink and leaving red
        ("state-watchlist-tint", "#fef9c3"),   // behind the watchlist tag
        ("state-watchlist-ink", "#713f12"),    // the watchlist tag's text, on the tint
        ("state-pinned", "#1a1a2e"),   // pinned (17.06)
        ("state-plain", "#8a939b"),   // no state: an edge still seen (3.12)
    ];

    /// <summary>A colour by name, e.g. <c>Hex("teal")</c>.</summary>
    public static string Hex(string name) => Colours.Single(c => c.Name == name).Hex;

    /// <summary>The <c>:root { --ink: #1a1a2e; … }</c> rule.</summary>
    public static string RootRule()
    {
        var css = new StringBuilder(":root {\n");
        foreach (var (name, hex) in Colours) css.Append($"    --{name}: {hex};\n");
        return css.Append('}').ToString();
    }
}
