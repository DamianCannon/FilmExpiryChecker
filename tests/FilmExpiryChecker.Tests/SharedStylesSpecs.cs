using System.Text.RegularExpressions;

namespace FilmExpiryChecker.Tests;

/// <summary>
/// The styles every page shares live in the app's stylesheet, not in one page's own (#75). A page's own (scoped) styles
/// apply only inside that page, so a notice or button styled there is bare everywhere else.
/// </summary>
public sealed class SharedStylesSpecs
{
    private static readonly string[] Pages = ["/", "/discover", "/trials", "/cinemas", "/history", "/settings"];

    /// <summary>The classes the pages share, as their rules start: <c>.notice--warn {</c>, <c>.button:disabled {</c>…</summary>
    private static readonly string[] Shared = ["notice", "notice--ok", "notice--warn", "notice--error", "hint", "button", "button--plain", "button--small", "count", "urgent", "order",
        // The bar at the top of each page, and the controls in it (#142): one look, defined once.
        "page-bar", "page-row", "page-note", "stat", "stat-group", "bar-end", "toggle", "toggle--on", "toggle--square", "toggle-group", "control-group"];

    private static async Task<(string App, string Scoped)> StylesheetsAsync(HttpClient client)
    {
        // The names are fingerprinted: app.<hash>.css and FilmExpiryChecker.Web.<hash>.styles.css.
        var sheets = Regex.Matches(await client.GetStringAsync("/"), "<link rel=\"stylesheet\" href=\"([^\"]+\\.css)\"")
            .Select(m => m.Groups[1].Value.TrimStart('/')).ToList();
        var app = await client.GetStringAsync("/" + Assert.Single(sheets, s => s.StartsWith("app.")));
        var scoped = await client.GetStringAsync("/" + Assert.Single(sheets, s => s.EndsWith(".styles.css")));
        Assert.Contains("--teal", app);
        Assert.Contains("[b-", scoped);   // really the pages' own styles, not a page or an error
        return (app, scoped);
    }

    /// <summary>Whether a rule for exactly this class starts a selector, unscoped (no Blazor <c>[b-…]</c> after it).</summary>
    private static bool HasRule(string css, string cls) =>
        Regex.IsMatch(css, $@"(^|[\s,}}])\.{Regex.Escape(cls)}(?![\w-])(?!\[b-)[^{{,]*\{{", RegexOptions.Multiline);

    /// <summary>
    /// A page's own rule for the class: <c>.hint[b-abc123] {</c> or <c>label.button[b-…] {</c>. A page may still adjust
    /// it in its own context (<c>h2 .count</c>, the count in a coloured heading); that isn't a second definition.
    /// </summary>
    private static IEnumerable<string> ScopedRules(string css, string cls) =>
        Regex.Matches(css, $@"(^|[,}}])\s*[a-z]*\.{Regex.Escape(cls)}(?![\w-])\[b-[^\]]+\][^{{,]*\{{", RegexOptions.Multiline).Select(m => m.Value.Trim());

    [Fact]
    public async Task Every_page_links_the_shared_stylesheet()
    {
        using var app = new TestApp().WithUser();
        var client = app.CreateClient();

        foreach (var page in Pages)
            Assert.Matches("<link rel=\"stylesheet\" href=\"[^\"]*app[^\"]*\\.css\"", await client.GetStringAsync(page));
    }

    [Fact]
    public async Task Notices_hints_buttons_counts_and_sort_choices_are_styled_in_the_shared_stylesheet()
    {
        using var app = new TestApp().WithUser();

        var (shared, _) = await StylesheetsAsync(app.CreateClient());

        Assert.All(Shared, cls => Assert.True(HasRule(shared, cls), $".{cls} has no rule in app.css"));
    }

    [Fact]
    public async Task No_page_styles_them_for_itself()
    {
        using var app = new TestApp().WithUser();

        var (_, scoped) = await StylesheetsAsync(app.CreateClient());

        Assert.Empty(Shared.SelectMany(cls => ScopedRules(scoped, cls)));
    }

    [Fact]
    public async Task The_seen_films_import_shows_keyboard_focus_on_the_label_that_looks_like_its_button()
    {
        using var app = new TestApp().WithUser();
        var client = app.CreateClient();

        var settings = await client.GetStringAsync("/settings");
        var (shared, _) = await StylesheetsAsync(client);

        // The file input is hidden; the rule "hidden input focused + label" outlines the label, so it must come next.
        Assert.Matches("<input[^>]*id=\"seen-export\"[^>]*>\\s*<label[^>]*for=\"seen-export\"", settings);
        Assert.Matches(@"\.visually-hidden:focus-visible \+ label\s*\{[^}]*outline:\s*2px solid", shared);
    }

    [Fact]
    public async Task No_page_changes_how_its_selects_and_text_boxes_look_only_how_wide_they_are()
    {
        using var app = new TestApp().WithUser();

        var (_, scoped) = await StylesheetsAsync(app.CreateClient());

        // Every page's own rule for a select or an input (#142): it may size or place one, never restyle it.
        var restyled = System.Text.RegularExpressions.Regex.Matches(scoped, @"([^{}]*\b(select|input)\b[^{}]*)\{([^}]*)\}")
            .Where(m => System.Text.RegularExpressions.Regex.IsMatch(m.Groups[3].Value,
                @"(^|[;\s])(color|background(-color)?|border(-color|-radius)?|font(-size|-family)?|height|padding)\s*:"))
            .Select(m => m.Value.Trim());
        Assert.Empty(restyled);
    }

    [Fact]
    public async Task The_page_colours_come_from_the_shared_palette()
    {
        using var app = new TestApp().WithUser();

        var (shared, _) = await StylesheetsAsync(app.CreateClient());

        Assert.All(["--teal", "--state-leaving", "--state-soon", "--state-watchlist", "--state-pinned", "--state-plain", "--line", "--muted"],
            name => Assert.Matches($@"{name}:\s*#[0-9a-fA-F]{{3,6}};", shared));
    }
}
