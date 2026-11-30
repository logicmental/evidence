using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Evidence;

internal sealed class NoteHistoryService
{
        public const int MaxVersions = 50;

    private readonly string _root;

    public NoteHistoryService(string vaultPath)
    {
        _root = Path.Combine(vaultPath, ".evidence", "history");
    }

        public static string IdFor(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

        public string Save(string relativePath, byte[] contents)
    {
        var directory = DirectoryFor(relativePath);
        Directory.CreateDirectory(directory);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ", CultureInfo.InvariantCulture);
        var name = stamp;
        var suffix = 1;
        
        while (File.Exists(Path.Combine(directory, name + ".md")))
            name = stamp + "-" + suffix++.ToString("D4", CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, name + ".md");
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Write(contents);
        Prune(directory);
        return name;
    }

        public async Task<string> SaveAsync(string relativePath, byte[] contents,
        CancellationToken cancellationToken = default)
    {
        var directory = DirectoryFor(relativePath);
        Directory.CreateDirectory(directory);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ", CultureInfo.InvariantCulture);
        var name = stamp;
        var suffix = 1;
        while (File.Exists(Path.Combine(directory, name + ".md")))
            name = stamp + "-" + suffix++.ToString("D4", CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, name + ".md");
        await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                         4096, true))
            await stream.WriteAsync(contents, cancellationToken);
        Prune(directory);
        return name;
    }

    public IReadOnlyList<string> List(string relativePath)
    {
        var directory = DirectoryFor(relativePath);
        if (!Directory.Exists(directory))
            return [];
        return Directory.GetFiles(directory, "*.md")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null)
            .OrderByDescending(name => name, StringComparer.Ordinal)
            .Select(name => name!)
            .ToArray();
    }

    public byte[]? Read(string relativePath, string timestamp)
    {
        
        if (timestamp.Contains('/') || timestamp.Contains('\\') || timestamp.Contains(".."))
            return null;
        var path = Path.Combine(DirectoryFor(relativePath), timestamp + ".md");
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

        public void Move(string oldRelativePath, string newRelativePath)
    {
        var source = Path.Combine(_root, IdFor(oldRelativePath));
        var destination = Path.Combine(_root, IdFor(newRelativePath));
        if (!Directory.Exists(source) || string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            return;
        if (Directory.Exists(destination))
            Directory.Delete(destination, recursive: true);
        Directory.Move(source, destination);
    }

        public void Clear(string relativePath)
    {
        var directory = DirectoryFor(relativePath);
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private string DirectoryFor(string relativePath) => Path.Combine(_root, IdFor(relativePath));

    private static void Prune(string directory)
    {
        var files = Directory.GetFiles(directory, "*.md")
            .OrderByDescending(path => Path.GetFileNameWithoutExtension(path), StringComparer.Ordinal)
            .Skip(MaxVersions);
        foreach (var file in files)
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
                
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

internal sealed record HistoryVersion(string Timestamp, DateTimeOffset Time, int Bytes);
