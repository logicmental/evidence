using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Evidence;

internal sealed class ProtectedSearchIndex
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("EVSEARCH1");
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 9 + NonceSize + TagSize;

    private readonly string _path;
    private byte[]? _key;
    private readonly Dictionary<string, HashSet<string>> _tokens =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _titles =
        new(StringComparer.OrdinalIgnoreCase);

    public ProtectedSearchIndex(string vaultPath) =>
        _path = Path.Combine(vaultPath, ".evidence", "protected-index.bin");

        public bool IsUnlocked => _key is not null;

    public void Unlock()
    {
        if (_key is not null)
            return;
        _key = RandomNumberGenerator.GetBytes(32);
        try
        {
            Load();
        }
        catch (Exception exception) when (exception is IOException or CryptographicException or JsonException)
        {
            
            
            
            DeleteStaleFile();
        }
    }

        public void Add(string relativePath, string title, string content, IEnumerable<string> tags)
    {
        if (_key is null)
            return;
        _titles[relativePath] = title;
        foreach (var entry in _tokens)
            entry.Value.Remove(relativePath);
        var text = title + "\n" + content + "\n" + string.Join(' ', tags);
        foreach (var token in Tokenize(text))
        {
            if (!_tokens.TryGetValue(token, out var paths))
                _tokens[token] = paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            paths.Add(relativePath);
        }
    }

    public string? TitleFor(string relativePath) =>
        _key is not null && _titles.TryGetValue(relativePath, out var title) ? title : null;

        public IReadOnlyList<string> Search(string query)
    {
        if (_key is null)
            return [];
        var words = Tokenize(query);
        if (words.Count == 0)
            return [];
        var result = new List<string>();
        var candidates = _tokens.Values.SelectMany(paths => paths)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var path in candidates)
        {
            if (words.All(token => _tokens.TryGetValue(token, out var paths) && paths.Contains(path)))
                result.Add(path);
        }
        return result;
    }

        public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (_key is null)
            return;
        var model = CreateSnapshot();
        try
        {
            await WriteEncryptedAsync(model, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            
        }
    }

    public void Save()
    {
        if (_key is null)
            return;
        var model = CreateSnapshot();
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(model);
            try
            {
                var envelope = Encrypt(json);
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                VaultFileService.WriteAtomic(_path, envelope);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(json);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            
        }
    }

    private IndexData CreateSnapshot() => new(
        _tokens.ToDictionary(entry => entry.Key, entry => entry.Value.ToArray()),
        _titles.ToDictionary(entry => entry.Key, entry => entry.Value));

    private byte[] Encrypt(byte[] json)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[json.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(_key!, TagSize))
            aes.Encrypt(nonce, json, ciphertext, tag);
        var envelope = new byte[HeaderSize + ciphertext.Length];
        Magic.CopyTo(envelope, 0);
        nonce.CopyTo(envelope, Magic.Length);
        tag.CopyTo(envelope, Magic.Length + NonceSize);
        ciphertext.CopyTo(envelope, HeaderSize);
        return envelope;
    }

    private async Task WriteEncryptedAsync(IndexData model, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(model);
        try
        {
            var envelope = Encrypt(json);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await VaultFileService.WriteAtomicAsync(_path, envelope, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }
    }

        public void Clear()
    {
        if (_key is not null)
            CryptographicOperations.ZeroMemory(_key);
        _key = null;
        _titles.Clear();
        _tokens.Clear();
        DeleteStaleFile();
    }

    private void DeleteStaleFile()
    {
        try
        {
            if (File.Exists(_path))
                File.Delete(_path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
            return;
        var envelope = File.ReadAllBytes(_path);
        if (envelope.Length < HeaderSize ||
            !envelope.AsSpan(0, Magic.Length).SequenceEqual(Magic) || _key is null)
            return;
        var nonce = envelope.AsSpan(Magic.Length, NonceSize).ToArray();
        var tag = envelope.AsSpan(Magic.Length + NonceSize, TagSize).ToArray();
        var ciphertext = envelope.AsSpan(HeaderSize).ToArray();
        var json = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, json);
            var model = JsonSerializer.Deserialize<IndexData>(json);
            if (model is null)
                return;
            foreach (var (token, paths) in model.Tokens)
                _tokens[token] = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            foreach (var (path, title) in model.Titles)
                _titles[path] = title;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }
    }

    private static HashSet<string> Tokenize(string text) =>
        Regex.Split(text, @"[^\p{L}\p{N}_-]+", RegexOptions.CultureInvariant)
            .Where(word => word.Length > 1)
            .Select(word => word.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private sealed record IndexData(Dictionary<string, string[]> Tokens, Dictionary<string, string> Titles);
}
