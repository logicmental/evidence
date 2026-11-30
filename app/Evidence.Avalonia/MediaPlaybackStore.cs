using System;
using System.Collections.Generic;
using System.Linq;

namespace Evidence;

internal readonly record struct MediaPlaybackState(double Position, double Duration, bool Playing,
    double Volume, bool Muted);

internal static class MediaPlaybackStore
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(6);
    private const int MaxEntries = 128;
    private static readonly Dictionary<string, (MediaPlaybackState State, DateTime SavedAt)> States =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public static void Save(string path, MediaPlaybackState state)
    {
        if (string.IsNullOrEmpty(path))
            return;
        lock (Gate)
        {
            States[path] = (state, DateTime.UtcNow);
            if (States.Count > MaxEntries)
                Prune();
        }
    }

    public static bool TryGet(string path, out MediaPlaybackState state)
    {
        state = default;
        if (string.IsNullOrEmpty(path))
            return false;
        lock (Gate)
        {
            if (!States.TryGetValue(path, out var entry))
                return false;
            if (DateTime.UtcNow - entry.SavedAt > MaxAge)
            {
                States.Remove(path);
                return false;
            }
            state = entry.State;
            return true;
        }
    }

        public static void Forget(string path)
    {
        lock (Gate)
            States.Remove(path);
    }

    private static void Prune()
    {
        var cutoff = DateTime.UtcNow - MaxAge;
        foreach (var key in States.Where(pair => pair.Value.SavedAt < cutoff)
                     .Select(pair => pair.Key).ToList())
            States.Remove(key);
        
        
        while (States.Count > MaxEntries)
        {
            var oldest = States.MinBy(pair => pair.Value.SavedAt).Key;
            States.Remove(oldest);
        }
    }
}
