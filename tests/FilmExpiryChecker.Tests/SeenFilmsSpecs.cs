using System.IO.Compression;
using System.Text;
using Bunit;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Running;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Components.Pages;
using FilmExpiryChecker.Web.Cinemas;
using FilmExpiryChecker.Web.Refresh;
using FilmExpiryChecker.Web.Settings;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilmExpiryChecker.Tests;

/// <summary>The films the owner has seen, from the Letterboxd export and RSS feed (#54).</summary>
public sealed class SeenFilmsSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();
    private readonly BunitContext _context = new();

    public void Dispose()
    {
        _context.Dispose();
        _temp.Dispose();
    }

    private DataFolder Data
    {
        get
        {
            var data = new DataFolder(_temp.Path);
            data.Prepare([]);
            return data;
        }
    }

    /// <summary>watched.csv as Letterboxd's export lays it out.</summary>
    private const string WatchedCsv = """
        Date,Name,Year,Letterboxd URI
        2014-02-01,Stripes,1981,https://boxd.it/1yHa
        2015-06-12,"Crouching Tiger, Hidden Dragon",2000,https://boxd.it/1Zxa
        2016-03-03,Nosferatu,1922,https://boxd.it/2bfW
        """;

    private static MemoryStream ExportZip(string username = "example-user")
    {
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
            Add("profile.csv", $"Date Joined,Username,Given Name\n2012-01-01,{username},Example\n");
            Add("watched.csv", WatchedCsv);
            Add("reviews.csv", "Date,Name,Year,Review\n");
        }
        bytes.Position = 0;
        return bytes;
    }

    // ── The RSS feed (recorded, trimmed) ────────────────────────────────────────

    [Fact]
    public void The_feed_gives_each_film_logged_with_its_title_year_slug_and_TMDB_ID()
    {
        var films = LetterboxdFeed.Read(Fixture.Read("letterboxd-rss.xml"));

        Assert.Equal(
            [new SeenFilm("Stripes", 1981, "stripes", 10890), new SeenFilm("Knocked Up", 2007, "knocked-up", 4964), new SeenFilm("Nosferatu", 1922, "nosferatu", 653)],
            films);
    }

    // ── The export ──────────────────────────────────────────────────────────────

    [Fact]
    public void The_export_ZIP_gives_every_film_watched_and_whose_it_is()
    {
        var (films, username) = LetterboxdExport.Read(ExportZip(), "letterboxd-example-user-2026-11-29.zip");

        Assert.Equal(["Stripes", "Crouching Tiger, Hidden Dragon", "Nosferatu"], films.Select(f => f.Title));
        Assert.Equal(2000, films[1].Year);
        Assert.Equal("example-user", username);
    }

    [Fact]
    public void Its_watched_csv_on_its_own_is_read_too()
    {
        var (films, username) = LetterboxdExport.Read(new MemoryStream(Encoding.UTF8.GetBytes(WatchedCsv)), "watched.csv");

        Assert.Equal(3, films.Count);
        Assert.Null(username);
    }

    [Fact]
    public void A_ZIP_that_isnt_the_export_is_refused_with_a_reason()
    {
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true)) zip.CreateEntry("holiday.jpg");
        bytes.Position = 0;

        var error = Assert.Throws<InvalidDataException>(() => LetterboxdExport.Read(bytes, "photos.zip"));
        Assert.Contains("no watched.csv", error.Message);
    }

    // ── Kept and merged ─────────────────────────────────────────────────────────

    [Fact]
    public void Importing_again_merges_without_duplicates_and_the_feed_fills_in_slugs()
    {
        var store = new SeenFilmStore(Data);
        var films = LetterboxdExport.Read(ExportZip(), "export.zip").Films;

        var first = store.ImportExport(films, "example-user", Now);
        var again = store.ImportExport(films, "example-user", Now.AddDays(1));
        var fromFeed = store.AddFromFeed(LetterboxdFeed.Read(Fixture.Read("letterboxd-rss.xml")), "example-user", Now.AddDays(2));

        Assert.Equal((3, 0, 1), (first, again, fromFeed));   // only Knocked Up is new from the feed
        Assert.Equal(4, store.Films.Count);
        Assert.Equal("nosferatu", store.Films.Single(f => f.Title == "Nosferatu").Slug);
        Assert.Equal(Now.AddDays(1), store.ExportImportedAt);
    }

    [Fact]
    public void A_film_seen_is_known_whatever_the_punctuation()
    {
        var store = new SeenFilmStore(Data);
        store.ImportExport(LetterboxdExport.Read(ExportZip(), "export.zip").Films, "example-user", Now);

        var seen = store.Snapshot();
        Assert.True(seen.Has("CROUCHING TIGER HIDDEN DRAGON", 2000));
        Assert.False(seen.Has("Crouching Tiger, Hidden Dragon", 2001));
        Assert.False(seen.Has("Stripes II", 1981));
    }

    [Fact]
    public void Another_users_films_replace_the_list_rather_than_joining_it()
    {
        var store = new SeenFilmStore(Data);
        store.ImportExport([new SeenFilm("Stripes", 1981)], "example-user", Now);

        store.AddFromFeed([new SeenFilm("Heat", 1995)], "someone-else", Now);

        Assert.Equal(["Heat"], store.Films.Select(f => f.Title));
    }

    // ── In a refresh ────────────────────────────────────────────────────────────

    private static AppSettings Settings() => new() { Letterboxd = { Username = "example-user" }, JustWatch = { MyServices = { "8" } } };

    [Fact]
    public async Task A_refresh_adds_films_logged_lately_from_the_feed()
    {
        var http = FakeSites.Create((request, _, _) => request.RequestUri!.AbsolutePath == "/example-user/rss/"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(Fixture.Read("letterboxd-rss.xml"), Encoding.UTF8, "application/rss+xml") }
            : null);

        await new CheckRunner(new HttpClient(http), Data, time: new FixedClock(Now, instantWaits: true)).RunAsync(Settings());

        Assert.Equal(["Knocked Up", "Nosferatu", "Stripes"], new SeenFilmStore(Data).Films.Select(f => f.Title));
    }

    [Fact]
    public async Task A_feed_that_wont_load_leaves_the_list_as_it_was_and_the_refresh_succeeds()
    {
        var store = new SeenFilmStore(Data);
        store.ImportExport([new SeenFilm("Stripes", 1981)], "example-user", Now.AddDays(-3));
        var http = FakeSites.Create((request, _, _) => request.RequestUri!.AbsolutePath == "/example-user/rss/"
            ? throw new HttpRequestException("Connection reset.")
            : null);

        var result = await new CheckRunner(new HttpClient(http), Data, time: new FixedClock(Now, instantWaits: true)).RunAsync(Settings());

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        Assert.Equal(["Stripes"], store.Films.Select(f => f.Title));
        Assert.Null(store.FeedReadAt);
    }

    // ── In Settings ─────────────────────────────────────────────────────────────

    private IRenderedComponent<SeenFilmsImport> Section(string settingsUser = "example-user", CinemaService? cinemas = null)
    {
        var data = Data;
        var settings = SettingsStore.Load(data.SettingsFile);
        settings.Letterboxd.Username = settingsUser;
        SettingsStore.Save(data.SettingsFile, settings);
        _context.Services.AddSingleton(data);
        _context.Services.AddSingleton(new CurrentSettings(data));
        _context.Services.AddSingleton(cinemas ?? IdleCinemas.For(data));
        _context.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        return _context.Render<SeenFilmsImport>();
    }

    [Fact]
    public void Settings_imports_the_export_and_says_how_many_films_are_known_and_when()
    {
        var section = Section();
        Assert.StartsWith("None yet", section.Find(".seen-summary").TextContent);

        section.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary(ExportZip().ToArray(), "letterboxd-export.zip"));

        Assert.Equal("Imported 3 films seen (3 new). In cinemas is being updated.", section.Find(".notice").TextContent);
        Assert.Equal("3 films known (export imported 29 Nov 2026).", section.Find(".seen-summary").TextContent);
    }

    [Fact]
    public void Someone_elses_export_isnt_imported()
    {
        var section = Section(settingsUser: "the-owner");

        section.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary(ExportZip("a-friend").ToArray(), "export.zip"));

        Assert.Contains("That export is a-friend's", section.Find(".notice--error").TextContent);
        Assert.Empty(new SeenFilmStore(new DataFolder(_temp.Path)).Films);
    }

    [Fact]
    public async Task Importing_in_Settings_has_In_cinemas_sort_its_films_again_with_them()
    {
        var reads = 0;
        var data = Data;
        var cinemas = new CinemaService((_, _) =>
            {
                reads++;
                return Task.FromResult(new CinemaSuggestionsResult(new WorthSeeingResult([], [], [], [], []), []));
            },
            new CurrentSettings(data), new LatestResults(data), new FixedClock(Now), NullLogger<CinemaService>.Instance);
        await cinemas.ReadAsync();
        var section = Section(cinemas: cinemas);

        var reread = CinemaReads.Next(cinemas);
        section.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary(ExportZip().ToArray(), "letterboxd-export.zip"));
        await reread;

        Assert.Equal(2, reads);
    }
}