using System.Collections.Concurrent;
using NovaIvr.Telephony;

namespace NovaIvr.Engine;

/// <summary>
/// Thread-safe tracker of recordings that are currently being written.
/// A .part file and its final .wav file share the same base name, so registering
/// either one protects both.
/// </summary>
public sealed class RecordingActivityTracker : IRecordingActivityTracker
{
    private readonly ConcurrentDictionary<string, int> _active = new(StringComparer.OrdinalIgnoreCase);

    public void Register(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var key = Normalize(path);
        _active.AddOrUpdate(key, 1, (_, count) => count + 1);
    }

    public void Unregister(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var key = Normalize(path);
        _active.AddOrUpdate(key, 0, (_, count) => count <= 1 ? 0 : count - 1);
        if (_active.TryGetValue(key, out var c) && c <= 0)
        {
            _active.TryRemove(key, out _);
        }
    }

    public bool IsActive(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var key = Normalize(path);
        return _active.TryGetValue(key, out var count) && count > 0;
    }

    private static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full) ?? string.Empty;
        var nameWithoutExtension = Path.GetFileNameWithoutExtension(full);
        return Path.Combine(directory, nameWithoutExtension);
    }
}