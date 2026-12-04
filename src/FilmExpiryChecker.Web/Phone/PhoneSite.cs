using System.Globalization;
using System.Text.Json;
using FilmExpiryChecker.Discover;
using FilmExpiryChecker.Web.Components.Phone;
using FilmExpiryChecker.Web.Discover;
using FilmExpiryChecker.Web.Settings;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FilmExpiryChecker.Web.Phone;

/// <summary>
/// The phone pages (#113): plain server-rendered pages with form POSTs, and nothing else. Every request on the
/// home-network port comes here and goes no further, so none of the app's live pages, its <c>/_blazor</c> connection
/// or its framework script can be reached from the home network, and its own error and not-found pages (live pages
/// too) are never used. On the PC's own port, <c>/phone</c> comes here too, to see the phone page on the desktop.
/// </summary>
public static class PhoneSite
{
    public const string Page = "/phone";

    /// <summary>How many cards show at once; "Show more" adds as many again.</summary>
    public const int PageSize = 40;

    /// <summary>What comes here: everything on the home-network port, and the phone pages on the PC's port.</summary>
    public static bool Handles(HttpContext context, PhoneAccess phone) =>
        phone.IsPhonePort(context)
        || context.Request.Path.Equals(Page, StringComparison.OrdinalIgnoreCase)
        || context.Request.Path.StartsWithSegments(Page, StringComparison.OrdinalIgnoreCase);

