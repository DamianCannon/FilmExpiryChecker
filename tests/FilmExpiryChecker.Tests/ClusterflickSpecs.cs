using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Storage;

namespace FilmExpiryChecker.Tests;

/// <summary>The cinemas' listings from Clusterflick, with the Phoenix's own page behind it (#56, #57).</summary>
public sealed class ClusterflickSpecs : IDisposable
{
    private static readonly DateTimeOffset From = new(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Until = new(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string Picturehouse => Fixture.Read("cinemas/clusterflick-picturehouse-crouch-end.json");

    private static IReadOnlyList<Screening> Read(string json) => ClusterflickListings.Read(json, "Picturehouse", From, Until);

    // ── Reading a venue file (recorded, trimmed) ────────────────────────────────

    [Fact]
    public void Every_film_screening_is_read_and_talks_are_left_out()
    {
        var screenings = Read(Picturehouse);

        Assert.Equal(
            ["Tiddler", "A Talent for Murder", "A Talent for Murder", "Club Kid", "National Theatre Live: Golden Boy"],
            screenings.Select(s => s.Title));
        Assert.DoesNotContain(screenings, s => s.Title.Contains("Book Club"));
    }

    [Fact]
    public void A_screening_has_its_year_length_director_screen_link_and_London_time()
    {
        var murder = Read(Picturehouse).First(s => s.Title == "A Talent for Murder");

        Assert.Equal(("Picturehouse", 2026, 106, "Anton Corbijn", "Film"), (murder.Cinema, murder.Year, murder.RunningMinutes, murder.Director, murder.Kind));
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 11, 0, 0, TimeSpan.Zero), murder.Start);
        Assert.Equal("https://web.picturehouses.com/order/showtimes/024-83129/seats", murder.BookingUrl);
        Assert.Equal((1084409, new DateOnly(2026, 10, 23)), (murder.TmdbId, murder.Released));
    }

    [Fact]
    public void The_clean_title_is_used_and_the_cinemas_labels_become_short_notes()
    {
        var screenings = Read(Picturehouse);

        Assert.Equal(["Preview"], screenings.Single(s => s.Title == "Club Kid").NotesOrNone);
        Assert.Equal(["Parent and baby", "Toddler Time"], screenings.Single(s => s.Title == "Tiddler").NotesOrNone);
        Assert.Equal(["Silver Screen"], screenings.First(s => s.Title == "A Talent for Murder").NotesOrNone);
    }

    [Fact]
    public void A_long_note_without_a_label_is_left_out()
    {
        var json = Picturehouse.Replace("\"notes\": \"Preview\"", "\"notes\": \"Join us for an exclusive early look before anyone else in the country\"");

        Assert.Equal(["Preview"], Read(json).Single(s => s.Title == "Club Kid").NotesOrNone);
    }

    [Fact]
    public void Recorded_stage_shows_are_marked_as_stage()
    {
        Assert.Equal("Stage", Read(Picturehouse).Single(s => s.Title.StartsWith("National Theatre Live")).Kind);
    }

    [Fact]
    public void Without_TMDB_details_the_listed_title_is_kept_and_the_year_is_unknown()
    {
        var json = Picturehouse.Replace("\"title\": \"Club Kid\"", "\"title\": \"\"").Replace("\"releaseDate\": \"2026-11-04\"", "\"releaseDate\": \"\"");

        var club = Read(json).Single(s => s.Title.StartsWith("Club Kid"));

        Assert.Equal("Club Kid - Preview", club.Title);
        Assert.Null(club.Year);
    }

    [Fact]
    public void A_sold_out_showing_says_so()
    {
        var json = Picturehouse.Replace("\"soldOut\": false", "\"soldOut\": true");

        Assert.All(Read(json), s => Assert.Contains("Sold out", s.NotesOrNone));
    }

    [Fact]
    public void Times_are_London_time_in_summer()
    {
        // 3 Dec 2026 11:00 UTC moved to 3 Jun 2027 10:00 UTC, which is 11:00 in London.
        var json = Picturehouse.Replace("1796295600000", DateTimeOffset.Parse("2027-06-03T10:00:00Z").ToUnixTimeMilliseconds().ToString());

        var murder = ClusterflickListings.Read(json, "Picturehouse", From, From.AddYears(1)).Last(s => s.Title == "A Talent for Murder");

        Assert.Equal(new DateTimeOffset(2027, 6, 3, 11, 0, 0, TimeSpan.FromHours(1)), murder.Start);
        Assert.Equal((11, TimeSpan.FromHours(1)), (murder.Start.Hour, murder.Start.Offset));   // equality alone ignores the offset
    }

    [Fact]
    public void A_file_that_isnt_a_list_of_films_is_an_error()
    {
        Assert.Throws<FormatException>(() => Read("{\"error\":\"not found\"}"));
    }

    // ── All of them together ────────────────────────────────────────────────────

    [Fact]
    public void All_the_cinemas_are_read_from_Clusterflick()
    {
        var urls = CinemaListings.Nearby(new HttpClient())
            .Select(c => c is WithFallback ? "fallback" : ((ClusterflickListings)c).Url).ToList();

        Assert.Equal(["Phoenix", "ArtHouse", "Picturehouse", "Everyman", "Vue", "JW3"], CinemaListings.Nearby(new HttpClient()).Select(c => c.Cinema));
        Assert.Contains("https://clusterflick.com/datasets/venues/picturehouses.com-crouch-end.json", urls);
        Assert.Contains("https://clusterflick.com/datasets/venues/everymancinema.com-muswell-hill.json", urls);
        Assert.Contains("https://clusterflick.com/datasets/venues/myvue.com-north-finchley.json", urls);
        Assert.Contains("https://clusterflick.com/datasets/venues/jw3.org.uk.json", urls);
    }

    [Fact]
    public async Task If_Clusterflick_cant_be_read_the_Phoenix_comes_from_its_own_page()
    {
        var http = new FakeHttp(request => request.RequestUri!.Host == "clusterflick.com"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
            : FakeHttp.Html(Fixture.Read("cinemas/phoenix-home.html")));
        var phoenix = CinemaListings.Nearby(new HttpClient(http)).Single(c => c.Cinema == "Phoenix");

        var screenings = await phoenix.ReadAsync(From, From.AddDays(14));

        Assert.Contains(screenings, s => s.Title == "Fjord");
        Assert.Contains(http.RequestedUrls, u => u.Contains("clusterflick.com"));
    }

    [Fact]
    public async Task With_Clusterflick_down_the_other_cinemas_are_named_and_the_Phoenix_still_shows()
    {
        var http = new FakeHttp(request => request.RequestUri!.Host == "clusterflick.com"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
            : FakeHttp.Html(Fixture.Read("cinemas/phoenix-home.html")));
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);

        var week = await new CinemaListings(CinemaListings.Nearby(new HttpClient(http)), data, new FixedClock(From.AddHours(9))).ReadAsync();

        Assert.Equal(["ArtHouse", "Picturehouse", "Everyman", "Vue", "JW3"], week.Problems.Select(p => p.Cinema));
        Assert.All(week.Screenings, s => Assert.Equal("Phoenix", s.Cinema));
        Assert.NotEmpty(week.Screenings);
    }
}
