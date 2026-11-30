using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Evidence;

internal enum ExternalChange
{
        None,
        Missing,
        Modified
}

internal sealed class NoteWriteGuard
{
    private readonly Dictionary<string, Fingerprint> _known =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly record struct Fingerprint(long Ticks, string Hash);

        public void Remember(string path)
    {
        if (!File.Exists(path))
        {
            _known.Remove(path);
            return;
        }
        var info = new FileInfo(path);
        info.Refresh();
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        _known[path] = new Fingerprint(info.LastWriteTimeUtc.Ticks, hash);
    }

        public async Task RememberAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            _known.Remove(path);
            return;
        }
        var info = new FileInfo(path);
        info.Refresh();
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        _known[path] = new Fingerprint(info.LastWriteTimeUtc.Ticks, hash);
    }

    public void Forget(string path) => _known.Remove(path);

        public ExternalChange Check(string path)
    {
        if (!_known.TryGetValue(path, out var expected))
            return ExternalChange.None;
        if (!File.Exists(path))
            return ExternalChange.Missing;
        var info = new FileInfo(path);
        info.Refresh();
        if (info.LastWriteTimeUtc.Ticks == expected.Ticks)
            return ExternalChange.None;
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        
        return string.Equals(hash, expected.Hash, StringComparison.Ordinal)
            ? ExternalChange.None
            : ExternalChange.Modified;
    }

        public async Task<ExternalChange> CheckAsync(string path,
        CancellationToken cancellationToken = default)
    {
        if (!_known.TryGetValue(path, out var expected))
            return ExternalChange.None;
        if (!File.Exists(path))
            return ExternalChange.Missing;
        var info = new FileInfo(path);
        info.Refresh();
        if (info.LastWriteTimeUtc.Ticks == expected.Ticks)
            return ExternalChange.None;
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        
        return string.Equals(hash, expected.Hash, StringComparison.Ordinal)
            ? ExternalChange.None
            : ExternalChange.Modified;
    }
}
