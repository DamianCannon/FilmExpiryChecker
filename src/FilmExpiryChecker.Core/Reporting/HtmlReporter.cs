using System.Globalization;
using System.Text;

namespace FilmExpiryChecker.Reporting;

/// <summary>
/// The command line's HTML report: the same groups, columns, words and colours as the app's Results page (#82).
/// </summary>
public class HtmlReporter
{
    /// <summary>Writes the report and returns the path of the file written.</summary>
    /// <param name="time">"Now", for days left and the report's date; the PC's clock if not given.</param>
    public string Write(List<FilmResult> results, string outputDir, TimeProvider? time = null)
    {
        time ??= TimeProvider.System;
        var now = time.GetUtcNow();
        var zone = time.LocalTimeZone;
        Directory.CreateDirectory(outputDir);
        var stamp = TimeZoneInfo.ConvertTime(now, zone).ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture);
        var path = Path.Combine(outputDir, $"film-expiry-{stamp}.html");
        Storage.SafeFile.WriteAllText(path, Html(results, now, zone));
        return path;
    }

    /// <summary>The report's page.</summary>
    public static string Html(IReadOnlyList<FilmResult> results, DateTimeOffset now, TimeZoneInfo zone)
    {
        var html = new StringBuilder(Header(results, now, zone));
        foreach (var group in results.GroupBy(r => r.Category).OrderBy(g => g.Key))
            html.AppendLine(Section(group.Key, group.ToList(), now, zone));
        return html.AppendLine("</body></html>").ToString();
    }

    private static string Header(IReadOnlyList<FilmResult> results, DateTimeOffset now, TimeZoneInfo zone)
    {
        var leavingSoon = results.Count(r => r.Category is FilmCategory.LeavingSoonMyServices or FilmCategory.LeavingSoonOtherServices);
        var onMyServices = results.Count(r => r.Category is FilmCategory.AvailableMyServices or FilmCategory.LeavingSoonMyServices);
        var generated = Dates.DayAndTime(now, zone);

        return $$$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="UTF-8">
              <title>Film Expiry Report — {{{generated}}}</title>
              <style>
                {{{Palette.RootRule()}}}
                body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Arial, sans-serif;
                        font-size: 14px; color: var(--text); max-width: 1100px; margin: 0 auto; padding: 24px; }
                h1 { font-size: 22px; color: var(--ink); border-bottom: 2px solid var(--teal); padding-bottom: 6px; }
                h2 { font-size: 16px; margin-top: 32px; margin-bottom: 8px; padding: 6px 12px;
                      border-radius: 4px; }
                h2.cat1 { background: var(--state-leaving); color: var(--paper); }
                h2.cat2 { background: var(--state-soon-band); color: var(--ink); }
                h2.cat3 { background: var(--state-mine); color: var(--paper); }
                h2.cat4 { background: var(--state-elsewhere); color: var(--paper); }
                h2.cat5 { background: var(--state-gone); color: var(--ink); }
                h2.cat6 { background: var(--state-unknown); color: var(--muted); }
                h2.cat7 { background: var(--state-rent); color: var(--paper); }
                .summary { background: var(--panel); border: 1px solid var(--line); border-radius: 6px;
                            padding: 14px 20px; margin-bottom: 28px; font-size: 13px; }
                .summary span { margin-right: 24px; }
                .urgent { color: var(--state-leaving); font-weight: 700; }
                table { border-collapse: collapse; width: 100%; margin-bottom: 12px; font-size: 13px; }
                th { background: var(--table-head); color: var(--paper); text-align: left; padding: 7px 10px; white-space: nowrap; }
                td { padding: 6px 10px; border-bottom: 1px solid var(--line); vertical-align: top; }
                tr:nth-child(even) td { background: var(--panel); }
                .expiry, .expiry-soon, .expiry-urgent { white-space: nowrap; }
                .expiry-urgent { color: var(--state-leaving); font-weight: 600; }
                .expiry-soon { color: var(--state-soon); font-weight: 600; }
                .year { color: var(--muted); white-space: nowrap; }
                .title { min-width: 150px; }
                .count { font-size: 12px; font-weight: normal; }
                .rating { text-align: right; white-space: nowrap; }
                .badge { display: inline-block; font-size: 11px; padding: 1px 7px; border-radius: 999px; margin-left: 6px; white-space: nowrap; }
                .badge.last-chance { background: var(--state-leaving); color: var(--paper); font-weight: 600; }
                .badge.stays { background: var(--line); color: var(--muted); }
                td a { color: inherit; }
              </style>
            </head>
            <body>
            <h1>🎬 Film Expiry Report</h1>
            <div class="summary">
              <span>Generated: <strong>{{{generated}}}</strong></span>
              <span>Films on your watchlist: <strong>{{{results.Count}}}</strong></span>
              <span>On your services: <strong>{{{onMyServices}}}</strong></span>
              <span class="urgent">Leaving soon: <strong>{{{leavingSoon}}}</strong></span>
            </div>
            """;
    }

    private static string Section(FilmCategory category, List<FilmResult> films, DateTimeOffset now, TimeZoneInfo zone)
    {
        var look = GroupLook.Of(category);
        var html = new StringBuilder();
        html.AppendLine($"""<h2 class="{look.Css}">{look.Icon} {Encode(films[0].CategoryDisplay)} <span class="count">({Words.Count(films.Count, "film")})</span></h2>""");
        html.AppendLine("<table>");
        html.Append("<tr>");
        foreach (var column in look.Columns)
            html.Append(column is "IMDb" or "Letterboxd" ? $"""<th class="rating">{column}</th>""" : $"<th>{Encode(column)}</th>");
        html.AppendLine("</tr>");

        foreach (var film in films)
        {
            html.Append($"""<tr><td class="title"><a href="https://letterboxd.com/film/{Encode(film.Film.Slug)}/" target="_blank">{Encode(film.Film.Title)}</a></td>""");
            html.Append($"""<td class="year">{film.Film.Year}</td>""");
            if (look.ShowExpiry)
            {
                var days = film.DaysLeftAt(now, zone);
                var urgency = GroupLook.Urgency(days);
                html.Append($"""<td class="{urgency}">{Encode(film.ExpiryDisplay)}</td><td class="{urgency}">{GroupLook.DaysLeft(days)}</td>""");
            }
            if (look.ShowMine) html.Append($"<td>{Encode(film.MyServicesDisplay)}{Badge(film)}</td>");
            if (look.ShowOther) html.Append($"<td>{Encode(film.OtherServicesDisplay)}</td>");
            if (look.ShowRentOrBuy) html.Append($"<td>{Encode(film.RentOrBuyDisplay)}</td>");
            html.Append($"""<td class="rating imdb">{Imdb(film)}</td><td class="rating letterboxd">{Score(film.LetterboxdRating)}</td>""");
            html.AppendLine("</tr>");
        }
        return html.AppendLine("</table>").ToString();
    }

    /// <summary>"last chance", or "stays on …", as on the Results page.</summary>
    private static string Badge(FilmResult film) =>
        film.LastChance ? """ <span class="badge last-chance">last chance</span>"""
        : film.StaysOn is { } stays ? $""" <span class="badge stays">stays on {Encode(stays)}</span>"""
        : "";

    private static string Imdb(FilmResult film) =>
        film.ImdbUrl is { } url ? $"""<a href="{Encode(url)}" target="_blank">{Score(film.ImdbScore)}</a>""" : Score(film.ImdbScore);

    private static string Score(double? score) => score?.ToString("0.0", CultureInfo.InvariantCulture) ?? "–";

    private static string Encode(string? s) => System.Web.HttpUtility.HtmlEncode(s ?? "");
}
