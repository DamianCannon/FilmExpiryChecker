using System.Net;

namespace FilmExpiryChecker.Tests;

/// <summary>The desktop's pages are for this PC: asked for under another name, or framed by another site, they're refused.</summary>
public sealed class PageSecuritySpecs : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static async Task<HttpResponseMessage> GetAs(TestApp app, string host)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = host;
        return await app.CreateClient().SendAsync(request);
    }

    [Fact]
    public async Task A_page_asked_for_under_another_name_isnt_served()
    {
        using var app = new TestApp(dataRoot: _temp.Path);

        Assert.Equal(HttpStatusCode.BadRequest, (await GetAs(app, "films.attacker.example")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAs(app, "127.0.0.1:5187")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAs(app, "localhost:5187")).StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/settings")]   // has a form, so antiforgery is at work
    public async Task Pages_say_they_mustnt_be_shown_inside_another_sites_frame(string page)
    {
        using var app = new TestApp(dataRoot: _temp.Path);

        var response = await app.CreateClient().GetAsync(page);

        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
    }
}
