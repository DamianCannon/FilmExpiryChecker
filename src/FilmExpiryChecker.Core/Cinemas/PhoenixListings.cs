using System.Globalization;
using System.Net;
using System.Text.Json;

namespace FilmExpiryChecker.Cinemas;

/// <summary>
/// The Phoenix, East Finchley (#56). One public page carries every event as JSON (<c>var Events = {…}</c>), about six
/// months ahead: films, and opera, theatre and art streams, which are left out. See docs/cinema-listings.md.
/// </summary>
public sealed class PhoenixListings(HttpClient http) : ICinemaListings
{
    public const string PageUrl = "https://www.phoenixcinema.co.uk/PhoenixCinemaLondon.dll/Home";

    /// <summary>The kinds that are films; the rest (Opera, Theatre, Art Live, Ballet &amp; Dance) are stage streams.</summary>
    private static readonly HashSet<string> FilmKinds = new(StringComparer.OrdinalIgnoreCase) { "Film", "Phoenix Classics", "Documentaries" };

    public string Cinema => "Phoenix";

    public async Task<IReadOnlyList<Screening>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default)
    {
        using var response = await http.GetAsync(PageUrl, ct);
        response.EnsureSuccessStatusCode();
        return Read(await response.Content.ReadAsStringAsync(ct), from, until);
    }

    /// <summary>The screenings in the page, from <paramref name="from"/> until <paramref name="until"/>.</summary>
    public static IReadOnlyList<Screening> Read(string html, DateTimeOffset from, DateTimeOffset until)
    {
        using var events = JsonDocument.Parse(EventsJson(html));
        var screenings = new List<Screening>();
        foreach (var e in events.RootElement.GetProperty("Events").EnumerateArray())
        {
            var kind = Text(e, "TypeDescription");
            if (!FilmKinds.Contains(kind)) continue;
            var title = WebUtility.HtmlDecode(Text(e, "Title"));
            int? year = int.TryParse(Text(e, "Year"), out var y) ? y : null;
            int? minutes = e.TryGetProperty("RunningTime", out var rt) && rt.ValueKind == JsonValueKind.Number ? rt.GetInt32() : null;
            var director = Text(e, "Director") is { Length: > 0 } d ? WebUtility.HtmlDecode(d) : null;

            foreach (var p in e.GetProperty("Performances").EnumerateArray())
            {
                var start = LondonTime.At(
                    DateOnly.ParseExact(Text(p, "StartDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    TimeOnly.ParseExact(Text(p, "StartTime"), "HHmm", CultureInfo.InvariantCulture));
                if (start < from || start >= until) continue;
                // Booking links are relative to the page ("Booking?Booking=…").
                screenings.Add(new Screening("Phoenix", title, year, start, Text(p, "URL") is { Length: > 0 } url ? new Uri(new Uri(PageUrl), url).ToString() : null,
                    kind, NotesOf(p), minutes, director));
            }
        }
        return screenings.OrderBy(s => s.Start).ToList();
    }

    private static readonly (string Flag, string Note)[] Flags =
    [
        ("SU", "Subtitled"), ("AD", "Audio described"), ("CC", "Captioned"), ("QA", "Q&A"), ("R", "Relaxed"), ("BB", "Parent and baby"),
    ];

    private static List<string> NotesOf(JsonElement p)
    {
        var notes = Flags.Where(f => Text(p, f.Flag) == "Y").Select(f => f.Note).ToList();
        if (Text(p, "Notes") is { Length: > 0 } extra) notes.Add(WebUtility.HtmlDecode(extra));
        if (Text(p, "IsSoldOut") == "Y") notes.Add("Sold out");
        return notes;
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";

    /// <summary>The object after <c>var Events =</c>, to its matching brace (strings and escapes respected).</summary>
    private static string EventsJson(string html)
    {
        var at = html.IndexOf("var Events =", StringComparison.Ordinal);
        if (at < 0) throw new FormatException("The Phoenix page no longer has its listings where they were (var Events).");
        var start = html.IndexOf('{', at);
        int depth = 0;
        bool inString = false, escaped = false;
        for (var i = start; i < html.Length; i++)
        {
            var c = html[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"') inString = true;
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return html[start..(i + 1)];
        }
        throw new FormatException("The Phoenix listings were cut short.");
    }
}
