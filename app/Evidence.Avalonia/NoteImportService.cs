using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Evidence;

internal sealed record ImportResult(int Notes, int Attachments, IReadOnlyList<string> Errors);

internal sealed class NoteImportService
{
    private static readonly string[] SupportedExtensions =
        [".md", ".markdown", ".txt", ".html", ".htm", ".enex", ".docx"];

    public ImportResult Import(string source, string vaultRoot)
    {
        var errors = new List<string>();
        var notes = 0;
        var counter = new AttachmentCounter();
        var files = Directory.Exists(source)
            ? Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
                .Where(IsSupported).ToArray()
            : File.Exists(source) && IsSupported(source) ? [source] : [];
        var baseDirectory = Directory.Exists(source) ? source : Path.GetDirectoryName(source)!;
        var attachmentsRoot = Path.Combine(vaultRoot, "attachments");

        foreach (var file in files)
        {
            try
            {
                var extension = Path.GetExtension(file);
                IEnumerable<ImportedFile> imported;
                if (extension.Equals(".enex", StringComparison.OrdinalIgnoreCase))
                    imported = ReadEnex(file, vaultRoot, attachmentsRoot, counter);
                else
                    imported = [ReadSingle(file, baseDirectory, vaultRoot, attachmentsRoot, counter)];
                foreach (var note in imported)
                {
                    var destination = UniquePath(Path.Combine(vaultRoot, SafeName(note.Name) + ".md"));
                    VaultFileService.WriteAtomic(destination, new UTF8Encoding(false).GetBytes(note.Content));
                    notes++;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                               InvalidDataException or System.Xml.XmlException)
            {
                errors.Add(Path.GetFileName(file) + ": " + exception.Message);
            }
        }
        return new ImportResult(notes, counter.Value, errors);
    }

    private static bool IsSupported(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static ImportedFile ReadSingle(string file, string baseDirectory, string vaultRoot,
        string attachmentsRoot, AttachmentCounter attachments)
    {
        var extension = Path.GetExtension(file);
        var name = Path.GetFileNameWithoutExtension(file);
        string content;
        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            name = ReadDocxTitle(file) ?? name;
            content = ReadDocx(file);
        }
        else if (extension.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".htm", StringComparison.OrdinalIgnoreCase))
        {
            var html = File.ReadAllText(file, Encoding.UTF8);
            name = ExtractTag(html, "title") ?? name;
            content = HtmlToMarkdown(html);
        }
        else
        {
            content = File.ReadAllText(file, Encoding.UTF8);
        }
        var frontMatter = ReadFrontMatter(content);
        if (frontMatter.TryGetValue("title", out var title) && title.Length > 0)
            name = title.Trim('"', '\'');
        content = ConvertWikiLinks(content, file, baseDirectory, vaultRoot, attachmentsRoot, attachments);
        return new ImportedFile(name, content.TrimEnd() + Environment.NewLine);
    }