    public static async Task HandleAsync(HttpContext context)
    {
        var response = context.Response;
        response.Headers.XFrameOptions = "DENY";
        // No script at all, pictures only from JustWatch, forms only back here.
        response.Headers.ContentSecurityPolicy =
            "default-src 'none'; img-src 'self' https://images.justwatch.com; style-src 'unsafe-inline'; form-action 'self'; " +
            "manifest-src 'self'; base-uri 'none'; frame-ancestors 'none'";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        try
        {
            await RouteAsync(context);
        }
        catch (Exception e) when (!response.HasStarted)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PhoneSite))
                .LogError(e, "A phone page failed.");
            await PlainAsync(context, StatusCodes.Status500InternalServerError, "Something went wrong. Try again.");
        }
    }

    private static async Task RouteAsync(HttpContext context)
    {
        var phone = context.RequestServices.GetRequiredService<PhoneAccess>();
        var request = context.Request;
        var path = request.Path.Value ?? "/";
        var get = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        var onPhonePort = phone.IsPhonePort(context);

        switch (path.ToLowerInvariant())
        {
            case "/" when get && onPhonePort:
                context.Response.Redirect(Page);
                return;
            case Page when get:
                await ShowAsync(context);
                return;
            case "/manifest.webmanifest" when get && onPhonePort:
                await ManifestAsync(context);
                return;
            case "/icon-256.png" or "/favicon.ico" when get && onPhonePort:
                await IconAsync(context, path.TrimStart('/'));
                return;
        }

        if (HttpMethods.IsPost(request.Method) && path.StartsWith(Page + "/", StringComparison.OrdinalIgnoreCase))
        {
            await PostAsync(context, path[(Page.Length + 1)..].ToLowerInvariant());
            return;
        }

        await PlainAsync(context, StatusCodes.Status404NotFound, "Not found.");
    }

    /// <summary>The phone Discover.</summary>
    private static async Task ShowAsync(HttpContext context)
    {
        var services = context.RequestServices;
        var view = services.GetRequiredService<DiscoverSource>().Load();
        var filters = DiscoverChoices.From(services.GetRequiredService<CurrentSettings>().Load().Display, view.Services);
        var showing = int.TryParse(context.Request.Query["show"], CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, PageSize, 10_000) : PageSize;
        var tokens = services.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);

        var page = new RazorComponentResult<PhoneDiscover>(new Dictionary<string, object?>
        {
            [nameof(PhoneDiscover.View)] = view,
            [nameof(PhoneDiscover.Filters)] = filters,
            [nameof(PhoneDiscover.Shown)] = DiscoverList.Filter(view.Cards, filters),
            [nameof(PhoneDiscover.Showing)] = showing,
            [nameof(PhoneDiscover.TokenField)] = tokens.FormFieldName,
            [nameof(PhoneDiscover.Token)] = tokens.RequestToken,
            [nameof(PhoneDiscover.Zone)] = services.GetRequiredService<TimeProvider>().LocalTimeZone,
        });
        context.Response.Headers.CacheControl = "no-store";
        await page.ExecuteAsync(context);
    }

    /// <summary>A card's button or a filter, then back to the page (and the card).</summary>
    private static async Task PostAsync(HttpContext context, string action)
    {
        var services = context.RequestServices;
        try
        {
            await services.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            await PlainAsync(context, StatusCodes.Status400BadRequest, "That form has expired. Go back and reload the page.");
            return;
        }

        var form = await context.Request.ReadFormAsync();
        var id = form["film"].ToString();
        var show = int.TryParse(form["show"], CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, PageSize, 10_000) : PageSize;
        var actions = services.GetRequiredService<DiscoverActions>();
        var source = services.GetRequiredService<DiscoverSource>();
        var current = services.GetRequiredService<CurrentSettings>();
        CatalogueFilm? Film() => source.Load().Cards.FirstOrDefault(c => c.Film.Id == id)?.Film;

        switch (action)
        {
            case "pin" when Film() is { } film: actions.Pin(film); break;
            case "unpin" when id.Length > 0: actions.Unpin(id); break;
            case "never" when Film() is { } film: actions.Never(film); break;
            case "not-now" when Film() is { } film: actions.NotNow(film); break;
            case "bring-back" when id.Length > 0: actions.BringBack(id); break;
            case "bring-back-now" when id.Length > 0: actions.BringBackNow(id); break;
            case "toggle":
                var listed = source.Load().Services;
                current.Remember(d => DiscoverChoices.Remember(d,
                    DiscoverChoices.Toggle(DiscoverChoices.From(d, listed), form["which"].ToString())));
                id = "";
                break;
            case "filters":
                var known = source.Load().Services;
                current.Remember(d =>
                {
                    var was = DiscoverChoices.From(d, known);
                    DiscoverChoices.Remember(d, was with
                    {
                        Service = int.TryParse(form["service"], CultureInfo.InvariantCulture, out var s) && known.Any(k => k.PackageId == s) ? s : null,
                        MaxMinutes = int.TryParse(form["minutes"], CultureInfo.InvariantCulture, out var m) && DiscoverChoices.MinuteChoices.Contains(m) ? m : null,
                        MinScore = double.TryParse(form["score"], CultureInfo.InvariantCulture, out var sc) && DiscoverChoices.ScoreChoices.Contains(sc) ? sc : null,
                    });
                });
                id = "";
                break;
            case "pin" or "never" or "not-now":
                break;   // a film no longer listed: nothing to do
            default:
                await PlainAsync(context, StatusCodes.Status404NotFound, "Not found.");
                return;
        }

        var back = show > PageSize ? $"{Page}?show={show}" : Page;
        // Back to the card, so a tap doesn't lose the place: an ID is the catalogue's ("tm123"), kept to safe characters.
        if (id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) back += $"#film-{id}";
        context.Response.StatusCode = StatusCodes.Status303SeeOther;
        context.Response.Headers.Location = back;
    }

    /// <summary>For Add to Home Screen: the app's name and icon, opening the phone Discover full screen.</summary>
    private static async Task ManifestAsync(HttpContext context)
    {
        context.Response.ContentType = "application/manifest+json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            name = "Film Expiry Checker",
            short_name = "Discover",
            start_url = Page,
            scope = "/",
            display = "standalone",
            background_color = "#ffffff",
            theme_color = "#1f7a72",
            icons = new[] { new { src = "/icon-256.png", sizes = "256x256", type = "image/png" } },
        }));
    }

    private static async Task IconAsync(HttpContext context, string name)
    {
        var file = context.RequestServices.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider.GetFileInfo(name);
        if (!file.Exists)
        {
            await PlainAsync(context, StatusCodes.Status404NotFound, "Not found.");
            return;
        }
        context.Response.ContentType = name.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/x-icon";
        context.Response.Headers.CacheControl = "public, max-age=86400";
        await context.Response.SendFileAsync(file);
    }

    private static async Task PlainAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(message);
    }
}
