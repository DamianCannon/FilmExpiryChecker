using System.Globalization;
using System.Text.RegularExpressions;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;

namespace FilmExpiryChecker.Tests;

/// <summary>
/// Text is readable: every text colour the app and the HTML report use has at least 4.5:1 contrast with what it sits on
/// (WCAG AA for normal text, which the 16px group headings are), and both use the one palette (#76).
/// </summary>
public sealed class ReadableColoursSpecs : IDisposable
{
    private const double Enough = 4.5;
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    // ── Reading the stylesheets ─────────────────────────────────────────────────

    private sealed record Rule(string Selector, string? Text, string? Background);

    private static readonly Dictionary<string, string> Named = new() { ["white"] = "#ffffff", ["black"] = "#000000" };

    /// <summary>The rules that set a text colour or a background, with var(--x) taken from the palette.</summary>
    private static List<Rule> Rules(string css)
    {
        css = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        var palette = Palette.Colours.ToDictionary(c => c.Name, c => c.Hex);
        string? Colour(string block, string property)
        {
            var value = Regex.Match(block, $@"(^|[;\s{{]){property}\s*:\s*([^;]+)").Groups[2].Value.Trim();
            if (value.StartsWith("var(--")) return palette.GetValueOrDefault(value[6..^1]);
            if (Regex.IsMatch(value, "^#[0-9a-fA-F]{3}([0-9a-fA-F]{3})?$")) return value;
            return Named.GetValueOrDefault(value);   // inherit, none, rgba(…): not a colour of its own
        }
        return Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}").Select(m => new Rule(m.Groups[1].Value.Trim(),
                Colour(m.Groups[2].Value, "color"),
                Colour(m.Groups[2].Value, "background-color") ?? Colour(m.Groups[2].Value, "background")))
            .Where(r => r.Text is not null || r.Background is not null)
            .Where(r => !r.Selector.StartsWith(":root"))
            .ToList();
    }

    /// <summary>
    /// Each text colour, with what it sits on: its own background if the rule has one; the header's ink for the header;
    /// otherwise both the page and the panel (the summary box, every other table row). A disabled control is exempt.
    /// </summary>
    private static IEnumerable<(string Selector, string Text, string Background)> TextOn(IEnumerable<Rule> rules)
    {
        var paper = Palette.Colours.Single(c => c.Name == "paper").Hex;
        var panel = Palette.Colours.Single(c => c.Name == "panel").Hex;
        var ink = Palette.Colours.Single(c => c.Name == "ink").Hex;
        foreach (var rule in rules.Where(r => r.Text is not null && !r.Selector.Contains(":disabled")))
        {
            if (rule.Background is { } own) yield return (rule.Selector, rule.Text!, own);
            else if (rule.Selector.Contains(".app-nav") || rule.Selector.Contains(".app-header")) yield return (rule.Selector, rule.Text!, ink);
            else
            {
                yield return (rule.Selector, rule.Text!, paper);
                yield return (rule.Selector, rule.Text!, panel);
            }
        }
    }

    private static double Luminance(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(c => $"{c}{c}"));
        double Channel(int i)
        {
            var v = int.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber) / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(1) + 0.0722 * Channel(2);
    }

    private static double Contrast(string a, string b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static async Task<string> AppCssAsync()
    {
        using var app = new TestApp().WithUser();
        var client = app.CreateClient();
        var sheets = Regex.Matches(await client.GetStringAsync("/"), "<link rel=\"stylesheet\" href=\"([^\"]+\\.css)\"")
            .Select(m => m.Groups[1].Value.TrimStart('/')).Where(s => s.StartsWith("app.") || s.EndsWith(".styles.css")).ToList();
        Assert.Equal(2, sheets.Count);
        var css = string.Concat(await Task.WhenAll(sheets.Select(s => client.GetStringAsync("/" + s))));
        Assert.Contains("[b-", css);   // the pages' own styles are really in it
        return css;
    }

    private string ReportCss()
    {
        FilmResult Film(string title, FilmCategory category) =>
            new() { Film = new WatchlistFilm { Title = title, FilmId = title }, Category = category };
        var html = File.ReadAllText(new HtmlReporter().Write(Enum.GetValues<FilmCategory>().Select(c => Film(c.ToString(), c)).ToList(), _temp.Path));
        return Regex.Match(html, "<style>(.*?)</style>", RegexOptions.Singleline).Groups[1].Value;
    }

    /// <summary>The phone page (#113) and its own styles, which carry the palette written from <see cref="Palette"/>.</summary>
    private static async Task<(string Html, string Css)> PhoneAsync()
    {
        using var app = new TestApp().WithUser();
        var html = await app.CreateClient().GetStringAsync("/phone");
        var css = string.Concat(Regex.Matches(html, "<style>(.*?)</style>", RegexOptions.Singleline).Select(m => m.Groups[1].Value));
        Assert.Contains(".card", css);   // really the phone page's styles
        return (html, css);
    }

    private static void AssertReadable(string css, int atLeast = 15)
    {
        var pairs = TextOn(Rules(css)).ToList();
        Assert.True(pairs.Count >= atLeast, $"only {pairs.Count} text colours found: the stylesheet wasn't read");
        // An icon (class "icon": hidden from screen readers, its meaning given in words) is a graphic, not text: 3:1
        // (WCAG 1.4.11), as the edges are. Everything else is text: 4.5:1.
        static double Needs(string selector) => selector.Contains(".icon", StringComparison.Ordinal) ? 3.0 : Enough;
        var unreadable = pairs.Where(p => Contrast(p.Text, p.Background) < Needs(p.Selector))
            .Select(p => $"{p.Selector}: {p.Text} on {p.Background} is {Contrast(p.Text, p.Background):0.00}:1").ToList();
        Assert.Empty(unreadable);
    }

    // ── The specs ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Every_text_colour_in_the_app_has_at_least_4_5_to_1_contrast_with_what_it_sits_on()
    {
        AssertReadable(await AppCssAsync());
    }

    [Fact]
    public void Every_text_colour_in_the_HTML_report_has_at_least_4_5_to_1_contrast_with_what_it_sits_on()
    {
        var css = ReportCss();

        Assert.DoesNotContain("{{", css);   // browsers ignore "body {{ … }}": the report was unstyled until #76
        AssertReadable(css);
    }

    [Fact]
    public async Task The_app_uses_the_same_palette_as_the_report()
    {
        var css = await AppCssAsync();

        var root = Regex.Match(css, @":root\s*\{([^}]*)\}").Groups[1].Value;
        var colours = Regex.Matches(root, @"--([\w-]+):\s*(#[0-9a-fA-F]{6});").Select(m => (m.Groups[1].Value, m.Groups[2].Value.ToLowerInvariant()));
        Assert.Equal(Palette.Colours, colours);
        Assert.Contains(Palette.RootRule(), ReportCss());
    }

    // ── One colour per state (#135) ────────────────────────────────────────────

    /// <summary>The state colours drawn as an edge or a border: not the tints, bands, fills or text inks.</summary>
    private static IEnumerable<(string Name, string Hex)> EdgeStates =>
        Palette.Colours.Where(c => c.Name.StartsWith("state-", StringComparison.Ordinal)
            && !Regex.IsMatch(c.Name, "-(tint|band|ink)$") && c.Name is not ("state-gone" or "state-unknown"));

    [Fact]
    public void Every_state_colour_drawn_as_an_edge_has_at_least_3_to_1_contrast_with_white()
    {
        var faint = EdgeStates.Where(c => Contrast(c.Hex, "#ffffff") < 3).Select(c => $"{c.Name} {c.Hex}: {Contrast(c.Hex, "#ffffff"):0.00}:1");

        Assert.True(EdgeStates.Count() >= 8, "the state colours weren't found");
        Assert.Empty(faint);
    }

    /// <summary>Each edge colour a card's rule sets (<c>border-left</c>, <c>border-color</c>…), with its selector.</summary>
    private static List<(string Selector, string Variable)> CardEdges(string css)
    {
        css = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}")
            .Where(m => Regex.IsMatch(m.Groups[1].Value, @"\.(film-card|card|cinema-film|trial)(--[\w-]+)?(?![\w-])"))
            .SelectMany(m => Regex.Matches(m.Groups[2].Value, @"border-(left|left-color|color)\s*:[^;]*var\(--([\w-]+)\)")
                .Select(d => (m.Groups[1].Value.Trim(), d.Groups[2].Value)))
            .ToList();
    }

    [Fact]
    public async Task Every_cards_edge_colour_on_every_page_and_the_phone_is_a_state_colour()
    {
        var edges = CardEdges(await AppCssAsync()).Concat(CardEdges((await PhoneAsync()).Css)).ToList();

        Assert.True(edges.Count >= 12, $"only {edges.Count} card edges found");
        Assert.Empty(edges.Where(e => !e.Variable.StartsWith("state-", StringComparison.Ordinal)).Select(e => $"{e.Selector}: --{e.Variable}"));
    }

    /// <summary>Each rule outside <c>:root</c> that writes a colour as a hex code rather than a palette variable.</summary>
    private static IEnumerable<string> HexOutsideRoot(string css) =>
        Regex.Matches(Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline), @"([^{}]+)\{([^{}]*)\}")
            .Where(m => !m.Groups[1].Value.Trim().StartsWith(":root", StringComparison.Ordinal))
            .Where(m => Regex.IsMatch(m.Groups[2].Value, @"#[0-9a-fA-F]{3,8}\b"))
            .Select(m => $"{m.Groups[1].Value.Trim()} {{{m.Groups[2].Value.Trim()}}}");

    [Fact]
    public async Task No_page_the_phone_or_the_report_writes_a_colour_of_its_own_outside_the_palette()
    {
        var css = await AppCssAsync() + (await PhoneAsync()).Css + ReportCss();

        Assert.Empty(HexOutsideRoot(css));
    }

    [Fact]
    public async Task The_phone_page_writes_the_one_palette_and_declares_no_colours_of_its_own_and_its_text_is_readable()
    {
        var (_, css) = await PhoneAsync();

        var declared = Regex.Matches(css, @"--[\w-]+:\s*#[0-9a-fA-F]{3,8}").Count;
        Assert.Contains(Palette.RootRule(), css);
        Assert.Equal(Palette.Colours.Count, declared);   // the palette's own, and no others
        AssertReadable(css, atLeast: 10);
    }

    [Fact]
    public async Task The_phones_watchlist_star_is_an_icon_in_the_watchlist_gold_at_3_to_1_or_more()
    {
        var (_, css) = await PhoneAsync();

        var star = Rules(css).Single(r => r.Selector.Contains(".icon.star", StringComparison.Ordinal));

        Assert.Equal(Palette.Hex("state-watchlist"), star.Text);
        Assert.True(Contrast(star.Text!, "#ffffff") >= 3, $"{Contrast(star.Text!, "#ffffff"):0.00}:1");
    }

    [Fact]
    public async Task Each_results_group_heading_keeps_its_own_colour_in_the_app_and_the_report()
    {
        foreach (var css in new[] { await AppCssAsync(), ReportCss() })
        {
            var headings = Rules(css).Where(r => Regex.IsMatch(r.Selector, @"cat\d")).Select(r => r.Background).ToList();
            Assert.Equal(7, headings.Count);
            Assert.Equal(7, headings.Distinct().Count());
        }
    }
}
