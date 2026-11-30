using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Evidence;

internal sealed class VaultMetadataService
{
    private readonly string _path;

    public VaultMetadataService(VaultContext context)
    {
        _path = Path.Combine(context.Root, ".evidence", "metadata.json");
        Tags = Load();
    }

    public Dictionary<string, List<string>> Tags { get; }

    public void SetTags(string relativePath, IEnumerable<string> tags)
    {
        var cleanTags = tags.Select(tag => tag.Trim()).Where(tag => tag.Length > 0)
            .Distinct(System.StringComparer.OrdinalIgnoreCase).ToList();
        if (cleanTags.Count == 0)
            Tags.Remove(relativePath);
        else
            Tags[relativePath] = cleanTags;
        Save();
    }

    public void MoveTags(string oldPath, string newPath)
    {
        if (Tags.Remove(oldPath, out var tags))
            Tags[newPath] = tags;
        Save();
    }

    public List<string> RemoveTags(string path)
    {
        var tags = Tags.Remove(path, out var saved) ? saved : [];
        Save();
        return tags;
    }

    public void RestoreTags(string path, IEnumerable<string> tags)
    {
        var restored = tags.ToList();
        if (restored.Count > 0)
            Tags[path] = restored;
        Save();
    }

    public void Save() =>
        VaultFileService.WriteAtomic(_path, JsonSerializer.SerializeToUtf8Bytes(Tags,
            new JsonSerializerOptions { WriteIndented = true }));

    private Dictionary<string, List<string>> Load()
    {
        if (!File.Exists(_path))
            return new Dictionary<string, List<string>>(System.StringComparer.OrdinalIgnoreCase);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(_path),
                       new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ??
                   new Dictionary<string, List<string>>(System.StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, List<string>>(System.StringComparer.OrdinalIgnoreCase);
        }
    }
}
