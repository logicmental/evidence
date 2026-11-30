using System.Collections.Generic;
using System.Threading;

namespace Evidence;

internal sealed class VaultService
{
    private readonly VaultContext _context;
    private readonly VaultMetadataService _metadata;
    private readonly FolderProtectionService _protection;
    private readonly VaultTemplateService _templates;
    private readonly VaultFileService _files;
    private readonly VaultSearchService _search;

    public VaultService(VaultContext context, VaultMetadataService metadata,
        FolderProtectionService protection, VaultTemplateService templates,
        VaultFileService files, VaultSearchService search)
    {
        _context = context;
        _metadata = metadata;
        _protection = protection;
        _templates = templates;
        _files = files;
        _search = search;
    }

    public Dictionary<string, List<string>> Tags => _metadata.Tags;
    public string Root => _context.Root;

    public IReadOnlyList<NoteItem> GetItems(string query, string folder,
        string unlockedPath = "", string unlockedContent = "", ISet<string>? indexedPaths = null,
        bool searchContents = true) =>
        _search.GetItems(query, folder, unlockedPath, unlockedContent, indexedPaths, searchContents);

    public int CountNotes() => _files.CountNotes();
    public void InvalidateFileCache() => _files.InvalidateFileCache();
    public IReadOnlyList<SearchDocument> GetSearchDocuments(CancellationToken cancellationToken = default) =>
        _search.GetDocuments(cancellationToken);

    public string? FindProtectedFolder(string relativePath) => _protection.FindProtectedFolder(relativePath);
    public void SetFolderPassword(string relativePath, EncryptionService.SecurePassword password) =>
        _protection.SetFolderPassword(relativePath, password);
    public bool VerifyFolderPassword(string relativePath, EncryptionService.SecurePassword password) =>
        _protection.VerifyFolderPassword(relativePath, password);

    public IReadOnlyList<string> GetFolders() => _files.GetFolders();
    public IReadOnlyList<string> GetTemplateNames() => _templates.GetNames();
    public string ReadTemplate(string name) => _templates.Read(name);
    public bool SaveTemplate(string name, string content, string? oldName = null) =>
        _templates.Save(name, content, oldName);
    public void DeleteTemplate(string name) => _templates.Delete(name);

    public IReadOnlyList<string> GetAttachmentFiles() => _files.GetAttachmentFiles();

    public string CreateFolder(string relativePath) => _files.CreateFolder(relativePath);
    public string CopyAttachment(string sourcePath) => _files.CopyAttachment(sourcePath);
    public string MoveNoteToFolder(string relativePath, string destinationFolder) =>
        _files.MoveNoteToFolder(relativePath, destinationFolder);
    public void DeleteAttachment(string relativePath) => _files.DeleteAttachment(relativePath);

    public void SetTags(string relativePath, IEnumerable<string> tags) => _metadata.SetTags(relativePath, tags);
    public void MoveTags(string oldPath, string newPath) => _metadata.MoveTags(oldPath, newPath);
    public List<string> RemoveTags(string path) => _metadata.RemoveTags(path);
    public void RestoreTags(string path, IEnumerable<string> tags) => _metadata.RestoreTags(path, tags);
    public void SaveMetadata() => _metadata.Save();

    public string Relative(string absolutePath) => _files.Relative(absolutePath);
    public string FullPath(string relativePath) => _files.FullPath(relativePath);
}
