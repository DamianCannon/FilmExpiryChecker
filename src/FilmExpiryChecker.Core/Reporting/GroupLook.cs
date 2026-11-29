namespace FilmExpiryChecker.Reporting;

/// <summary>
/// How a group of results looks, on the page and in the HTML report alike (#82): its style, its icon and its columns.
/// </summary>
public sealed record GroupLook(string Css, string Icon, bool ShowExpiry, bool ShowMine, bool ShowOther, bool ShowRentOrBuy = false)
{
    public static GroupLook Of(FilmCategory category) => category switch
    {
        FilmCategory.LeavingSoonMyServices => new("cat1", "🚨", true, true, false),
        FilmCategory.LeavingSoonOtherServices => new("cat2", "⚠️", true, false, true),
        FilmCategory.AvailableMyServices => new("cat3", "✅", false, true, false),
        FilmCategory.AvailableOtherServices => new("cat4", "📺", false, false, true),
        FilmCategory.RentOrBuyOnly => new("cat7", "💷", false, false, false, ShowRentOrBuy: true),
        FilmCategory.NotOnAnyService => new("cat5", "❌", false, false, false),
        _ => new("cat6", "❓", false, false, false),
    };

    /// <summary>The column headings, in order.</summary>
    public IReadOnlyList<string> Columns =>
    [
        "Title", "Year",
        .. ShowExpiry ? new[] { "Leaving", "Days left" } : [],
        .. ShowMine ? new[] { "Your services" } : [],
        .. ShowOther ? new[] { "Service" } : [],
        .. ShowRentOrBuy ? new[] { "Rent or buy from" } : [],
        "IMDb", "Letterboxd",
    ];

    /// <summary>14 days or fewer is urgent; 30 or fewer is soon.</summary>
    public static string Urgency(int? days) => days switch
    {
        <= 14 => "expiry-urgent",
        <= 30 => "expiry-soon",
        _ => "expiry",
    };

    /// <summary>"last day", "12d", or nothing.</summary>
    public static string DaysLeft(int? days) => days switch { null => "", 0 => "last day", _ => $"{days}d" };
}
