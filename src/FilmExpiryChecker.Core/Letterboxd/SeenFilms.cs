using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using CsvHelper;
using CsvHelper.Configuration;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Letterboxd;

/// <summary>A film the owner has logged as seen on Letterboxd (#54).</summary>
/// <param name="Slug">Its Letterboxd slug, when known (the RSS feed gives it; the export doesn't).</param>
/// <param name="TmdbId">Its TMDB ID, when known (from the RSS feed).</param>
public sealed record SeenFilm(string Title, int? Year, string? Slug = null, int? TmdbId = null)
{
    public string Key => $"{Titles.Normalise(Title)}|{Year}";
}

/// <summary>
/// The films seen, ready to check against (#77): by TMDB ID where both sides know it (the RSS feed and Clusterflick
/// do), which catches a film the cinema calls something else, and otherwise by title and year.
/// </summary>
public sealed class SeenList(IEnumerable<SeenFilm> films)
{
    private readonly HashSet<string> _keys = films.Select(f => f.Key).ToHashSet();
    private readonly HashSet<int> _tmdb = films.Where(f => f.TmdbId is not null).Select(f => f.TmdbId!.Value).ToHashSet();

    public bool Has(string title, int? year) => _keys.Contains(new SeenFilm(title, year).Key);

    public bool HasTmdb(int tmdbId) => _tmdb.Contains(tmdbId);
}

/// <summary>Reads films seen from the public RSS feed: the latest diary entries, with list entries skipped.</summary>
public static class LetterboxdFeed
{
    private static readonly XNamespace Letterboxd = "https://letterboxd.com";
    private static readonly XNamespace Tmdb = "https://themoviedb.org";

    public static List<SeenFilm> Read(string xml) =>
        XDocument.Parse(xml).Descendants("item")
            .Where(item => item.Element(Letterboxd + "filmTitle") is not null)
            .Select(item => new SeenFilm(
                item.Element(Letterboxd + "filmTitle")!.Value,
                int.TryParse(item.Element(Letterboxd + "filmYear")?.Value, out var year) ? year : null,
                SlugOf(item.Element("link")?.Value),
                int.TryParse(item.Element(Tmdb + "movieId")?.Value, out var tmdb) ? tmdb : null))
            .ToList();

    /// <summary>"https://letterboxd.com/user/film/nosferatu/1/" → "nosferatu" (a rewatch has a number after it).</summary>
    private static string? SlugOf(string? link)
    {
        if (link is null) return null;
        var parts = new Uri(link).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var film = Array.IndexOf(parts, "film");
        return film >= 0 && film + 1 < parts.Length ? parts[film + 1] : null;
    }
}

/// <summary>Reads films seen from the Letterboxd data export: the ZIP, or the <c>watched.csv</c> from it.</summary>
public static class LetterboxdExport
{
    /// <summary>The films in watched.csv (columns Date, Name, Year, Letterboxd URI), and the username from
    /// profile.csv when the ZIP has it. Throws <see cref="InvalidDataException"/> for a file that isn't either.</summary>
    public static (List<SeenFilm> Films, string? Username) Read(Stream stream, string fileName)
    {
        if (!fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return (Watched(stream), null);

        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var watched = zip.Entries.FirstOrDefault(e => e.FullName.Equals("watched.csv", StringComparison.OrdinalIgnoreCase))
                      ?? throw new InvalidDataException("That ZIP has no watched.csv in it: is it the Letterboxd export?");
        string? username = null;
        if (zip.Entries.FirstOrDefault(e => e.FullName.Equals("profile.csv", StringComparison.OrdinalIgnoreCase)) is { } profile)
        {
            using var reader = new CsvReader(new StreamReader(profile.Open()), Config);
            if (reader.Read() && reader.ReadHeader() && reader.Read())
                username = reader.TryGetField<string>("Username", out var name) ? name : null;
        }
        using var films = watched.Open();
        return (Watched(films), username);
    }

    private static readonly CsvConfiguration Config = new(CultureInfo.InvariantCulture) { MissingFieldFound = null, HeaderValidated = null };

    private static List<SeenFilm> Watched(Stream stream)
    {
        using var reader = new CsvReader(new StreamReader(stream), Config);
        if (!reader.Read() || !reader.ReadHeader() || !reader.HeaderRecord!.Contains("Name"))
            throw new InvalidDataException("That isn't Letterboxd's watched.csv: it has no Name column.");
        var films = new List<SeenFilm>();
        while (reader.Read())
        {
            var name = reader.GetField("Name");
            if (string.IsNullOrWhiteSpace(name)) continue;
            films.Add(new SeenFilm(name, int.TryParse(reader.GetField("Year"), out var year) ? year : null));
        }
        return films;
    }
}

/// <summary>
/// Every film the owner has seen, merged from the export and the RSS feed, kept in the data folder (#54). A film
/// is never dropped because a later source doesn't have it; a different Letterboxd user starts a new list.
/// </summary>
public sealed class SeenFilmStore(DataFolder data)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private sealed class Saved
    {
        public string Username { get; set; } = "";
        public DateTimeOffset? ExportImportedAt { get; set; }
        public DateTimeOffset? FeedReadAt { get; set; }
        public List<SeenFilm> Films { get; set; } = new();
    }

