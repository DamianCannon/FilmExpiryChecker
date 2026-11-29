using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace FilmExpiryChecker.Storage;

/// <summary>
/// Every cache and store in the data folder loads and saves the same way (#83): a write cut off part-way is thrown
/// away, a file that can't be read starts afresh (said once in the log), and saving never leaves a half-written file.
/// </summary>
public static class JsonFile
{
    /// <summary>The file's contents, or <paramref name="empty"/>'s if it's missing or can't be read.</summary>
    public static T Load<T>(string path, Func<T> empty, ILogger? log = null, JsonSerializerOptions? options = null)
    {
        SafeFile.DiscardLeftover(path);
        if (!File.Exists(path)) return empty();
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), options) ?? empty();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            log?.LogWarning("{File} couldn't be read ({Kind}), so it starts afresh.", Path.GetFileName(path), e.GetType().Name);
            return empty();
        }
    }

    public static void Save<T>(string path, T value, JsonSerializerOptions? options = null) =>
        SafeFile.WriteAllText(path, JsonSerializer.Serialize(value, options));
}
