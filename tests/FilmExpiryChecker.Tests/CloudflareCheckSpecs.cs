using FilmExpiryChecker.Letterboxd;

namespace FilmExpiryChecker.Tests;

/// <summary>Cloudflare's "Just a moment…" check on a Letterboxd film page isn't an answer: the page is read again later.</summary>
public sealed class CloudflareCheckSpecs
{
    private static FakeHttp Answering(string html) => new(_ =>
        new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { Content = new StringContent(html) });

    [Fact]
    public async Task A_film_page_answered_by_Cloudflares_check_is_not_taken_as_a_page_with_no_score()
    {
        var check = "<html><head><title>Just a moment...</title></head><body><script src=\"/cdn-cgi/challenge-platform/h/b/orchestrate\"></script></body></html>";

        var page = await new LetterboxdScraper(new HttpClient(Answering(check)), "example-user", time: InstantWaits.Instance)
            .TryFetchFilmPageAsync("at-the-death-house-door");

        Assert.False(page.Answered);   // so nothing is remembered, and it's read again next time
    }

    [Fact]
    public async Task A_plain_403_still_means_no_such_page()
    {
        var page = await new LetterboxdScraper(new HttpClient(Answering("<html><body>Forbidden</body></html>")), "example-user", time: InstantWaits.Instance)
            .TryFetchFilmPageAsync("no-such-film");

        Assert.True(page.Answered);
        Assert.Null(page.Rating);
    }
}
