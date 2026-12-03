using System.Text;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Discover;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Running;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Tests;

/// <summary>Discover leaves out films the owner has seen (#111): by TMDb ID, else by title and year.</summary>
public sealed class DiscoverSeenSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly TempFolder _temp = new();

    private DataFolder Data => new(_temp.Path);

    public void Dispose() => _temp.Dispose();

    private static CatalogueFilm Film(string title, int? year, string? tmdb = null) =>
        new() { Id = "tm" + title.GetHashCode(), Title = title, Year = year, TmdbId = tmdb };

    private static bool Seen(CatalogueFilm film, params SeenFilm[] seen) => new SeenCheck(seen).HasSeen(film);

    // ── By TMDb ID ─────────────────────────────────────────────────────────────

    [Fact]
    public void A_TMDb_ID_match_counts_as_seen_even_when_the_titles_differ() =>
        Assert.True(Seen(Film("Wake Up Dead Man: A Knives Out Mystery", 2025, "812583"), new SeenFilm("Wake Up Dead Man", 2025, TmdbId: 812583)));

    // ── By title and year ──────────────────────────────────────────────────────

    [Fact]
    public void With_no_TMDb_ID_the_same_title_and_year_count_as_seen() =>
        Assert.True(Seen(Film("Paris, Texas", 1984), new SeenFilm("Paris, Texas", 1984)));

    [Fact]
    public void The_title_matches_whatever_its_case() =>
        Assert.True(Seen(Film("Paris, Texas", 1984), new SeenFilm("PARIS, TEXAS", 1984)));

    [Fact]
    public void The_title_matches_whatever_its_accents() =>
        Assert.True(Seen(Film("Amelie", 2001), new SeenFilm("Amélie", 2001)));

    [Fact]
    public void A_catalogue_film_with_a_TMDb_ID_matches_a_seen_film_from_the_export_by_title() =>
        Assert.True(Seen(Film("Paris, Texas", 1984, "655"), new SeenFilm("Paris, Texas", 1984)));

    [Fact]
    public void Dashes_and_non_breaking_spaces_in_the_title_do_not_matter() =>
        Assert.True(Seen(Film("Star Wars: Episode II - Attack of the Clones", 2002),
            new SeenFilm("Star Wars: Episode II \u2013\u00A0Attack of the Clones", 2002)));

    [Fact]
    public void A_hyphen_inside_a_word_does_not_matter() =>
        Assert.True(Seen(Film("K-Pop Demon Hunters", 2025), new SeenFilm("KPop Demon Hunters", 2025)));

    [Fact]
    public void A_year_one_out_counts_as_seen() =>
        Assert.True(Seen(Film("V for Vendetta", 2006), new SeenFilm("V for Vendetta", 2005)));

    [Fact]
    public void A_film_not_seen_is_not_counted_as_seen() =>
        Assert.False(Seen(Film("Paris, Texas", 1984), new SeenFilm("Wings of Desire", 1987)));

    // ── Sad paths: not the same film ───────────────────────────────────────────

    [Fact]
    public void The_same_title_from_another_year_is_not_seen() =>
        Assert.False(Seen(Film("Nosferatu", 2024), new SeenFilm("Nosferatu", 1922)));

    [Fact]
    public void The_same_title_two_years_out_is_not_seen() =>
        Assert.False(Seen(Film("Alice", 1988), new SeenFilm("Alice", 1990)));

    [Fact]
    public void A_year_one_out_is_not_seen_when_the_catalogue_has_the_seen_film_itself()
    {
        var catalogue = new Catalogue { Films = { Film("Prey", 2021), Film("Prey", 2022) } };

        var left = StillToSee.From(catalogue, [new SeenFilm("Prey", 2022)]);

        Assert.Equal(new int?[] { 2021 }, left.Select(f => f.Year));
    }

    [Fact]
    public void The_same_title_and_year_with_different_TMDb_IDs_is_not_seen() =>
        Assert.False(Seen(Film("The Beast", 2023, "1"), new SeenFilm("The Beast", 2023, TmdbId: 2)));

    [Fact]
    public void A_film_with_no_year_is_not_matched_by_title() =>
        Assert.False(Seen(Film("Nosferatu", null), new SeenFilm("Nosferatu", null)));

    // ── Still to see ───────────────────────────────────────────────────────────

    [Fact]
    public void Only_films_not_seen_are_left_to_see()
    {
        var catalogue = new Catalogue { Films = { Film("Paris, Texas", 1984), Film("Wings of Desire", 1987) } };

        var left = StillToSee.From(catalogue, [new SeenFilm("Paris, Texas", 1984)]);

        Assert.Equal(new[] { "Wings of Desire" }, left.Select(f => f.Title));
    }

    [Fact]
    public async Task A_film_seen_since_the_catalogue_was_fetched_drops_out_after_the_next_refresh()
    {
        new CatalogueStore(Data).Save(new Catalogue { Films = { Film("Stripes", 1981, "10890"), Film("Paris, Texas", 1984) } });
        Assert.Contains("Stripes", StillToSee.In(Data).Select(f => f.Title));
        var http = FakeSites.Create((request, _, _) => request.RequestUri!.AbsolutePath == "/example-user/rss/"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(Fixture.Read("letterboxd-rss.xml"), Encoding.UTF8, "application/rss+xml") }
            : null);
        var settings = new AppSettings { Letterboxd = { Username = "example-user" }, JustWatch = { Region = "GB", MyServices = { "8" } } };

        await new CheckRunner(new HttpClient(http), Data, time: new FixedClock(Now, instantWaits: true)).RunAsync(settings);

        Assert.Equal(new[] { "Paris, Texas" }, StillToSee.In(Data).Select(f => f.Title));
    }
}