    private string Path => data.SeenFilmsFile;

    private Saved Load()
    {
        SafeFile.DiscardLeftover(Path);
        if (!File.Exists(Path)) return new Saved();
        try
        {
            return JsonSerializer.Deserialize<Saved>(File.ReadAllText(Path), Json) ?? new Saved();
        }
        catch (JsonException)
        {
            return new Saved();
        }
    }

    public IReadOnlyList<SeenFilm> Films => Load().Films;

    public DateTimeOffset? ExportImportedAt => Load().ExportImportedAt;

    public DateTimeOffset? FeedReadAt => Load().FeedReadAt;

    /// <summary>Whether a film with this title and year has been seen (titles compared as <see cref="Titles"/> does).</summary>
    public bool HasSeen(string title, int? year) => Load().Films.Any(f => f.Key == new SeenFilm(title, year).Key);

    /// <summary>The films seen as they are now, read once, for checking many films against.</summary>
    public SeenList Snapshot() => new(Load().Films);

    /// <summary>Adds films from the export. Returns how many were new.</summary>
    public int ImportExport(IEnumerable<SeenFilm> films, string username, DateTimeOffset now) =>
        Merge(films, username, now, (saved, at) => saved.ExportImportedAt = at);

    /// <summary>Adds films from the RSS feed. Returns how many were new.</summary>
    public int AddFromFeed(IEnumerable<SeenFilm> films, string username, DateTimeOffset now) =>
        Merge(films, username, now, (saved, at) => saved.FeedReadAt = at);

    private int Merge(IEnumerable<SeenFilm> films, string username, DateTimeOffset now, Action<Saved, DateTimeOffset> stamp)
    {
        var saved = Load();
        if (!string.Equals(saved.Username, username, StringComparison.OrdinalIgnoreCase) && saved.Username.Length > 0)
            saved = new Saved();   // someone else's films aren't the owner's
        saved.Username = username;

        var byKey = saved.Films.ToDictionary(f => f.Key);
        var added = 0;
        foreach (var film in films)
        {
            if (byKey.TryGetValue(film.Key, out var known))
                // Known already: keep it, filling in what the new source adds (the feed knows slugs and TMDB IDs).
                byKey[film.Key] = known with { Slug = known.Slug ?? film.Slug, TmdbId = known.TmdbId ?? film.TmdbId };
            else
            {
                byKey[film.Key] = film;
                added++;
            }
        }
        saved.Films = byKey.Values.OrderBy(f => f.Title, StringComparer.OrdinalIgnoreCase).ToList();
        stamp(saved, now);
        SafeFile.WriteAllText(Path, JsonSerializer.Serialize(saved, Json));
        return added;
    }
}
