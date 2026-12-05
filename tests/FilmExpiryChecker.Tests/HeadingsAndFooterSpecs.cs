using System.Text.RegularExpressions;
using Bunit;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Reporting;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Components.Results;
using Microsoft.Extensions.DependencyInjection;

namespace FilmExpiryChecker.Tests;

/// <summary>
/// How the pages are laid out: Results' "Since …" heading lines up with the groups under it, each group heading reads
/// as words with its own style, and Settings keeps Save and Cancel in view at the foot of the window.
/// </summary>
public sealed class HeadingsAndFooterSpecs : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static async Task<string> Styles(HttpClient client, string page)
    {
        var html = await client.GetStringAsync(page);
        var sheets = Regex.Matches(html, "<link rel=\"stylesheet\" href=\"([^\"]+\\.css)\"").Select(m => m.Groups[1].Value.TrimStart('/'));
        return string.Concat(await Task.WhenAll(sheets.Select(s => client.GetStringAsync("/" + s))));
    }

    // ── Results: "Since …" lines up with the headings under it ──────────────────

    [Fact]
    public async Task The_since_heading_has_no_padding_so_it_lines_up_with_the_headings_under_it()
    {
        using var app = new TestApp(dataRoot: _temp.Path).WithUser();

        var css = await Styles(app.CreateClient(), "/");

        // The group headings' bars are padded; this heading isn't a bar.
        Assert.Matches(@"\.since h2\[b-[^\]]+\]\s*\{[^}]*padding:\s*0\s*;", css);
    }

    // ── The group headings ──────────────────────────────────────────────────────

    [Fact]
    public void Group_headings_read_as_words_with_their_emoji_hidden()
    {
        using var context = new BunitContext();
        context.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        var run = new SavedRun
        {
            RanAt = DateTimeOffset.UtcNow, MyServices = { "8" }, ExpiringSoonDays = 60,
            Services = { new Package { PackageId = 8, ClearName = "Netflix" } },
            Films = { new SavedFilm { Film = new WatchlistFilm { Title = "The Film", FilmId = "1" }, Offers = [] } },
        };

        var heading = context.Render<ResultsView>(p => p.Add(v => v.Run, run)).Find("section.category h2");

        var icon = heading.QuerySelector(".group-icon")!;
        Assert.Equal("true", icon.GetAttribute("aria-hidden"));
        Assert.Equal("❌", icon.TextContent);
        Assert.StartsWith("Not on any streaming service", heading.TextContent.Replace(icon.TextContent, "").Trim());
    }

    [Fact]
    public void In_the_command_lines_report_rent_or_buy_only_has_its_own_style()
    {
        FilmResult Film(string title, FilmCategory category) =>
            new() { Film = new WatchlistFilm { Title = title, FilmId = title }, Category = category };

        var html = File.ReadAllText(new HtmlReporter().Write(
            [Film("Rented", FilmCategory.RentOrBuyOnly), Film("Gone", FilmCategory.NotOnAnyService)], _temp.Path));

        var rent = Regex.Match(html, "<h2 class=\"(\\w+)\">💷").Groups[1].Value;
        var gone = Regex.Match(html, "<h2 class=\"(\\w+)\">❌").Groups[1].Value;
        Assert.NotEqual(gone, rent);
        Assert.Contains($"h2.{rent} {{", html);
    }

    // ── Settings: Save, Cancel and messages stay in view ───────────────────────

    [Fact]
    public async Task Settings_puts_Save_and_Cancel_in_the_footer_which_stays_at_the_foot_of_the_window()
    {
        using var app = new TestApp(dataRoot: _temp.Path).WithUser();
        var client = app.CreateClient();

        var page = await client.GetStringAsync("/settings");
        var css = await Styles(client, "/settings");

        var footer = Regex.Match(page, "<footer class=\"status-bar\"[^>]*>(.*?)</footer>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains("class=\"settings-bar\"", footer);
        Assert.Matches("<button type=\"submit\" form=\"settings-form\"", footer);
        Assert.Contains("<form id=\"settings-form\"", page);
        Assert.Matches(@"\.status-bar\[b-[^\]]+\]\s*\{[^}]*position:\s*sticky;[^}]*bottom:\s*0", css);
    }

    [Fact]
    public async Task Other_pages_have_nothing_extra_in_the_footer()
    {
        using var app = new TestApp(dataRoot: _temp.Path).WithUser();

        var page = await app.CreateClient().GetStringAsync("/");

        Assert.DoesNotContain("settings-bar", page);
    }
}
