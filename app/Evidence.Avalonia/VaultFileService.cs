using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Evidence;

internal sealed class VaultFileService
{
    private readonly string _root;
    private readonly VaultMetadataService _metadata;
    private readonly object _fileCacheLock = new();
    private string[]? _cachedNoteFiles;
    private string[]? _cachedAttachmentFiles;

    public VaultFileService(VaultContext context, VaultMetadataService metadata)
    {
        _root = context.Root;
        _metadata = metadata;
    }

    public string Root => _root;

    public IReadOnlyList<string> GetNoteFiles()
    {
        lock (_fileCacheLock)
            return _cachedNoteFiles ??= EnumerateNoteFiles().ToArray();
    }

    public IReadOnlyList<string> GetAttachmentFiles()
    {
        lock (_fileCacheLock)
            return _cachedAttachmentFiles ??= EnumerateAttachments().ToArray();
    }

    public int CountNotes() => GetNoteFiles().Count;

    public void InvalidateFileCache()
    {
        lock (_fileCacheLock)
        {
            _cachedNoteFiles = null;
            _cachedAttachmentFiles = null;
        }
    }

    public IReadOnlyList<string> GetFolders()
    {
        var folders = Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories)
            .Select(Relative)
            .Where(path => !path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => part.Equals(".evidence", StringComparison.OrdinalIgnoreCase) ||
                             part.Equals("attachments", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        folders.Insert(0, string.Empty);
        return folders;
    }

    public string CreateFolder(string relativePath)
    {
        var clean = relativePath.Replace('\\', '/').Trim('/');
        if (clean.Length == 0 || Path.IsPathRooted(clean) ||
            clean.Split('/').Any(part => part is "" or "." or ".." or ".evidence" or "attachments"))
            throw new ArgumentException("The folder path is invalid.", nameof(relativePath));
        var fullPath = Path.GetFullPath(Path.Combine(_root, clean.Replace('/', Path.DirectorySeparatorChar)));
        EnsureInsideRoot(fullPath);
        Directory.CreateDirectory(fullPath);
        return Relative(fullPath);
    }

    public string CopyAttachment(string sourcePath)
    {
        var directory = Path.Combine(_root, "attachments");
        Directory.CreateDirectory(directory);
        var name = Path.GetFileName(sourcePath);
        var destination = Path.Combine(directory, name);
        var number = 2;
        while (File.Exists(destination))
        {
            destination = Path.Combine(directory,
                $"{Path.GetFileNameWithoutExtension(name)} ({number++}){Path.GetExtension(name)}");
        }
        File.Copy(sourcePath, destination);
        return Relative(destination);
    }

    public string MoveNoteToFolder(string relativePath, string destinationFolder)
    {
        var source = FullPath(relativePath);
        var extension = Path.GetExtension(source);
        if (!File.Exists(source) ||
            !(extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
              extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase) ||
              extension.Equals(".evnote", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Only note files can be moved.", nameof(relativePath));

        var destinationDirectory = string.IsNullOrWhiteSpace(destinationFolder)
            ? _root
            : FullPath(destinationFolder);
        if (!Directory.Exists(destinationDirectory))
            throw new DirectoryNotFoundException(destinationDirectory);

        var destination = Path.GetFullPath(Path.Combine(destinationDirectory, Path.GetFileName(source)));
        EnsureInsideRoot(destination);
        if (source.Equals(destination, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return Relative(source);
        if (File.Exists(destination))
            throw new IOException("A note with that name already exists in the destination folder.");

        File.Move(source, destination);
        var oldRelativePath = Relative(source);
        var newRelativePath = Relative(destination);
        _metadata.MoveTags(oldRelativePath, newRelativePath);
        return newRelativePath;
    }

    public void DeleteAttachment(string relativePath)
    {
        var fullPath = FullPath(relativePath);
        var attachmentsRoot = Path.GetFullPath(Path.Combine(_root, "attachments"));
        var attachmentRelativePath = Path.GetRelativePath(attachmentsRoot, fullPath);
        if (Path.IsPathRooted(attachmentRelativePath) || attachmentRelativePath == ".." ||
            attachmentRelativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            attachmentRelativePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("Only files inside the attachments folder can be deleted.", nameof(relativePath));
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The attachment does not exist.", fullPath);

        File.Delete(fullPath);
    }

    public string Relative(string absolutePath) => Path.GetRelativePath(_root, absolutePath);

    public string FullPath(string relativePath)
    {
        var full = Path.GetFullPath(Path.Combine(_root, relativePath));
        EnsureInsideRoot(full);
        return full;
    }

    public static void WriteAtomic(string path, ReadOnlySpan<byte> contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(contents);
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

        public static async Task WriteAtomicAsync(string path, byte[] contents,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 4096, true))
                await stream.WriteAsync(contents, cancellationToken);
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    internal static string ReadText(string path)
    {
        try
        {
            return File.ReadAllText(path, System.Text.Encoding.UTF8);
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }

    internal static string ReadAttachmentText(string path)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var document = UglyToad.PdfPig.PdfDocument.Open(path);
                return string.Join('\n', document.GetPages().Select(page => page.Text));
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException)
            {
                return string.Empty;
            }
        }
        if (new[] { ".txt", ".md", ".markdown", ".csv", ".log" }
            .Contains(extension, StringComparer.OrdinalIgnoreCase))
            return ReadText(path);
        return string.Empty;
    }

    private IEnumerable<string> EnumerateNoteFiles() =>
        Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .Where(path => !HasReservedDirectory(Relative(path)))
            .Where(path => Path.GetExtension(path) is var extension &&
                (extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".evnote", StringComparison.OrdinalIgnoreCase)));

    private IEnumerable<string> EnumerateAttachments()
    {
        var root = Path.Combine(_root, "attachments");
        return Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            : [];
    }

    private static bool HasReservedDirectory(string relative) =>
        relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(part => part.Equals(".evidence", StringComparison.OrdinalIgnoreCase) ||
                         part.Equals("attachments", StringComparison.OrdinalIgnoreCase));

    private void EnsureInsideRoot(string fullPath)
    {
        var root = _root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!fullPath.StartsWith(root, comparison))
            throw new ArgumentException("The path must be inside the vault.", nameof(fullPath));
    }
}
