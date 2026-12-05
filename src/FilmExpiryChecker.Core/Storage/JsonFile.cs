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
        lock (FileLocks.For(path)) return Read(path, empty, log, options);
    }

    private static T Read<T>(string path, Func<T> empty, ILogger? log, JsonSerializerOptions? options)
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

    public static void Save<T>(string path, T value, JsonSerializerOptions? options = null)
    {
        var json = JsonSerializer.Serialize(value, options);
        lock (FileLocks.For(path)) SafeFile.WriteAllText(path, json);
    }

    /// <summary>
    /// Reads the file, lets <paramref name="change"/> alter it, and saves it, all under the file's lock (#113), so two
    /// changes at once both count.
    /// </summary>
    public static void Change<T>(string path, Func<T> empty, Func<T, bool> change, ILogger? log = null, JsonSerializerOptions? options = null)
    {
        lock (FileLocks.For(path))
        {
            var value = Read(path, empty, log, options);
            if (change(value)) Save(path, value, options);
        }
    }
}
