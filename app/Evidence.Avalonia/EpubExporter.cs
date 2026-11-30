using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;

namespace Evidence;

internal static class EpubExporter
{
    public static void Write(ExportDocument document, string outputPath)
    {
        var images = new List<ExportBlock>();
        var body = new StringBuilder();
        AppendBlocks(body, document.Blocks, images);

        var title = document.Title.Length > 0 ? document.Title : "evidence";
        using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        
        WriteEntry(archive, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        WriteEntry(archive, "META-INF/container.xml", Container());
        WriteEntry(archive, "OEBPS/content.opf", Package(title, images.Count));
        WriteEntry(archive, "OEBPS/nav.xhtml", Navigation(title));
        WriteEntry(archive, "OEBPS/style.css", Style());
        WriteEntry(archive, "OEBPS/text/chapter.xhtml", Chapter(title, body.ToString()));
        for (var index = 0; index < images.Count; index++)
        {
            var image = images[index];
            var entry = archive.CreateEntry("OEBPS/images/image" + (index + 1) +
                ExportImageAccess.Extension(image), CompressionLevel.Optimal);
            using var target = entry.Open();
            if (ExportImageAccess.TryRead(image, out var bytes))
                target.Write(bytes);
        }
    }

    private static void AppendBlocks(StringBuilder xhtml, IReadOnlyList<ExportBlock> blocks,
        List<ExportBlock> images)
    {
        var listKind = ExportBlockKind.Paragraph;
        foreach (var block in blocks)
        {
            var isList = block.Kind is ExportBlockKind.BulletItem or ExportBlockKind.NumberedItem;
            if (listKind != ExportBlockKind.Paragraph && (!isList || block.Kind != listKind))
            {
                xhtml.Append(listKind == ExportBlockKind.BulletItem ? "</ul>" : "</ol>");
                listKind = ExportBlockKind.Paragraph;
            }
            if (isList && listKind == ExportBlockKind.Paragraph)
            {
                listKind = block.Kind;
                xhtml.Append(block.Kind == ExportBlockKind.BulletItem ? "<ul>" : "<ol>");
            }

            switch (block.Kind)
            {
                case ExportBlockKind.Heading1:
                    xhtml.Append("<h1>").Append(Runs(block.Runs)).Append("</h1>");
                    break;
                case ExportBlockKind.Heading2:
                    xhtml.Append("<h2>").Append(Runs(block.Runs)).Append("</h2>");
                    break;
                case ExportBlockKind.Heading3:
                    xhtml.Append("<h3>").Append(Runs(block.Runs)).Append("</h3>");
                    break;
                case ExportBlockKind.Paragraph:
                    xhtml.Append("<p>").Append(Runs(block.Runs)).Append("</p>");
                    break;
                case ExportBlockKind.BulletItem:
                case ExportBlockKind.NumberedItem:
                    xhtml.Append("<li>").Append(Runs(block.Runs)).Append("</li>");
                    break;
                case ExportBlockKind.Quote:
                    xhtml.Append("<blockquote><p>").Append(Runs(block.Runs))
                        .Append("</p></blockquote>");
                    break;
                case ExportBlockKind.Code:
                    xhtml.Append("<pre><code>").Append(SecurityElement.Escape(block.Text))
                        .Append("</code></pre>");
                    break;
                case ExportBlockKind.Separator:
                    xhtml.Append("<hr/>");
                    break;
                case ExportBlockKind.Image:
                    if (block.ImagePath is not null)
                    {
                        var index = images.FindIndex(existing =>
                            existing.ImagePath?.Equals(block.ImagePath, StringComparison.OrdinalIgnoreCase) == true);
                        if (index < 0)
                        {
                            index = images.Count;
                            images.Add(block);
                        }
                        xhtml.Append("<p><img src=\"../images/image").Append(index + 1)
                            .Append(ExportImageAccess.Extension(block))
                            .Append("\" alt=\"\"/></p>");
                    }
                    break;
                case ExportBlockKind.Table:
                    AppendTable(xhtml, block.Rows);
                    break;
            }
        }
        if (listKind != ExportBlockKind.Paragraph)
            xhtml.Append(listKind == ExportBlockKind.BulletItem ? "</ul>" : "</ol>");
    }

    private static void AppendTable(StringBuilder xhtml, IReadOnlyList<List<string>> rows)
    {
        if (rows.Count == 0)
            return;
        xhtml.Append("<table>");
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var tag = rowIndex == 0 ? "th" : "td";
            xhtml.Append("<tr>");
            foreach (var cell in rows[rowIndex])
                xhtml.Append('<').Append(tag).Append('>').Append(SecurityElement.Escape(cell))
                    .Append("</").Append(tag).Append('>');
            xhtml.Append("</tr>");
        }
        xhtml.Append("</table>");
    }

