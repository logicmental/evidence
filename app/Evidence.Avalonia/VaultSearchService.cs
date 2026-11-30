using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Evidence;

internal sealed class VaultSearchService
{
    private readonly VaultFileService _files;
    private readonly VaultMetadataService _metadata;

    public VaultSearchService(VaultFileService files, VaultMetadataService metadata)
    {
        _files = files;
        _metadata = metadata;
    }

    public IReadOnlyList<NoteItem> GetItems(string query, string folder,
        string unlockedPath = "", string unlockedContent = "", ISet<string>? indexedPaths = null,
        bool searchContents = true)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var items = new List<NoteItem>();
        foreach (var file in _files.GetNoteFiles())
        {
            var relative = _files.Relative(file);
            var isEncrypted = Path.GetExtension(file).Equals(".evnote", StringComparison.OrdinalIgnoreCase);
            if (!InFolder(relative, folder))
                continue;
            var title = Path.GetFileNameWithoutExtension(file);
            var tags = _metadata.Tags.TryGetValue(relative, out var savedTags) ? savedTags : [];
            var content = string.Empty;
            if (terms.Length > 0 && indexedPaths is null)
            {
                if (!searchContents || isEncrypted)
                    content = relative.Equals(unlockedPath, StringComparison.OrdinalIgnoreCase)
                        ? unlockedContent : string.Empty;
                else
                    content = VaultFileService.ReadText(file);
            }
            var matches = terms.Length == 0 || (indexedPaths is null
                ? Matches(terms, relative, title, content, string.Join(' ', tags))
                : indexedPaths.Contains(relative) ||
                  relative.Equals(unlockedPath, StringComparison.OrdinalIgnoreCase) &&
                  Matches(terms, relative, title, unlockedContent, string.Join(' ', tags)));
            if (!matches)
                continue;
            items.Add(new NoteItem(relative, title, isEncrypted, false, string.Join("  #", tags)));
        }

        foreach (var file in _files.GetAttachmentFiles())
        {
            var relative = _files.Relative(file);
            var title = Path.GetFileName(file);
            if (terms.Length > 0 && (indexedPaths is null
                    ? !Matches(terms, relative, title,
                        searchContents ? VaultFileService.ReadAttachmentText(file) : string.Empty, string.Empty)
                    : !indexedPaths.Contains(relative)))
                continue;
            items.Add(new NoteItem(relative, title, false, true, string.Empty));
        }

        return items.OrderBy(item => item.IsAttachment).ThenBy(item => item.Title,
            StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public IReadOnlyList<SearchDocument> GetDocuments(CancellationToken cancellationToken = default)
    {
        var tagsSnapshot = new Dictionary<string, List<string>>(_metadata.Tags, StringComparer.OrdinalIgnoreCase);
        var documents = new List<SearchDocument>();
        foreach (var file in _files.GetNoteFiles().Concat(_files.GetAttachmentFiles()))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = _files.Relative(file);
            var isEncrypted = Path.GetExtension(file).Equals(".evnote", StringComparison.OrdinalIgnoreCase);
            var isAttachment = relative.StartsWith("attachments" + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            var info = new FileInfo(file);
            var savedTags = tagsSnapshot.GetValueOrDefault(relative) ?? [];
            documents.Add(new SearchDocument(relative, Path.GetFileNameWithoutExtension(file),
                string.Join(' ', savedTags), info.LastWriteTimeUtc.Ticks, info.Length,
                () => isEncrypted ? string.Empty
                    : isAttachment ? VaultFileService.ReadAttachmentText(file)
                    : File.ReadAllText(file, System.Text.Encoding.UTF8)));
        }
        return documents;
    }

    private static bool InFolder(string relative, string folder) =>
        string.IsNullOrEmpty(folder) || relative.StartsWith(folder + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool Matches(string[] terms, params string[] fields)
    {
        if (terms.Length == 0)
            return true;
        var haystack = string.Join('\n', fields);
        return terms.All(term => haystack.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}
