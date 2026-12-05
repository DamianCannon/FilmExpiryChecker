using System.Net;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Discover;
using FilmExpiryChecker.Letterboxd;
using FilmExpiryChecker.Running;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Refresh;
using Microsoft.Extensions.DependencyInjection;

namespace FilmExpiryChecker.Tests;

/// <summary>Discover's Letterboxd ratings and trailers, read a batch at a time, best first (#110).</summary>
public sealed class DiscoverRatingsSpecs : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 20, 0, 0, TimeSpan.Zero);

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private DataFolder Data
    {
        get
        {
            var data = new DataFolder(_temp.Path);
            data.Prepare([]);
            return data;
        }
    }

    private static CatalogueFilm Film(string id, double? score, string? tmdb = null, string? imdb = null, int votes = 10_000) =>
        new() { Id = id, Title = id, Year = 2000, ImdbScore = score, ImdbVotes = votes, TmdbId = tmdb, ImdbId = imdb };

    private void SaveCatalogue(params CatalogueFilm[] films) =>
        new CatalogueStore(Data).Save(new Catalogue { FetchedAt = Now, Region = "GB", Services = ["8"], Films = films.ToList() });

    private static string TmdbUrl(string id) => $"https://letterboxd.com/tmdb/{id}/";

    /// <summary>Letterboxd answering each /tmdb/ address with Fight Club's page, unless <paramref name="answer"/> says otherwise.</summary>
    private static FakeHttp Letterboxd(Func<string, HttpResponseMessage?>? answer = null) =>
        new(request => answer?.Invoke(request.RequestUri!.ToString()) ?? FakeHttp.Html(Fixture.Read("letterboxd-film-fight-club.html")));

    private async Task<RatingBatch> Batch(FakeHttp network, int size = 25, DateTimeOffset? at = null, FilmPageCache? pages = null,
        IProgress<RunProgress>? progress = null) =>
        await new DiscoverRatings(new LetterboxdScraper(new HttpClient(network), "example-user"), Data, pages,
                new FixedClock(at ?? Now, instantWaits: true))
            .ReadBatchAsync(size, progress, CancellationToken.None);

    private Dictionary<string, LetterboxdFacts> Known => new LetterboxdFactsStore(Data).Load();

    // ── Reading a film page ────────────────────────────────────────────────────

    [Fact]
    public void A_film_page_gives_the_rating_the_tmdb_id_and_the_trailer_from_youtube_nocookie()
    {
        var page = FilmPage.Read(Fixture.Read("letterboxd-film-fight-club.html"));

        Assert.Equal("4.27 6404198 550 dfeUzm6KF4g tt0137523 fight-club",
            $"{page.Rating?.ToString(System.Globalization.CultureInfo.InvariantCulture)} {page.Ratings} {page.TmdbId} {page.TrailerId} {page.ImdbId} {page.Slug}");
    }

    [Fact]
    public void A_trailer_on_youtubes_usual_address_is_read_too() =>
        Assert.Equal("abc_DEF-123", FilmPage.Read("""<a href="https://www.youtube.com/embed/abc_DEF-123?rel=0">Trailer</a>""").TrailerId);

    [Fact]
    public void Letterboxds_own_youtube_channel_is_not_a_trailer() =>
        Assert.Null(FilmPage.Read("""<a href="https://www.youtube.com/letterboxdhq">YouTube</a>""").TrailerId);

    [Fact]
    public void A_page_with_no_trailer_still_gives_the_rating()
    {
        var page = FilmPage.Read(Fixture.Read("letterboxd-film-trouble-in-paradise.html"));

        Assert.Equal((4.12, (string?)null), (page.Rating!.Value, page.TrailerId));
    }

    // ── The queue ──────────────────────────────────────────────────────────────

    [Fact]
    public void The_queue_takes_the_highest_imdb_scores_first_and_stops_at_the_batch_size()
    {
        var films = new[] { Film("a", 6.1, "1"), Film("b", 8.4, "2"), Film("c", 7.2, "3"), Film("d", null, "4"), Film("e", 7.9, "5") };

        var next = RatingQueue.Next(films, new Dictionary<string, LetterboxdFacts>(), Now, 3);

        Assert.Equal("b e c", string.Join(" ", next.Select(f => f.Id)));
    }

    [Fact]
    public void On_the_same_score_the_film_with_more_votes_comes_first()
    {
        var films = new[] { Film("few", 8.0, "1", votes: 6_000), Film("many", 8.0, "2", votes: 900_000) };

        Assert.Equal("many", RatingQueue.Next(films, new Dictionary<string, LetterboxdFacts>(), Now, 1).Single().Id);
    }

    [Fact]
    public void A_film_with_neither_a_tmdb_nor_an_imdb_id_is_never_queued()
    {
        var films = new[] { Film("no-ids", 9.5), Film("imdb-only", 7.0, imdb: "tt0000001") };

        Assert.Equal("imdb-only", RatingQueue.Next(films, new Dictionary<string, LetterboxdFacts>(), Now, 25).Single().Id);
    }

    // ── Reading a page again once it's old (#132) ──────────────────────────────

    private static CatalogueFilm Released(string id, int year, double score = 8.0)
    {
        var film = Film(id, score, id[2..]);
        film.Year = year;
        return film;
    }

    /// <summary>A page read <paramref name="daysAgo"/> days before now.</summary>
    private static LetterboxdFacts ReadDaysAgo(int daysAgo, string slug = "old-slug", double rating = 3.0) =>
        new(Now.AddDays(-daysAgo), slug, rating, 1_000, "1");

    private static string Queued(IEnumerable<CatalogueFilm> films, Dictionary<string, LetterboxdFacts> known, int size = 25) =>
        string.Join(" ", RatingQueue.Next(films, known, Now, size).Select(f => f.Id));

    [Fact]
    public void A_film_from_last_year_is_read_again_after_30_days_not_before()
    {
        var films = new[] { Released("tm1", 2025), Released("tm2", 2025) };

        Assert.Equal("tm1", Queued(films, new() { ["tm1"] = ReadDaysAgo(31), ["tm2"] = ReadDaysAgo(29) }));
    }

    [Fact]
    public void An_older_film_is_read_again_after_180_days_not_before()
    {
        var films = new[] { Released("tm1", 2010), Released("tm2", 2010), Released("tm3", 2024) };

        // 2024 is older than last year: 31 days isn't enough for it.
        Assert.Equal("tm1", Queued(films, new() { ["tm1"] = ReadDaysAgo(181), ["tm2"] = ReadDaysAgo(179), ["tm3"] = ReadDaysAgo(31) }));
    }

    [Fact]
    public void Unread_films_come_first_and_room_left_goes_to_the_stalest()
    {
        var films = new[]
        {
            Released("tm1", 2000, 6.0), Released("tm2", 2000, 7.0), Released("tm3", 2000, 8.0),
            Released("tm4", 2000, 9.0), Released("tm5", 2000, 9.1), Released("tm6", 2000, 9.2),
        };
        var known = new Dictionary<string, LetterboxdFacts> { ["tm4"] = ReadDaysAgo(300), ["tm5"] = ReadDaysAgo(400), ["tm6"] = ReadDaysAgo(200) };

        Assert.Equal("tm3 tm2 tm1 tm5", Queued(films, known, size: 4));
    }

    [Fact]
    public async Task Reading_a_page_again_updates_its_rating_link_and_trailer()
    {
        SaveCatalogue(Released("tm550", 2000));
        new LetterboxdFactsStore(Data).Save(new() { ["tm550"] = ReadDaysAgo(200) });

        await Batch(Letterboxd());

        var facts = Known["tm550"];
        Assert.Equal("fight-club 4.27 dfeUzm6KF4g", $"{facts.Slug} {facts.Rating?.ToString(System.Globalization.CultureInfo.InvariantCulture)} {facts.TrailerId}");
    }

    [Fact]
    public async Task A_failed_read_again_keeps_the_old_rating_and_is_asked_again_the_next_day_not_before()
    {
        SaveCatalogue(Released("tm550", 2000));
        new LetterboxdFactsStore(Data).Save(new() { ["tm550"] = ReadDaysAgo(200) });
        await Batch(Letterboxd(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var rating = Known["tm550"].Rating;
        var soon = Letterboxd();
        await Batch(soon, at: Now.AddHours(23));
        var nextDay = Letterboxd();
        await Batch(nextDay, at: Now.AddDays(1));

        Assert.Equal((3.0, 0, 1), (rating, soon.RequestedUrls.Count, nextDay.RequestedUrls.Count));
    }

    [Fact]
    public async Task A_read_again_finding_no_page_keeps_the_old_rating_and_waits_its_full_age_again()
    {
        SaveCatalogue(Released("tm550", 2000));
        new LetterboxdFactsStore(Data).Save(new() { ["tm550"] = ReadDaysAgo(200) });
        await Batch(Letterboxd(_ => FakeHttp.NotFound()));
        var facts = Known["tm550"];
        var before = Letterboxd();
        await Batch(before, at: Now.AddDays(179));
        var after = Letterboxd();
        await Batch(after, at: Now.AddDays(180));

        Assert.Equal(("old-slug", 3.0, false, 0, 1), (facts.Slug, facts.Rating, facts.NoPage, before.RequestedUrls.Count, after.RequestedUrls.Count));
    }

    [Fact]
    public async Task Progress_counts_a_stale_film_as_done_and_reading_it_again_doesnt_count_it_twice()
    {
        SaveCatalogue(Released("tm550", 2000), Released("tm2", 2000));
        new LetterboxdFactsStore(Data).Save(new() { ["tm550"] = ReadDaysAgo(200) });
        var progress = new RecordedProgress<RunProgress>();

        await Batch(Letterboxd(), progress: progress);

        // tm2 unread, read first (1 of 2 → 2 of 2); then tm550 read again: still 2 of 2.
        Assert.Equal("1/2 2/2 2/2", string.Join(" ", progress.Reports.Select(p => $"{p.Done}/{p.Total}")));
    }

    [Fact]
    public async Task With_every_film_read_once_a_refresh_or_scheduled_batch_still_reads_a_stale_one()
    {
        SaveCatalogue(Released("tm550", 2000), Released("tm2", 2000));
        new LetterboxdFactsStore(Data).Save(new() { ["tm550"] = ReadDaysAgo(200), ["tm2"] = ReadDaysAgo(10, "fresh") });
        var network = Letterboxd();

        // The way the app's hourly batch and the command line's refresh both read Discover's ratings.
        var batch = await new CheckRunner(new HttpClient(network), Data, time: new FixedClock(Now, instantWaits: true)).ReadDiscoverRatingsAsync(Settings());

        Assert.Equal((TmdbUrl("550"), 1, 2, "fight-club"), (string.Join(" ", network.RequestedUrls), batch!.Read, batch.Done, Known["tm550"].Slug));
    }

    // ── A batch ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_batch_keeps_each_films_rating_tmdb_id_and_trailer()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"));

        await Batch(Letterboxd());

        var facts = Known["tm1"];
        Assert.Equal("4.27 550 dfeUzm6KF4g fight-club",
            $"{facts.Rating?.ToString(System.Globalization.CultureInfo.InvariantCulture)} {facts.TmdbId} {facts.TrailerId} {facts.Slug}");
    }

    [Fact]
    public async Task A_batch_asks_by_tmdb_id_and_by_imdb_id_where_there_is_no_tmdb_id()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"), Film("tm2", 8.0, imdb: "tt0137523"));
        var network = Letterboxd();

        await Batch(network);

        Assert.Equal(new[] { TmdbUrl("550"), "https://letterboxd.com/imdb/tt0137523/" }, network.RequestedUrls);
    }

    [Fact]
    public async Task A_batch_reads_no_more_than_its_size()
    {
        SaveCatalogue(Enumerable.Range(1, 10).Select(i => Film($"tm{i}", 5 + i / 10.0, $"{i}")).ToArray());
        var network = Letterboxd();

        await Batch(network, size: 4);

        Assert.Equal(new[] { TmdbUrl("10"), TmdbUrl("9"), TmdbUrl("8"), TmdbUrl("7") }, network.RequestedUrls);
    }

    [Fact]
    public async Task A_film_already_read_is_not_asked_again_within_its_age()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"));
        await Batch(Letterboxd());
        var network = Letterboxd();

        await Batch(network, at: Now.AddDays(60));

        Assert.Empty(network.RequestedUrls);
    }

    [Fact]
    public async Task A_film_letterboxd_has_no_page_for_is_marked_and_not_asked_again_within_30_days()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"));
        await Batch(Letterboxd(_ => FakeHttp.NotFound()));
        var network = Letterboxd();

        await Batch(network, at: Now.AddDays(29));

        Assert.Equal((true, 0), (Known["tm1"].NoPage, network.RequestedUrls.Count));
    }

    [Fact]
    public async Task Letterboxds_film_not_found_page_for_a_tmdb_id_counts_as_no_page()
    {
        SaveCatalogue(Film("tm1", 9.2, "1365737"));

        await Batch(Letterboxd(_ => FakeHttp.Html(Fixture.Read("letterboxd-tmdb-film-not-found.html"))));

        Assert.True(Known["tm1"].NoPage);
    }

    private static HttpResponseMessage? NotFoundByTmdb(string url) =>
        url.Contains("/tmdb/", StringComparison.Ordinal) ? FakeHttp.Html(Fixture.Read("letterboxd-tmdb-film-not-found.html")) : null;

    [Fact]
    public async Task A_film_letterboxd_cannot_find_by_tmdb_id_is_asked_for_by_imdb_id()
    {
        SaveCatalogue(Film("tm1", 9.2, "1365737", "tt33998607"));
        var network = Letterboxd(NotFoundByTmdb);

        await Batch(network);

        Assert.Equal(new[] { TmdbUrl("1365737"), "https://letterboxd.com/imdb/tt33998607/" }, network.RequestedUrls);
    }

    [Fact]
    public async Task A_film_found_by_imdb_id_after_its_tmdb_id_keeps_its_page_and_rating()
    {
        SaveCatalogue(Film("tm1", 9.2, "1365737", "tt33998607"));

        await Batch(Letterboxd(NotFoundByTmdb));

        var facts = Known["tm1"];
        Assert.Equal("fight-club 4.27 False", $"{facts.Slug} {facts.Rating?.ToString(System.Globalization.CultureInfo.InvariantCulture)} {facts.NoPage}");
    }

    [Fact]
    public async Task A_film_found_by_neither_id_is_no_page()
    {
        SaveCatalogue(Film("tm1", 9.2, "1365737", "tt33998607"));

        await Batch(Letterboxd(url => NotFoundByTmdb(url) ?? FakeHttp.NotFound()));

        Assert.True(Known["tm1"].NoPage);
    }

    [Fact]
    public async Task A_film_marked_no_page_by_tmdb_id_alone_is_asked_again_by_imdb_id_at_once()
    {
        SaveCatalogue(Film("tm1", 9.2, "1365737", "tt33998607"));
        new LetterboxdFactsStore(Data).Save(new() { ["tm1"] = new LetterboxdFacts(Now, NoPage: true) });   // saved before the IMDb fallback
        var network = Letterboxd(NotFoundByTmdb);

        await Batch(network, at: Now.AddDays(1));

        Assert.Equal("fight-club", Known["tm1"].Slug);
    }

    [Fact]
    public async Task A_film_found_by_neither_id_waits_30_days_like_any_with_no_page()
    {
        SaveCatalogue(Film("tm1", 9.2, "1365737", "tt33998607"));
        await Batch(Letterboxd(url => NotFoundByTmdb(url) ?? FakeHttp.NotFound()));
        var network = Letterboxd();

        await Batch(network, at: Now.AddDays(29));

        Assert.Empty(network.RequestedUrls);
    }

    [Fact]
    public async Task After_30_days_a_film_with_no_page_is_asked_again()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"));
        await Batch(Letterboxd(_ => FakeHttp.NotFound()));
        var network = Letterboxd();

        await Batch(network, at: Now.AddDays(30));

        Assert.Equal(new[] { TmdbUrl("550") }, network.RequestedUrls);
    }

    [Fact]
    public async Task Three_failures_in_a_row_stop_the_batch()
    {
        SaveCatalogue(Enumerable.Range(1, 10).Select(i => Film($"tm{i}", 5 + i / 10.0, $"{i}")).ToArray());
        var network = Letterboxd(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var batch = await Batch(network);

        Assert.Equal((3, true), (network.RequestedUrls.Count, batch.StoppedEarly));
    }

    [Fact]
    public async Task Pages_letterboxd_has_none_of_are_answers_not_failures_so_the_batch_goes_on()
    {
        SaveCatalogue(Enumerable.Range(1, 5).Select(i => Film($"tm{i}", 5 + i / 10.0, $"{i}")).ToArray());
        var network = Letterboxd(_ => FakeHttp.NotFound());

        await Batch(network);

        Assert.Equal(5, network.RequestedUrls.Count);
    }

    [Fact]
    public async Task A_film_whose_page_failed_waits_a_day_so_it_cannot_block_the_queue()
    {
        SaveCatalogue(Film("bad", 9.0, "1"), Film("good", 8.0, "550"));
        await Batch(Letterboxd(url => url == TmdbUrl("1") ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null), size: 1);
        var network = Letterboxd();

        await Batch(network, size: 1, at: Now.AddHours(1));

        Assert.Equal(new[] { TmdbUrl("550") }, network.RequestedUrls);
    }

    [Fact]
    public async Task The_next_day_a_film_whose_page_failed_is_asked_again()
    {
        SaveCatalogue(Film("bad", 9.0, "1"));
        await Batch(Letterboxd(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var network = Letterboxd();

        await Batch(network, at: Now.AddDays(1));

        Assert.Equal(new[] { TmdbUrl("1") }, network.RequestedUrls);
    }

    [Fact]
    public async Task Progress_counts_every_film_still_to_see_not_just_the_batch()
    {
        SaveCatalogue(Enumerable.Range(1, 6).Select(i => Film($"tm{i}", 5 + i / 10.0, $"{i}")).ToArray());
        await Batch(Letterboxd(), size: 2);
        var progress = new RecordedProgress<RunProgress>();

        await Batch(Letterboxd(), size: 2, progress: progress);

        Assert.Equal("2/6 3/6 4/6", string.Join(" ", progress.Reports.Select(p => $"{p.Done}/{p.Total}")));
    }

    [Fact]
    public async Task The_average_also_goes_into_the_film_page_cache_for_films_later_on_the_watchlist()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"));
        var pages = new FilmPageCache(Data);

        await Batch(Letterboxd(), pages: pages);

        Assert.Equal(4.27, new FilmPageCache(Data).Rating("fight-club")?.Rating);
    }

    // ── In a refresh, and by the hour ──────────────────────────────────────────

    [Fact]
    public async Task A_refresh_reads_a_batch_after_the_run_is_saved()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"));
        var network = FakeSites.Create((request, _, _) =>
            request.RequestUri!.ToString() == TmdbUrl("550") ? FakeHttp.Html(Fixture.Read("letterboxd-film-fight-club.html")) : null);

        await new CheckRunner(new HttpClient(network), Data, time: InstantWaits.Instance).RunAsync(Settings());

        Assert.Equal("dfeUzm6KF4g", Known["tm1"].TrailerId);
    }

    [Fact]
    public async Task Three_failures_in_a_row_still_let_the_refresh_complete()
    {
        SaveCatalogue(Enumerable.Range(1, 10).Select(i => Film($"tm{i}", 5 + i / 10.0, $"{i}")).ToArray());
        var network = FakeSites.Create((request, _, _) =>
            request.RequestUri!.ToString().StartsWith("https://letterboxd.com/tmdb/", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null);

        var result = await new CheckRunner(new HttpClient(network), Data, time: InstantWaits.Instance).RunAsync(Settings());

        Assert.Equal((RunOutcome.Completed, 3, 5),
            (result.Outcome, network.RequestedUrls.Count(u => u.Contains("/tmdb/")), new RunStore(Data).Latest()!.Films.Count));
    }

    [Fact]
    public async Task A_batch_that_breaks_outright_still_lets_the_refresh_complete()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"));
        Directory.CreateDirectory(Data.DiscoverLetterboxdFile);   // a folder where the file goes: saving it throws
        var network = FakeSites.Create((request, _, _) =>
            request.RequestUri!.ToString() == TmdbUrl("550") ? FakeHttp.Html(Fixture.Read("letterboxd-film-fight-club.html")) : null);

        var result = await new CheckRunner(new HttpClient(network), Data, time: InstantWaits.Instance).RunAsync(Settings());

        Assert.Equal((RunOutcome.Completed, 5), (result.Outcome, new RunStore(Data).Latest()!.Films.Count));
    }

    [Fact]
    public async Task The_batch_size_is_the_setting()
    {
        SaveCatalogue(Enumerable.Range(1, 10).Select(i => Film($"tm{i}", 5 + i / 10.0, $"{i}")).ToArray());
        var settings = Settings();
        settings.Discover.RatingsPerBatch = 2;
        var network = Letterboxd();

        await new CheckRunner(new HttpClient(network), Data, time: InstantWaits.Instance).ReadDiscoverRatingsAsync(settings);

        Assert.Equal(2, network.RequestedUrls.Count);
    }

    [Fact]
    public void The_batch_size_is_25_unless_set() => Assert.Equal(25, new AppSettings().Discover.RatingsPerBatch);

    [Fact]
    public async Task A_batch_shows_its_progress_then_the_state_before_comes_back_with_no_refresh_counted()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"));
        using var app = new TestApp(Letterboxd(), _temp.Path).WithUser();
        var refresh = app.Services.GetRequiredService<RefreshService>();
        var seen = new List<RefreshState>();
        refresh.Changed += s => { lock (seen) seen.Add(s); };
        var before = refresh.State;

        Assert.True(refresh.RequestDiscoverBatch());
        await Awaits.Until(refresh, () => Known.ContainsKey("tm1") && refresh.State is not RefreshState.Running, "the batch to finish");

        lock (seen) Assert.Contains(seen, s => s is RefreshState.Running { Step: RunStep.ReadingDiscoverRatings, Done: 1, Total: 1 });
        Assert.Equal((before, 0), (refresh.State, refresh.RunsStarted));
    }

    [Fact]
    public async Task A_failed_refresh_is_still_shown_as_failed_after_a_batch()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"));
        using var app = new TestApp(Letterboxd(), _temp.Path);   // no username: a refresh fails at once
        var refresh = app.Services.GetRequiredService<RefreshService>();
        refresh.RequestRefresh();
        await Awaits.Finished(refresh);
        var failed = Assert.IsType<RefreshState.Failed>(refresh.State);

        refresh.RequestDiscoverBatch();
        await Awaits.Until(refresh, () => Known.ContainsKey("tm1") && refresh.State is not RefreshState.Running, "the batch to finish");

        Assert.Equal(failed, refresh.State);
    }

    [Fact]
    public async Task A_refresh_asked_for_during_a_batch_follows_it()
    {
        SaveCatalogue(Film("tm1", 8.8, "550"));
        using var gate = new ManualResetEventSlim();
        var network = FakeSites.Create((request, _, ct) =>
        {
            if (request.RequestUri!.ToString() != TmdbUrl("550")) return null;
            gate.Wait(ct);
            return FakeHttp.Html(Fixture.Read("letterboxd-film-fight-club.html"));
        });
        using var app = new TestApp(network, _temp.Path).WithUser();
        var refresh = app.Services.GetRequiredService<RefreshService>();

        refresh.RequestDiscoverBatch();
        await Awaits.Until(refresh, () => refresh.State is RefreshState.Running { Step: RunStep.ReadingDiscoverRatings }, "the batch to start");
        refresh.RequestRefresh();
        gate.Set();
        await Awaits.Until(refresh, () => refresh.State.LastSuccess is not null, "the refresh to follow");

        Assert.Equal(1, refresh.RunsStarted);
    }

    [Fact]
    public async Task Each_hourly_tick_with_no_refresh_due_reads_one_batch()
    {
        var fake = new FakeRefreshStatus();
        await fake.Push(new RefreshState.Idle(Now));   // today's refresh has run
        var data = Data;
        var settings = SettingsStore.Load(data.SettingsFile);
        settings.Letterboxd.Username = "example-user";
        SettingsStore.Save(data.SettingsFile, settings);
        var clock = new FixedClock(Now.AddHours(2));
        var schedule = new ScheduledWork(new AutoRefresh(fake, data, clock), fake, clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ScheduledWork>.Instance);

        schedule.Tick();
        schedule.Tick();

        Assert.Equal((2, 0), (fake.BatchRequests, fake.Requests));
    }

    [Fact]
    public async Task A_tick_that_starts_the_days_refresh_leaves_the_batch_to_it()
    {
        var fake = new FakeRefreshStatus();
        await fake.Push(new RefreshState.Idle(Now.AddDays(-1)));
        var data = Data;
        var settings = SettingsStore.Load(data.SettingsFile);
        settings.Letterboxd.Username = "example-user";
        SettingsStore.Save(data.SettingsFile, settings);
        var clock = new FixedClock(Now);
        var schedule = new ScheduledWork(new AutoRefresh(fake, data, clock), fake, clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ScheduledWork>.Instance);

        schedule.Tick();

        Assert.Equal((0, 1), (fake.BatchRequests, fake.Requests));
    }

    [Fact]
    public void The_status_bar_counts_ratings_over_all_films_still_to_see() =>
        Assert.Equal("Discover ratings: 450 of 1,572…",
            StatusText.For(new RefreshState.Running(RunStep.ReadingDiscoverRatings, 450, 1572, Now, Now), null, true, Now, TimeZoneInfo.Utc).Text);

    private static AppSettings Settings()
    {
        var settings = new AppSettings();
        settings.Letterboxd.Username = "example-user";
        settings.JustWatch.MyServices = ["8"];
        return settings;
    }
}