    private static string Runs(IReadOnlyList<ExportRun> runs)
    {
        var builder = new StringBuilder();
        foreach (var run in runs)
        {
            var text = SecurityElement.Escape(run.Text) ?? string.Empty;
            if (run.Monospace)
                text = "<code>" + text + "</code>";
            if (run.Italic)
                text = "<em>" + text + "</em>";
            if (run.Bold)
                text = "<strong>" + text + "</strong>";
            builder.Append(text);
        }
        return builder.ToString();
    }

    private static string Container() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
        "<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">" +
        "<rootfiles><rootfile full-path=\"OEBPS/content.opf\" " +
        "media-type=\"application/oebps-package+xml\"/></rootfiles></container>";

    private static string Package(string title, int imageCount)
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>")
            .Append("<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" ")
            .Append("unique-identifier=\"bookid\"><metadata ")
            .Append("xmlns:dc=\"http://purl.org/dc/elements/1.1/\">")
            .Append("<dc:identifier id=\"bookid\">urn:uuid:")
            .Append(Guid.NewGuid().ToString("D")).Append("</dc:identifier>")
            .Append("<dc:title>").Append(SecurityElement.Escape(title)).Append("</dc:title>")
            .Append("<dc:language>en</dc:language>")
            .Append("<dc:creator>evidence</dc:creator>")
            .Append("<meta property=\"dcterms:modified\">")
            .Append(DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"))
            .Append("</meta></metadata><manifest>")
            .Append("<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>")
            .Append("<item id=\"chapter\" href=\"text/chapter.xhtml\" media-type=\"application/xhtml+xml\"/>")
            .Append("<item id=\"style\" href=\"style.css\" media-type=\"text/css\"/>");
        for (var index = 1; index <= imageCount; index++)
            builder.Append("<item id=\"image").Append(index).Append("\" href=\"images/image").Append(index)
                .Append("\" media-type=\"image/png\"/>");
        builder.Append("</manifest><spine><itemref idref=\"chapter\"/></spine></package>");
        return builder.ToString();
    }

    private static string Navigation(string title) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
        "<!DOCTYPE html><html xmlns=\"http://www.w3.org/1999/xhtml\" " +
        "xmlns:epub=\"http://www.idpf.org/2007/ops\"><head><title>" +
        (SecurityElement.Escape(title) ?? string.Empty) +
        "</title></head><body><nav epub:type=\"toc\"><h1>" +
        (SecurityElement.Escape(title) ?? string.Empty) +
        "</h1><ol><li><a href=\"text/chapter.xhtml\">" +
        (SecurityElement.Escape(title) ?? string.Empty) + "</a></li></ol></nav></body></html>";

    private static string Style() =>
        "body{font-family:Georgia,serif;line-height:1.55;margin:1.2em}h1,h2,h3{font-family:Helvetica,Arial,sans-serif}" +
        "pre{background:#f4f4f6;padding:.6em;overflow-x:auto}code{font-family:Consolas,monospace}" +
        "blockquote{border-left:3px solid #c9c9d1;margin-left:0;padding-left:.9em;color:#444}" +
        "table{border-collapse:collapse}td,th{border:1px solid #c9c9d1;padding:.3em .5em}" +
        "img{max-width:100%}";

    private static string Chapter(string title, string body) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
        "<!DOCTYPE html><html xmlns=\"http://www.w3.org/1999/xhtml\"><head><meta charset=\"utf-8\"/>" +
        "<title>" + (SecurityElement.Escape(title) ?? string.Empty) + "</title>" +
        "<link rel=\"stylesheet\" type=\"text/css\" href=\"../style.css\"/></head><body>" + body +
        "</body></html>";

    private static void WriteEntry(ZipArchive archive, string name, string contents,
        CompressionLevel level = CompressionLevel.Optimal)
    {
        var entry = archive.CreateEntry(name, level);
        using var stream = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(contents);
        stream.Write(bytes, 0, bytes.Length);
    }
}
