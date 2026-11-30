using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Evidence;

internal sealed class VaultBackupService(EncryptionService encryption)
{
        public int Create(string vaultRoot, string destination, bool decrypt,
        Func<string, EncryptionService.SecurePassword?> passwordProvider)
    {
        var files = Directory.EnumerateFiles(vaultRoot, "*", SearchOption.AllDirectories)
            .Where(path => !IsInternalState(path, vaultRoot))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var file in files)
                {
                    var relative = Path.GetRelativePath(vaultRoot, file).Replace('\\', '/');
                    var extension = Path.GetExtension(file);
                    if (decrypt && extension.Equals(".evatt", StringComparison.OrdinalIgnoreCase))
                    {
                        var password = passwordProvider(file);
                        if (password is not null &&
                            SecureAttachmentService.TryRead(file, password, out var name, out var bytes))
                        {
                            var entry = archive.CreateEntry(ReplaceFileName(relative, name));
                            using var target = entry.Open();
                            target.Write(bytes);
                            CryptographicOperations.ZeroMemory(bytes);
                            continue;
                        }
                    }
                    if (decrypt && extension.Equals(".evnote", StringComparison.OrdinalIgnoreCase))
                    {
                        var password = passwordProvider(file);
                        var bytes = File.ReadAllBytes(file);
                        var name = Path.GetFileName(file);
                        var markdown = TryDecryptNoteToMarkdown(bytes, password, name);
                        CryptographicOperations.ZeroMemory(bytes);
                        if (markdown is not null)
                        {
                            var entry = archive.CreateEntry(ChangeExtension(relative, ".md"));
                            using var target = entry.Open();
                            var encoded = new UTF8Encoding(false).GetBytes(markdown);
                            target.Write(encoded);
                            CryptographicOperations.ZeroMemory(encoded);
                            continue;
                        }
                    }
                    var copy = archive.CreateEntry(relative);
                    using var output = copy.Open();
                    using var input = File.OpenRead(file);
                    input.CopyTo(output);
                }
            }
            File.Move(temporary, destination, true);
            return files.Length;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private string? TryDecryptNoteToMarkdown(byte[] bytes,
        EncryptionService.SecurePassword? password, string fileName)
    {
        if (password is null)
            return null;
        if (encryption.TryDecryptNote(bytes, password, out var payload, fileName) && payload is not null)
        {
            var header = new StringBuilder();
            header.AppendLine("---");
            header.AppendLine("title: " + JsonSerializer.Serialize(payload.Title));
            if (payload.Tags.Count > 0)
                header.AppendLine("tags: [" + string.Join(", ",
                    payload.Tags.Select(tag => JsonSerializer.Serialize(tag))) + "]");
            header.AppendLine("---");
            header.AppendLine();
            return header + payload.Content;
        }
        if (encryption.TryDecrypt(bytes, password, out var plaintext, fileName))
        {
            var result = Encoding.UTF8.GetString(plaintext);
            CryptographicOperations.ZeroMemory(plaintext);
            return result;
        }
        return null;
    }

    private static string ChangeExtension(string relative, string extension) =>
        Path.ChangeExtension(relative, extension).Replace('\\', '/');

    private static string ReplaceFileName(string relative, string newFileName)
    {
        var directory = Path.GetDirectoryName(relative);
        return string.IsNullOrEmpty(directory)
            ? newFileName
            : directory.Replace('\\', '/') + "/" + newFileName;
    }

    private static bool IsInternalState(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Contains(".evidence", StringComparer.OrdinalIgnoreCase) &&
            !relative.Contains("templates" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