    private static IEnumerable<ImportedFile> ReadEnex(string file, string vaultRoot,
        string attachmentsRoot, AttachmentCounter attachments)
    {
        var document = XDocument.Load(file);
        XNamespace enex = "http://xml.evernote.com/pub/enex2.xsd";
        foreach (var note in document.Descendants(enex + "note"))
        {
            var title = note.Element(enex + "title")?.Value ?? "Evernote";
            var html = note.Element(enex + "content")?.Value ?? string.Empty;
            var resources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var resource in note.Elements(enex + "resource"))
            {
                var data = resource.Element(enex + "data")?.Value;
                if (string.IsNullOrWhiteSpace(data))
                    continue;
                var mime = resource.Element(enex + "mime")?.Value ?? "application/octet-stream";
                var extension = MimeExtension(mime);
                var bytes = Convert.FromBase64String(data.Replace("\r", "").Replace("\n", ""));
                var target = UniquePath(Path.Combine(attachmentsRoot,
                    "enex-" + Guid.NewGuid().ToString("N")[..12] + extension));
                Directory.CreateDirectory(attachmentsRoot);
                VaultFileService.WriteAtomic(target, bytes);
                attachments.Value++;
                var hash = resource.Element(enex + "resource-attributes")?.Element(enex + "source-url")?.Value;
                resources[Guid.NewGuid().ToString("N")] = Path.GetRelativePath(vaultRoot, target);
                if (hash is not null)
                    resources[hash] = Path.GetRelativePath(vaultRoot, target);
            }
            var markdown = HtmlToMarkdown(html);
            markdown = Regex.Replace(markdown, @"<en-media[^>]*hash=""([^""]+)""[^>]*/?>", match =>
                resources.TryGetValue(match.Groups[1].Value, out var path)
                    ? "![](" + path.Replace('\\', '/') + ")" : string.Empty,
                RegexOptions.IgnoreCase);
            markdown = Regex.Replace(markdown, @"<en-media[^>]*/?>", string.Empty, RegexOptions.IgnoreCase);
            yield return new ImportedFile(title, markdown.TrimEnd() + Environment.NewLine);
        }
    }

    private static string ConvertWikiLinks(string content, string file, string baseDirectory,
        string vaultRoot, string attachmentsRoot, AttachmentCounter attachments)
    {
        content = Regex.Replace(content, @"!\[\[([^\]]+)\]\]", match =>
        {
            var target = match.Groups[1].Value.Split('|')[0].Trim();
            var source = FindAttachment(target, Path.GetDirectoryName(file)!, baseDirectory);
            if (source is null)
                return "![](" + Path.GetFileName(target) + ")";
            var name = Path.GetFileName(source);
            var destination = UniquePath(Path.Combine(attachmentsRoot, name));
            Directory.CreateDirectory(attachmentsRoot);
            File.Copy(source, destination, overwrite: false);
            attachments.Value++;
            return "![](" + Path.GetRelativePath(vaultRoot, destination).Replace('\\', '/') + ")";
        });
        content = Regex.Replace(content, @"\[\[([^\]]+)\]\]", match =>
        {
            var parts = match.Groups[1].Value.Split('|');
            var label = parts.Length > 1 ? parts[1] : parts[0];
            return "[" + label + "](" + Uri.EscapeDataString(SafeName(parts[0].Trim())) + ".md)";
        });
        return content;
    }

    private static string? FindAttachment(string target, string directory, string baseDirectory)
    {
        var name = Path.GetFileName(target.Replace('/', Path.DirectorySeparatorChar));
        foreach (var root in new[] { directory, baseDirectory })
        {
            var direct = Path.Combine(root, name);
            if (File.Exists(direct))
                return direct;
            var found = Directory.EnumerateFiles(root, name, SearchOption.AllDirectories).FirstOrDefault();
            if (found is not null)
                return found;
        }
        return null;
    }

    private static string ReadDocx(string file)
    {
        using var archive = ZipFile.OpenRead(file);
        var entry = archive.GetEntry("word/document.xml") ??
                    throw new InvalidDataException("DOCX не содержит word/document.xml");
        using var stream = entry.Open();
        var document = XDocument.Load(stream);
        XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var builder = new StringBuilder();
        foreach (var paragraph in document.Descendants(word + "p"))
        {
            foreach (var run in paragraph.Descendants(word + "t"))
                builder.Append(run.Value);
            builder.AppendLine();
        }
        return builder.ToString();
    }

    private static string? ReadDocxTitle(string file)
    {
        try
        {
            using var archive = ZipFile.OpenRead(file);
            var entry = archive.GetEntry("docProps/core.xml");
            if (entry is null)
                return null;
            using var stream = entry.Open();
            var document = XDocument.Load(stream);
            return document.Descendants().FirstOrDefault(element =>
                element.Name.LocalName == "title")?.Value;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Dictionary<string, string> ReadFrontMatter(string content)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!content.StartsWith("---", StringComparison.Ordinal))
            return result;
        var end = content.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0)
            return result;
        foreach (var line in content[3..end].Split('\n'))
        {
            var separator = line.IndexOf(':');
            if (separator <= 0)
                continue;
            result[line[..separator].Trim()] = line[(separator + 1)..].Trim();
        }
        return result;
    }

    private static string HtmlToMarkdown(string html)
    {
        var text = Regex.Replace(html, @"(?is)<(script|style)[^>]*>.*?</\1>", string.Empty);
        text = Regex.Replace(text, @"(?i)<br\s*/?>", "\n");
        text = Regex.Replace(text, @"(?i)</(p|div|h[1-6]|li|tr)>", "\n");
        text = Regex.Replace(text, @"(?i)<img[^>]*src=""([^""]+)""[^>]*/?>", "![]($1)");
        text = Regex.Replace(text, @"(?is)<a[^>]*href=""([^""]+)""[^>]*>(.*?)</a>", "[$2]($1)");
        text = Regex.Replace(text, @"(?i)<(b|strong)>(.*?)</\1>", "**$2**", RegexOptions.Singleline);
        text = Regex.Replace(text, @"(?i)<(i|em)>(.*?)</\1>", "*$2*", RegexOptions.Singleline);
        text = Regex.Replace(text, @"(?i)<li[^>]*>", "- ");
        text = Regex.Replace(text, @"(?s)<[^>]+>", string.Empty);
        return WebUtility.HtmlDecode(text).Trim();
    }

    private static string ExtractTag(string html, string tag) =>
        Regex.Match(html, @"(?is)<" + tag + @"[^>]*>(.*?)</" + tag + @">")
            .Groups[1].Value.Trim();

    private static string MimeExtension(string mime) => mime.ToLowerInvariant() switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "image/gif" => ".gif",
        "application/pdf" => ".pdf",
        _ => ".bin"
    };

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
            return path;
        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var number = 2; ; number++)
        {
            var candidate = Path.Combine(directory, name + "-" + number + extension);
            if (!File.Exists(candidate))
                return candidate;
        }
    }

    private static string SafeName(string name)
    {
        var cleaned = string.Join('_', name.Trim()
            .Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Length == 0 ? "imported" : cleaned;
    }

    private sealed record ImportedFile(string Name, string Content);

    private sealed class AttachmentCounter
    {
        public int Value;
    }
}
