using System.Text.Json;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.JustWatch;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Settings;
using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Tests;

/// <summary>One way to load and save the data folder's files, read less often (#83).</summary>
public sealed class StorageSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();
    private readonly DataFolder _data;

    public StorageSpecs()
    {
        _data = new DataFolder(_temp.Path);
        _data.Prepare([]);
    }

    public void Dispose() => _temp.Dispose();

    private const string HalfWritten = """{"made-up-film-1":{"ImdbId":"tt00""";

    private static void Corrupt(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, HalfWritten);
    }

    // ── A file that can't be read ───────────────────────────────────────────────

    [Fact]
    public void A_half_written_film_page_cache_starts_afresh_and_says_so_once()
    {
        Corrupt(_data.FilmPageCacheFile);
        var log = new LogLines();

        var cache = new FilmPageCache(_data, log);

        Assert.Equal(0, cache.Count);
        Assert.Equal(1, log.Count(LogLevel.Warning, "letterboxd-film-pages.json couldn't be read"));
    }

    [Fact]
    public void A_half_written_JustWatch_cache_starts_afresh_and_says_so_once()
    {
        Corrupt(_data.JustWatchCacheFile);
        var log = new LogLines();

        var cache = new JustWatchCache(_data.JustWatchCacheFile, 7, log.CreateLogger("x"));

        Assert.Equal(0, cache.Count);
        Assert.Equal(1, log.Count(LogLevel.Warning, "couldn't be read"));
    }

    [Fact]
    public async Task A_half_written_cinemas_listings_are_read_again_and_it_says_so_once()
    {
        Corrupt(Path.Combine(_data.CacheFolder, "cinemas", "phoenix.json"));
        var log = new LogLines();
        var cinema = new ListedCinema(new Screening("Phoenix", "Chinatown", 1974, Now.AddDays(1), null));

        var week = await new CinemaListings([cinema], _data, new FixedClock(Now), log).ReadAsync();

        Assert.Equal(["Chinatown"], week.Screenings.Select(s => s.Title));
        Assert.Equal(1, cinema.Reads);
        Assert.Equal(1, log.Count(LogLevel.Warning, "phoenix.json couldn't be read"));
    }

    [Fact]
    public void A_half_written_seen_films_file_starts_afresh_and_says_so_once()
    {
        Corrupt(_data.SeenFilmsFile);
        var log = new LogLines();

        Assert.Empty(new SeenFilmStore(_data, log).Films);
        Assert.Equal(1, log.Count(LogLevel.Warning, "couldn't be read"));
    }

    [Fact]
    public async Task A_half_written_cinema_film_details_file_starts_afresh_and_says_so_once()
    {
        Corrupt(Path.Combine(_data.CacheFolder, "cinema-films.json"));
        var log = new LogLines();
        var http = new HttpClient(new FakeHttp(_ => FakeHttp.NotFound()));
        var lookup = new FilmDetailsLookup(new LetterboxdScraper(http, "", time: InstantWaits.Instance),
            new JustWatchClient(http, "GB", new JustWatchCache(_temp.File("jw.json"), 7), time: InstantWaits.Instance), _data, new FixedClock(Now), log);
        var film = WorthSeeing.Films([new Screening("Phoenix", "Secret Screening", null, Now.AddDays(1), null)])[0];

        var films = await lookup.AddDetailsAsync([film]);

        Assert.Null(Assert.Single(films).Details);
        Assert.Equal(1, log.Count(LogLevel.Warning, "cinema-films.json couldn't be read"));
    }

    [Fact]
    public void A_write_cut_off_part_way_is_thrown_away_and_the_last_whole_file_kept()
    {
        new SeenFilmStore(_data).ImportExport([new SeenFilm("Chinatown", 1974)], "example-user", Now);
        File.WriteAllText(SafeFile.PartPath(_data.SeenFilmsFile), HalfWritten);   // a later save, cut off

        var films = new SeenFilmStore(_data).Films;

        Assert.Equal(["Chinatown"], films.Select(f => f.Title));
        Assert.False(File.Exists(SafeFile.PartPath(_data.SeenFilmsFile)));
    }

    // ── The two Letterboxd caches become one ────────────────────────────────────

    [Fact]
    public void The_old_IMDb_ID_and_ratings_files_are_carried_into_the_film_page_cache()
    {
        File.WriteAllText(_data.ImdbCacheFile, """{"chinatown":"tt0071315","no-imdb":null,"never-rated":"tt0000001"}""");
        File.WriteAllText(_data.RatingCacheFile, JsonSerializer.Serialize(new Dictionary<string, CachedRating>
        {
            ["chinatown"] = new(4.3, 120000, Now.AddDays(-3)),
            ["no-imdb"] = new(3.1, 50, Now.AddDays(-40)),
        }));

        var cache = new FilmPageCache(_data);

        Assert.True(cache.TryGetImdbId("chinatown", out var chinatown) && chinatown == "tt0071315");
        Assert.True(cache.TryGetImdbId("no-imdb", out var none) && none is null);        // "no IMDb ID" is remembered too
        Assert.Equal(4.3, cache.Rating("chinatown")?.Rating);
        Assert.False(cache.IsRatingDue("chinatown", Now));
        Assert.True(cache.IsRatingDue("no-imdb", Now));                                // read 40 days ago
        Assert.True(cache.IsRatingDue("never-rated", Now));
    }

    [Fact]
    public void Once_carried_over_the_film_page_cache_is_its_own_file()
    {
        File.WriteAllText(_data.ImdbCacheFile, """{"chinatown":"tt0071315"}""");
        new FilmPageCache(_data).SaveIfChanged();
        File.WriteAllText(_data.ImdbCacheFile, """{"chinatown":"tt9999999"}""");   // the old file, changed after

        Assert.True(new FilmPageCache(_data).TryGetImdbId("chinatown", out var id) && id == "tt0071315");
    }

    // ── Settings, kept in memory ────────────────────────────────────────────────

    [Fact]
    public void Settings_edited_on_disk_by_hand_are_picked_up()
    {
        var current = new CurrentSettings(_data);
        Assert.Equal("", current.Load().Letterboxd.Username);

        var edited = new AppSettings { Letterboxd = { Username = "edited-by-hand" } };
        File.WriteAllText(_data.SettingsFile, JsonSerializer.Serialize(edited, new JsonSerializerOptions { WriteIndented = true }));

        Assert.Equal("edited-by-hand", current.Load().Letterboxd.Username);
    }

    [Fact]
    public void Settings_that_havent_changed_arent_read_again()
    {
        var current = new CurrentSettings(_data);
        var saved = current.Load();
        saved.Letterboxd.Username = "example-user";
        current.Save(saved);
        current.Load();

        // Locked so it can't be read: answered from memory all the same.
        using (new FileStream(_data.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal("example-user", current.Load().Letterboxd.Username);
            Assert.Null(current.Problem);
        }
    }

    [Fact]
    public void Each_load_is_a_copy_so_editing_one_changes_nothing_saved()
    {
        var current = new CurrentSettings(_data);

        current.Load().Letterboxd.Username = "scribbled";

        Assert.Equal("", current.Load().Letterboxd.Username);
    }

    // ── Films seen, read once ───────────────────────────────────────────────────

    [Fact]
    public void A_seen_list_of_3000_films_is_checked_against_100_cinema_films_from_one_read()
    {
        new SeenFilmStore(_data).ImportExport(Enumerable.Range(1, 3000).Select(i => new SeenFilm($"Seen Film {i}", 1990 + i % 30)), "example-user", Now);
        var showings = Enumerable.Range(1, 100).Select(i => new Screening("Phoenix", i % 2 == 0 ? $"Seen Film {i}" : $"Unseen Film {i}", 1990 + i % 30, Now.AddDays(1), null));

        var seen = new SeenFilmStore(_data).Snapshot();
        WorthSeeingResult result;
        using (new FileStream(_data.SeenFilmsFile, FileMode.Open, FileAccess.Read, FileShare.None))   // no more reads possible
            result = WorthSeeing.Sort(WorthSeeing.Films(showings), seen.Has, 12, seen.HasTmdb);

        Assert.Equal((50, 50), (result.Seen.Count, result.Worth.Count));
    }
}
