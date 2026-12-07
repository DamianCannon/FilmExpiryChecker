using Bunit;
using FilmExpiryChecker.Cinemas;
using FilmExpiryChecker.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace FilmExpiryChecker.Tests;

/// <summary>Cinema listings: the common shape, Phoenix first, and one cinema failing on its own (#56).</summary>
public sealed class CinemaListingsSpecs : IDisposable
{
    private static readonly DateTimeOffset Sunday = new(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string PhoenixPage => Fixture.Read("cinemas/phoenix-home.html");

    // ── Phoenix, from its recorded page ─────────────────────────────────────────

    [Fact]
    public void Every_film_screening_is_read_and_stage_streams_are_left_out()
    {
        var screenings = PhoenixListings.Read(PhoenixPage, Sunday, Sunday.AddDays(14));

        Assert.Equal(
            ["Fjord 29/11 13:00", "La Bola Negra 29/11 16:10", "La Bola Negra 30/11 14:00", "Fjord 30/11 19:30", "Fjord 01/12 13:45", "La Bola Negra 02/12 16:00"],
            screenings.Select(s => $"{s.Title} {s.Start:dd/MM HH:mm}"));
        Assert.DoesNotContain(screenings, s => s.Title.Contains("Carmen"));
    }

    [Fact]
    public void A_screening_has_its_year_length_director_booking_link_and_winter_time()
    {
        var fjord = PhoenixListings.Read(PhoenixPage, Sunday, Sunday.AddDays(14)).First(s => s.Title == "Fjord" && s.Start.Day == 30);

        Assert.Equal(("Phoenix", 2026, 146, "Cristian Mungiu", "Film"), (fjord.Cinema, fjord.Year, fjord.RunningMinutes, fjord.Director, fjord.Kind));
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 19, 30, 0, TimeSpan.Zero), fjord.Start);
        Assert.Equal(TimeSpan.Zero, fjord.Start.Offset);
        Assert.StartsWith("https://www.phoenixcinema.co.uk/PhoenixCinemaLondon.dll/Booking?Booking=", fjord.BookingUrl);
    }

    [Fact]
    public void A_screenings_flags_become_notes()
    {
        // The recorded page's first showing, marked subtitled, with a Q&A, and sold out.
        var page = PhoenixPage;
        var first = page.IndexOf("\"IsSoldOut\":\"N\"", StringComparison.Ordinal);
        page = page[..first] + "\"IsSoldOut\":\"Y\"" + page[(first + 15)..];
        page = ReplaceFirst(ReplaceFirst(page, "\"QA\":\"N\"", "\"QA\":\"Y\""), "\"SU\":\"N\"", "\"SU\":\"Y\"");

        var screening = PhoenixListings.Read(page, Sunday, Sunday.AddDays(14))[0];

        Assert.Equal(["Subtitled", "Q&A", "Sold out"], screening.NotesOrNone);
    }

    private static string ReplaceFirst(string text, string from, string to)
    {
        var at = text.IndexOf(from, StringComparison.Ordinal);
        return text[..at] + to + text[(at + from.Length)..];
    }

    [Fact]
    public void Titles_are_read_as_words_not_HTML()
    {
        var page = ReplaceFirst(PhoenixPage, "\"Title\":\"Fjord\"", "\"Title\":\"Fjord &amp; Sons\"");

        Assert.Contains(PhoenixListings.Read(page, Sunday, Sunday.AddDays(14)), s => s.Title == "Fjord & Sons");
    }

    [Fact]
    public void Only_the_days_asked_for_are_read()
    {
        var mondayOnly = PhoenixListings.Read(PhoenixPage, new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(["La Bola Negra", "Fjord"], mondayOnly.Select(s => s.Title));
    }

    /// <summary>The recorded page with Fjord's first two showings moved to either side of a change of the clocks.</summary>
    private static string AroundTheClocksChange(string before, string after)
    {
        var page = PhoenixPage;
        var first = page.IndexOf("\"StartDate\":\"2026-11-29\"", StringComparison.Ordinal);
        page = page[..first] + $"\"StartDate\":\"{before}\"" + page[(first + 24)..];
        var second = page.IndexOf("\"StartDate\":\"2026-11-30\"", StringComparison.Ordinal);
        return page[..second] + $"\"StartDate\":\"{after}\"" + page[(second + 24)..];
    }

    [Fact]
    public void Times_are_London_time_either_side_of_the_clocks_going_forward()
    {
        var page = AroundTheClocksChange("2027-03-27", "2027-03-28");   // clocks go forward early on Sunday 28 March 2027

        var fjord = PhoenixListings.Read(page, new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 4, 1, 0, 0, 0, TimeSpan.Zero))
            .Where(s => s.Title == "Fjord").ToList();

        Assert.Equal(new DateTimeOffset(2027, 3, 27, 13, 0, 0, TimeSpan.Zero), fjord[0].Start);
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 19, 30, 0, TimeSpan.FromHours(1)), fjord[1].Start);
    }

    [Fact]
    public void Times_are_London_time_either_side_of_the_clocks_going_back()
    {
        var page = AroundTheClocksChange("2027-10-30", "2027-10-31");   // clocks go back early on Sunday 31 October 2027

        var fjord = PhoenixListings.Read(page, new DateTimeOffset(2027, 10, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 11, 1, 0, 0, 0, TimeSpan.Zero))
            .Where(s => s.Title == "Fjord").ToList();

        Assert.Equal(TimeSpan.FromHours(1), fjord[0].Start.Offset);
        Assert.Equal(new DateTimeOffset(2027, 10, 31, 19, 30, 0, TimeSpan.Zero), fjord[1].Start);
    }

    [Fact]
    public void A_page_without_its_listings_is_an_error_not_an_empty_week()
    {
        Assert.Throws<FormatException>(() => PhoenixListings.Read("<html><body>Down for maintenance</body></html>", Sunday, Sunday.AddDays(14)));
    }

    // ── All the cinemas together ────────────────────────────────────────────────

    private sealed class FakeCinema(string name, Func<IReadOnlyList<Screening>> read) : ICinemaListings
    {
        public int Reads { get; private set; }
        public string Cinema => name;

        public Task<IReadOnlyList<Screening>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default)
        {
            Reads++;
            return Task.FromResult(read());
        }
    }

    private static Screening At(string cinema, string title, int hoursAhead) => new(cinema, title, null, Sunday.AddHours(hoursAhead), null);

    private CinemaListings Listings(DateTimeOffset now, params ICinemaListings[] cinemas)
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        return new CinemaListings(cinemas, data, new FixedClock(now));
    }

    [Fact]
    public async Task One_cinema_failing_leaves_the_others_screenings_and_is_named()
    {
        var week = await Listings(Sunday,
            new FakeCinema("Phoenix", () => [At("Phoenix", "Fjord", 10)]),
            new FakeCinema("ArtHouse", () => throw new HttpRequestException("Connection reset.")),
            new FakeCinema("Vue", () => [At("Vue", "Wicked", 30)])).ReadAsync();

        Assert.Equal(["Fjord", "Wicked"], week.Screenings.Select(s => s.Title));
        Assert.Equal("ArtHouse: its website couldn't be reached.", Assert.Single(week.Problems).Reason);
    }

    [Fact]
    public async Task Listings_are_kept_for_a_day()
    {
        var phoenix = new FakeCinema("Phoenix", () => [At("Phoenix", "Fjord", 40)]);

        await Listings(Sunday, phoenix).ReadAsync();
        await Listings(Sunday.AddHours(23), phoenix).ReadAsync();
        await Listings(Sunday.AddHours(25), phoenix).ReadAsync();

        Assert.Equal(2, phoenix.Reads);
    }

    /// <summary>A copy kept as it was saved before #146: read at 06:45 over 14 days, with no "Until".</summary>
    private void KeepOldCopy(string file, DateTimeOffset readAt, string? until = null) =>
        WriteKept(file, $$"""{"ReadAt":"{{readAt:O}}","Screenings":[{"Cinema":"Phoenix","Title":"Fjord","Year":null,"Start":"{{Sunday.AddHours(40):O}}","BookingUrl":null}]{{(until is null ? "" : $",\"Until\":\"{until}\"")}}}""");

    private void WriteKept(string file, string json)
    {
        var folder = Path.Combine(new DataFolder(_temp.Path).CacheFolder, "cinemas");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, file), json);
    }

    [Fact]
    public async Task Listings_kept_from_before_the_window_grew_are_read_again_the_same_day()
    {
        // Read an hour ago over 14 days, before #146: kept as it is, Persona three weeks out would wait a day to show.
        KeepOldCopy("phoenix.json", Sunday.AddHours(-1));
        var phoenix = new FakeCinema("Phoenix", () => [At("Phoenix", "Fjord", 40), At("Phoenix", "Persona", 20 * 24)]);

        var week = await Listings(Sunday, phoenix).ReadAsync();

        Assert.Equal(1, phoenix.Reads);
        Assert.Equal(["Fjord", "Persona"], week.Screenings.Select(s => s.Title));
    }

    [Fact]
    public async Task Listings_kept_over_a_shorter_window_are_read_again_the_same_day()
    {
        KeepOldCopy("phoenix.json", Sunday.AddHours(-1), until: Sunday.AddHours(-1).AddDays(14).ToString("O"));
        var phoenix = new FakeCinema("Phoenix", () => [At("Phoenix", "Persona", 20 * 24)]);

        var week = await Listings(Sunday, phoenix).ReadAsync();

        Assert.Equal(1, phoenix.Reads);
        Assert.Equal(["Persona"], week.Screenings.Select(s => s.Title));
    }

    [Fact]
    public async Task Listings_kept_over_the_whole_window_still_wait_their_day()
    {
        KeepOldCopy("phoenix.json", Sunday.AddHours(-1), until: Sunday.AddHours(-1).AddDays(90).ToString("O"));
        var phoenix = new FakeCinema("Phoenix", () => [At("Phoenix", "Persona", 20 * 24)]);

        var week = await Listings(Sunday, phoenix).ReadAsync();

        Assert.Equal(0, phoenix.Reads);
        Assert.Equal(["Fjord"], week.Screenings.Select(s => s.Title));   // the kept copy
    }

    /// <summary>The page's service over the real listings, kept in the temp folder: what Refresh and the other reads do to them.</summary>
    private FilmExpiryChecker.Web.Cinemas.CinemaService Service(FakeCinema cinema)
    {
        var data = new DataFolder(_temp.Path);
        data.Prepare([]);
        return new FilmExpiryChecker.Web.Cinemas.CinemaService(
            async (_, ct) => new CinemaSuggestionsResult(new WorthSeeingResult(WorthSeeing.Films((await Listings(Sunday, cinema).ReadAsync(ct)).Screenings), [], [], [], []), []),
            new FilmExpiryChecker.Web.Settings.CurrentSettings(data), new FilmExpiryChecker.Web.Refresh.LatestResults(data), new FixedClock(Sunday),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<FilmExpiryChecker.Web.Cinemas.CinemaService>.Instance, data);
    }

    [Fact]
    public async Task Refresh_reads_every_cinema_again_even_with_todays_listings_kept()
    {
        KeepOldCopy("phoenix.json", Sunday.AddHours(-1), until: Sunday.AddHours(-1).AddDays(90).ToString("O"));
        var phoenix = new FakeCinema("Phoenix", () => [At("Phoenix", "Persona", 20 * 24)]);
        var service = Service(phoenix);

        await service.RefreshAsync();

        Assert.Equal(1, phoenix.Reads);
        Assert.Equal(["Persona"], service.Latest!.Films.Worth.Select(f => f.Title));
    }

    [Fact]
    public async Task The_pages_Refresh_button_reads_the_cinemas_again()
    {
        KeepOldCopy("phoenix.json", Sunday.AddHours(-1), until: Sunday.AddHours(-1).AddDays(90).ToString("O"));
        var phoenix = new FakeCinema("Phoenix", () => [At("Phoenix", "Persona", 20 * 24)]);
        var service = Service(phoenix);
        await service.ReadAsync();   // the page's first read: today's kept listings
        using var context = new Bunit.BunitContext();
        context.Services.AddSingleton(service);
        context.Services.AddSingleton(new FilmExpiryChecker.Web.Settings.CurrentSettings(new DataFolder(_temp.Path)));
        context.Services.AddSingleton<TimeProvider>(new FixedClock(Sunday));
        context.Renderer.SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", isInteractive: true));
        var page = context.Render<FilmExpiryChecker.Web.Components.Pages.Cinemas>();
        Assert.Equal(0, phoenix.Reads);

        page.Find(".refresh").Click();

        page.WaitForAssertion(() => Assert.Equal(1, phoenix.Reads));
        Assert.Equal("Refresh", page.Find(".refresh").TextContent.Trim());
    }

    [Fact]
    public async Task Other_forced_reads_still_use_todays_listings()
    {
        // A settings change or the daily refresh re-sorts; only Refresh goes back to the cinemas.
        KeepOldCopy("phoenix.json", Sunday.AddHours(-1), until: Sunday.AddHours(-1).AddDays(90).ToString("O"));
        var phoenix = new FakeCinema("Phoenix", () => [At("Phoenix", "Persona", 20 * 24)]);

        await Service(phoenix).ReadAsync(force: true);

        Assert.Equal(0, phoenix.Reads);
    }

    [Fact]
    public async Task Refresh_with_a_cinema_down_still_shows_its_last_listings()
    {
        KeepOldCopy("phoenix.json", Sunday.AddHours(-1), until: Sunday.AddHours(-1).AddDays(90).ToString("O"));
        var phoenix = new FakeCinema("Phoenix", () => throw new HttpRequestException("down"));
        var service = Service(phoenix);

        await service.RefreshAsync();

        Assert.Equal(["Fjord"], service.Latest!.Films.Worth.Select(f => f.Title));
    }

    [Fact]
    public async Task A_cinema_that_cant_be_read_today_shows_its_last_listings_and_says_so()
    {
        var up = true;
        var phoenix = new FakeCinema("Phoenix", () => up ? [At("Phoenix", "Fjord", 40)] : throw new FormatException("changed"));
        await Listings(Sunday, phoenix).ReadAsync();
        up = false;

        var week = await Listings(Sunday.AddDays(1).AddHours(1), phoenix).ReadAsync();

        Assert.Equal(["Fjord"], week.Screenings.Select(s => s.Title));
        Assert.Equal("Phoenix: its website has changed, so its listings couldn't be read; showing its listings as read on 29 Nov.",
            Assert.Single(week.Problems).Reason);
    }

    [Fact]
    public async Task Only_the_next_90_days_are_shown_and_nothing_already_started()
    {
        // Older films are planned months out (#146): three weeks and 89 days ahead are in; past 90 days isn't.
        var week = await Listings(Sunday, new FakeCinema("Phoenix", () =>
            [At("Phoenix", "Earlier", -2), At("Phoenix", "Soon", 2), At("Phoenix", "In three weeks", 21 * 24),
             At("Phoenix", "In 89 days", 89 * 24), At("Phoenix", "Past 90 days", 90 * 24 + 1)])).ReadAsync();

        Assert.Equal(["Soon", "In three weeks", "In 89 days"], week.Screenings.Select(s => s.Title));
    }
}
