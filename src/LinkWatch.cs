using FileKey = (ulong FileId, uint Volume, uint Links);

namespace SkydiveRecovery;

internal enum WaitResult { Clear, Persistent, Unstable }

internal static class LinkWatch
{
    private static readonly string[] Names =
        ["primary.sqlite3", "primary.sqlite3-wal", "primary.sqlite3-shm", "primary.sqlite3-journal"];

    internal static FileKey Inspect(string path)
    {
        Recovery.CheckPath(path);
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var key = NativeFiles.Inspect(file);
        if (key.Links == 0 || key.FileId == 0) throw new IOException("Unstable file identity.");
        return key;
    }

    // Enumerate first so a disappearing companion is distinguished from an inaccessible one.
    private static FileKey?[] Sample(string store)
    {
        Recovery.CheckPath(store);
        var keys = new FileKey?[Names.Length];
        foreach (var path in Directory.EnumerateFiles(store))
        {
            int i = Array.FindIndex(Names, n => string.Equals(n, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
            if (i < 0) continue;
            if (keys[i].HasValue) throw new IOException("Ambiguous storage.");
            keys[i] = Inspect(path);
        }
        if (!keys[0].HasValue) throw new IOException("Database is missing.");
        return keys;
    }

    internal static WaitResult Wait(string store, int retries, Action pause,
        Func<string>? rediscover = null, FileKey? expected = null)
    {
        if (retries < 2 || retries > 60) throw new ArgumentOutOfRangeException(nameof(retries));
        FileKey?[]? previous = null;
        bool unchanged = true;
        int clearSamples = 0;
        for (int pass = 0; pass <= retries; pass++)
        {
            if (pass != 0) pause();
            if (rediscover != null && rediscover() != store)
                throw new IOException("The storage folder changed.");
            var sample = Sample(store);
            var main = sample[0]!.Value;
            expected ??= main;
            if (expected.Value.FileId != main.FileId || expected.Value.Volume != main.Volume)
                throw new IOException("The database was replaced.");
            bool same = previous != null && previous.SequenceEqual(sample);
            unchanged &= main == expected.Value && (pass == 0 || same);
            bool clear = sample.All(item => !item.HasValue || item.Value.Links == 1);
            clearSamples = clear ? (same ? clearSamples + 1 : 1) : 0;
            if (clearSamples == 3) return WaitResult.Clear;
            previous = sample;
        }
        return unchanged && expected!.Value.Links > 1 ? WaitResult.Persistent : WaitResult.Unstable;
    }
}
