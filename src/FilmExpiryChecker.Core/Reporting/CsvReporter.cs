using System.Globalization;
using CsvHelper;
using CsvHelper.Configuration;

namespace FilmExpiryChecker.Reporting;

public class CsvReporter
{
    /// <summary>Writes the report and returns the path of the file written.</summary>
    public string Write(List<FilmResult> results, string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HHmm");
        var path = Path.Combine(outputDir, $"film-expiry-{timestamp}.csv");

        // With UTF-8's byte order mark first: without it Excel reads "—" as "â€”".
        Storage.SafeFile.Write(path, stream =>
        {
            stream.Write(System.Text.Encoding.UTF8.GetPreamble());
            WriteTo(stream, results, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        });
        return path;
    }

    /// <summary>The same report, as text, with days remaining counted from <paramref name="now"/>.</summary>
    public string ToCsv(List<FilmResult> results, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        using var stream = new MemoryStream();
        WriteTo(stream, results, now, zone ?? TimeZoneInfo.Local);
        return new System.Text.UTF8Encoding(false).GetString(stream.ToArray());
    }

    private static void WriteTo(Stream stream, List<FilmResult> results, DateTimeOffset now, TimeZoneInfo zone)
    {
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true
        };

        using var writer = new StreamWriter(stream, leaveOpen: true);
        using var csv = new CsvWriter(writer, config);

        csv.WriteHeader<CsvRow>();
        csv.NextRecord();

        foreach (var r in results)
        {
            csv.WriteRecord(new CsvRow
            {
                Title = r.Film.Title,
                Year = r.Film.Year?.ToString() ?? "",
                Category = r.CategoryDisplay,
                MyServices = r.MyServicesDisplay,
                OtherServices = r.OtherServicesDisplay,
                ExpiryDate = r.ExpiryDisplay,
                DaysRemaining = r.DaysLeftAt(now, zone)?.ToString() ?? "",
                HowToWatch = r.HowToWatchDisplay,
                RentOrBuy = r.RentOrBuyDisplay,
                ImdbRating = r.ImdbScoreDisplay,
                ImdbVotes = r.ImdbVotes?.ToString(CultureInfo.InvariantCulture) ?? "",
                LetterboxdRating = r.LetterboxdRating?.ToString("0.00", CultureInfo.InvariantCulture) ?? "",
                Imdb = r.ImdbUrl ?? ""
            });
            csv.NextRecord();
        }
    }

    private class CsvRow
    {
        public string Title { get; set; } = string.Empty;
        public string Year { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string MyServices { get; set; } = string.Empty;
        public string OtherServices { get; set; } = string.Empty;
        public string ExpiryDate { get; set; } = string.Empty;
        public string DaysRemaining { get; set; } = string.Empty;
        public string HowToWatch { get; set; } = string.Empty;
        public string RentOrBuy { get; set; } = string.Empty;
        public string ImdbRating { get; set; } = string.Empty;
        public string ImdbVotes { get; set; } = string.Empty;
        public string LetterboxdRating { get; set; } = string.Empty;
        public string Imdb { get; set; } = string.Empty;
    }
}
