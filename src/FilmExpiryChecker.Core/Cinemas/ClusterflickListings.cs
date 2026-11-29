using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FilmExpiryChecker.Cinemas;

/// <summary>
/// A cinema's listings from Clusterflick (clusterflick.com), a free, open London cinema aggregator: one JSON file per
/// venue, refreshed several times a day (#56, #57; the owner's choice, 29 Nov 2026). The data is CC BY 4.0, so the
/// In cinemas page credits Clusterflick. See docs/cinema-listings.md.
/// </summary>
public sealed class ClusterflickListings(HttpClient http, string cinema, string venueId) : ICinemaListings
{
    public const string Credit = "Listings from Clusterflick (clusterflick.com), CC BY 4.0.";

    /// <summary>The owner's cinemas: short name, Clusterflick venue ID, and full name and address (from Clusterflick's
    /// venue index, for calendar events, #89).</summary>
    public static readonly IReadOnlyList<(string Cinema, string VenueId, string Place)> Venues =
    [
        ("Phoenix", "phoenixcinema.co.uk", "Phoenix Cinema, 52 High Road, London N2 9PJ"),
        ("ArtHouse", "arthousecrouchend.co.uk", "ArtHouse Crouch End, 159A Tottenham Lane, London N8 9BT"),
        ("Picturehouse", "picturehouses.com-crouch-end", "Crouch End Picturehouse, 165 Tottenham Lane, London N8 9BY"),
        ("Everyman", "everymancinema.com-muswell-hill", "Everyman Muswell Hill, Fortis Green Road, London N10 3HP"),
        ("Vue", "myvue.com-north-finchley", "Vue North Finchley, Great North Leisure Park, Chaplin Square, London N12 0GL"),
        ("JW3", "jw3.org.uk", "JW3, 341-351 Finchley Road, London NW3 6ET"),
    ];

    /// <summary>A cinema's full name and address, or just its name if it isn't one of the owner's.</summary>
    public static string PlaceOf(string cinema) => Venues.FirstOrDefault(v => v.Cinema == cinema).Place ?? cinema;

    /// <summary>Films and programmes of films; talks and TV aren't.</summary>
    private static readonly HashSet<string> FilmCategories = new(StringComparer.OrdinalIgnoreCase) { "movie", "multiple-movies", "shorts" };

    /// <summary>Recorded stage shows, which Clusterflick lists as films.</summary>
    private static readonly Regex Stage = new(@"^(Met Opera|MET Opera|National Theatre Live|NT Live|Royal Ballet|RBO\b|Bolshoi|Exhibition on Screen)", RegexOptions.IgnoreCase);

    public string Cinema => cinema;

    public string Url => $"https://clusterflick.com/datasets/venues/{venueId}.json";

    public async Task<IReadOnlyList<Screening>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default)
    {
        using var response = await http.GetAsync(Url, ct);
        response.EnsureSuccessStatusCode();
        return Read(await response.Content.ReadAsStringAsync(ct), cinema, from, until);
    }

    public static IReadOnlyList<Screening> Read(string json, string cinema, DateTimeOffset from, DateTimeOffset until)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new FormatException("Clusterflick's venue file isn't a list of films any more.");
        var screenings = new List<Screening>();
        foreach (var film in doc.RootElement.EnumerateArray())
        {
            if (!FilmCategories.Contains(Text(film, "category"))) continue;
            var listed = Text(film, "title");
            var tmdb = film.TryGetProperty("themoviedb", out var t) && t.ValueKind == JsonValueKind.Object ? t : (JsonElement?)null;
            var title = tmdb is { } m && Text(m, "title") is { Length: > 0 } clean ? clean : listed;
            DateOnly? released = tmdb is { } r && DateOnly.TryParse(Text(r, "releaseDate"), CultureInfo.InvariantCulture, out var date) ? date : null;
            int? year = released?.Year;
            int? tmdbId = tmdb is { } i && i.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt32() : null;
            var overview = film.TryGetProperty("overview", out var o) && o.ValueKind == JsonValueKind.Object ? o : (JsonElement?)null;
            int? minutes = overview is { } ov && ov.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? (int)(d.GetInt64() / 60000) : null;
            var director = overview is { } od && od.TryGetProperty("directors", out var ds) && ds.ValueKind == JsonValueKind.Array && ds.GetArrayLength() > 0
                ? string.Join(", ", ds.EnumerateArray().Select(x => x.GetString())) : null;
            var kind = Stage.IsMatch(listed) ? "Stage" : "Film";

            foreach (var p in film.GetProperty("performances").EnumerateArray())
            {
                var start = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(p.GetProperty("time").GetInt64()), LondonTime.Zone);
                if (start < from || start >= until) continue;
                screenings.Add(new Screening(cinema, title, year, start, Text(p, "bookingUrl") is { Length: > 0 } book ? book : null,
                    kind, NotesOf(p), minutes, director, tmdbId, released));
            }
        }
        return screenings.OrderBy(s => s.Start).ToList();
    }

    private static readonly (string Group, string Flag, string Note)[] Flags =
    [
        ("accessibility", "hardOfHearing", "Subtitled"),
        ("accessibility", "audioDescription", "Audio described"),
        ("accessibility", "relaxed", "Relaxed"),
        ("accessibility", "babyFriendly", "Parent and baby"),
        ("occasions", "preview", "Preview"),
        ("status", "soldOut", "Sold out"),
    ];

    private static List<string> NotesOf(JsonElement p)
    {
        var notes = Flags.Where(f => p.TryGetProperty(f.Group, out var g) && g.ValueKind == JsonValueKind.Object
                                     && g.TryGetProperty(f.Flag, out var v) && v.ValueKind == JsonValueKind.True)
                         .Select(f => f.Note).ToList();
        // The cinema's own note: its label only ("Silver Screen: Over-60s enjoy…" → "Silver Screen"), never a sales line.
        var label = Text(p, "notes").Split('\n', ':')[0].Trim();
        if (label.Length is > 0 and <= 30 && !notes.Contains(label, StringComparer.OrdinalIgnoreCase)) notes.Add(label);
        return notes;
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
}

/// <summary>Reads one source, and another if the first can't be read: Clusterflick first, the cinema's own page after.</summary>
public sealed class WithFallback(ICinemaListings first, ICinemaListings then) : ICinemaListings
{
    public string Cinema => first.Cinema;

    public async Task<IReadOnlyList<Screening>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default)
    {
        try
        {
            return await first.ReadAsync(from, until, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return await then.ReadAsync(from, until, ct);
        }
    }
}
