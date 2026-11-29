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

    private static void AssertReadable(string css)
    {
        var pairs = TextOn(Rules(css)).ToList();
        Assert.True(pairs.Count >= 15, $"only {pairs.Count} text colours found: the stylesheet wasn't read");
        var unreadable = pairs.Where(p => Contrast(p.Text, p.Background) < Enough)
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
