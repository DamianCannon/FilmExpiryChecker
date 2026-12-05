using System.Collections.Concurrent;

namespace FilmExpiryChecker.Storage;

/// <summary>
/// One lock per file in the data folder (#113): the desktop page and the phone pages both change the same files, so
/// each change (read, alter, write) holds its file's lock, and neither can save over the other's change. A reader holds
/// it too: reading discards a leftover <c>.part</c> file, which mustn't be a write still under way. The locks are
/// re-entrant, so a change can read and save under its own lock.
/// </summary>
public static class FileLocks
{
    private static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    public static object For(string path) => Locks.GetOrAdd(Path.GetFullPath(path), _ => new object());
}
