using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;

namespace Evidence;

internal static class DocxExporter
{
    private const long EmuPerPixel = 9525;
    private const long MaxImageWidthEmu = 5_486_400; 

    public static void Write(ExportDocument document, string outputPath)
    {
        var images = new List<ExportBlock>();
        var body = new StringBuilder();
        foreach (var block in document.Blocks)
            AppendBlock(body, document, block, images);

        using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        WriteEntry(archive, "[Content_Types].xml", ContentTypes(images));
        WriteEntry(archive, "_rels/.rels", RootRelationships());
        WriteEntry(archive, "word/document.xml", Document(body.ToString()));
        WriteEntry(archive, "word/_rels/document.xml.rels", DocumentRelationships(images));
        WriteEntry(archive, "word/styles.xml", Styles());
        WriteEntry(archive, "docProps/core.xml", CoreProperties(document.Title));
        for (var index = 0; index < images.Count; index++)
        {
            var image = images[index];
            var entry = archive.CreateEntry("word/media/image" + (index + 1) + ExportImageAccess.Extension(image),
                CompressionLevel.Optimal);
            using var target = entry.Open();
            if (ExportImageAccess.TryRead(image, out var bytes))
                target.Write(bytes);
        }
    }

    private static void AppendBlock(StringBuilder xml, ExportDocument document, ExportBlock block,
        List<ExportBlock> images)
    {
        switch (block.Kind)
        {
            case ExportBlockKind.Heading1:
                AppendParagraph(xml, block.Runs, style: "Title");
                break;
            case ExportBlockKind.Heading2:
                AppendParagraph(xml, block.Runs, style: "Heading1");
                break;
            case ExportBlockKind.Heading3:
                AppendParagraph(xml, block.Runs, style: "Heading2");
                break;
            case ExportBlockKind.Paragraph:
                AppendParagraph(xml, block.Runs, style: null);
                break;
            case ExportBlockKind.BulletItem:
                AppendParagraph(xml, [new ExportRun("\u2022  "), .. block.Runs], style: null, indent: 360);
                break;
            case ExportBlockKind.NumberedItem:
                AppendParagraph(xml, [new ExportRun(block.Number + ".  "), .. block.Runs], style: null,
                    indent: 360);
                break;
            case ExportBlockKind.Quote:
                AppendParagraph(xml, block.Runs, style: "Quote");
                break;
            case ExportBlockKind.Code:
                foreach (var line in block.Text.Split('\n'))
                    AppendParagraph(xml, [new ExportRun(line.Length == 0 ? " " : line, Monospace: true)],
                        style: "Code");
                break;
            case ExportBlockKind.Separator:
                AppendParagraph(xml, [new ExportRun("\u2014\u2014\u2014")], style: null);
                break;
            case ExportBlockKind.Image:
                if (block.ImagePath is not null)
                    AppendImage(xml, block, images);
                break;
            case ExportBlockKind.Table:
                AppendTable(xml, block.Rows);
                break;
        }
    }

    private static void AppendParagraph(StringBuilder xml, IReadOnlyList<ExportRun> runs, string? style,
        int indent = 0)
    {
        xml.Append("<w:p><w:pPr>");
        if (style is not null)
            xml.Append("<w:pStyle w:val=\"").Append(style).Append("\"/>");
        if (indent > 0)
            xml.Append("<w:ind w:left=\"").Append(indent).Append("\"/>");
        xml.Append("</w:pPr>");
        foreach (var run in runs)
            AppendRun(xml, run);
        xml.Append("</w:p>");
    }

    private static void AppendRun(StringBuilder xml, ExportRun run)
    {
        if (run.Text.Length == 0)
            return;
        xml.Append("<w:r><w:rPr>");
        if (run.Monospace)
            xml.Append("<w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\"/>");
        if (run.Bold)
            xml.Append("<w:b/>");
        if (run.Italic)
            xml.Append("<w:i/>");
        xml.Append("</w:rPr><w:t xml:space=\"preserve\">");
        xml.Append(Escape(run.Text));
        xml.Append("</w:t></w:r>");
    }

    private static void AppendImage(StringBuilder xml, ExportBlock block, List<ExportBlock> images)
    {
        var index = images.FindIndex(existing =>
            existing.ImagePath?.Equals(block.ImagePath, StringComparison.OrdinalIgnoreCase) == true);
        if (index < 0)
        {
            index = images.Count;
            images.Add(block);
        }
        var (width, height) = ImageSize(block);
        var cx = Math.Min(width * EmuPerPixel, MaxImageWidthEmu);
        var cy = (long)(cx * (double)height / Math.Max(1, width));
        xml.Append("<w:p><w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">")
            .Append("<wp:extent cx=\"").Append(cx).Append("\" cy=\"").Append(cy).Append("\"/>")
            .Append("<wp:docPr id=\"").Append(index + 1).Append("\" name=\"Picture ").Append(index + 1)
            .Append("\"/>")
            .Append("<a:graphic xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">")
            .Append("<a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">")
            .Append("<pic:pic xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">")
            .Append("<pic:nvPicPr><pic:cNvPr id=\"").Append(index + 1).Append("\" name=\"image")
            .Append(index + 1).Append("\"/><pic:cNvPicPr/></pic:nvPicPr>")
            .Append("<pic:blipFill><a:blip r:embed=\"rIdImage").Append(index + 1)
            .Append("\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>")
            .Append("<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"").Append(cx)
            .Append("\" cy=\"").Append(cy).Append("\"/></a:xfrm>")
            .Append("<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>")
            .Append("</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>");
    }

    private static void AppendTable(StringBuilder xml, IReadOnlyList<List<string>> rows)
    {
        if (rows.Count == 0)
            return;
        var columns = rows.Max(row => row.Count);
        xml.Append("<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/>")
            .Append("<w:tblW w:w=\"0\" w:type=\"auto\"/></w:tblPr>");
        foreach (var row in rows)
        {
            xml.Append("<w:tr>");
            for (var column = 0; column < columns; column++)
            {
                var text = column < row.Count ? row[column] : string.Empty;
                xml.Append("<w:tc><w:tcPr><w:tcW w:w=\"0\" w:type=\"auto\"/></w:tcPr>");
                AppendParagraph(xml, [new ExportRun(text)], style: null);
                xml.Append("</w:tc>");
            }
            xml.Append("</w:tr>");
        }
        xml.Append("</w:tbl><w:p/>");
    }

    private static (int Width, int Height) ImageSize(ExportBlock block)
    {
        try
        {
            if (!ExportImageAccess.TryRead(block, out var bytes))
                return (800, 600);
            using var bitmap = SkiaSharp.SKBitmap.Decode(bytes);
            if (bitmap is not null && bitmap.Width > 0 && bitmap.Height > 0)
                return (bitmap.Width, bitmap.Height);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or
                                           NotSupportedException)
        {
        }
        return (800, 600);
    }

    private static string ContentTypes(List<ExportBlock> images)
    {
        var extensions = images.Select(ExportImageAccess.Extension)
            .Where(extension => !string.IsNullOrEmpty(extension) && extension.Length > 1)
            .Select(extension => extension!.TrimStart('.').ToLowerInvariant())
            .Distinct()
            .ToArray();
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>")
            .Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">")
            .Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>")
            .Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        foreach (var extension in extensions)
            builder.Append("<Default Extension=\"").Append(extension).Append("\" ContentType=\"image/")
                .Append(extension == "jpg" ? "jpeg" : extension).Append("\"/>");
        builder.Append("<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>")
            .Append("<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>")
            .Append("<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>")
            .Append("</Types>");
        return builder.ToString();
    }

    private static string RootRelationships() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
        "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>" +
        "</Relationships>";

    private static string DocumentRelationships(List<ExportBlock> images)
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>")
            .Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">")
            .Append("<Relationship Id=\"rIdStyles\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        for (var index = 0; index < images.Count; index++)
            builder.Append("<Relationship Id=\"rIdImage").Append(index + 1)
                .Append("\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/image")
                .Append(index + 1).Append(ExportImageAccess.Extension(images[index]))
                .Append("\"/>");
        builder.Append("</Relationships>");
        return builder.ToString();
    }

    private static string Document(string body) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
        "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\">" +
        "<w:body>" + body +
        "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/>" +
        "<w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\"/></w:sectPr>" +
        "</w:body></w:document>";

    private static string Styles() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
        "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/>" +
        "<w:rPr><w:sz w:val=\"22\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Title\"><w:name w:val=\"Title\"/><w:basedOn w:val=\"Normal\"/>" +
        "<w:rPr><w:b/><w:sz w:val=\"40\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/>" +
        "<w:pPr><w:spacing w:before=\"240\" w:after=\"80\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"32\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Heading2\"><w:name w:val=\"heading 2\"/><w:basedOn w:val=\"Normal\"/>" +
        "<w:pPr><w:spacing w:before=\"200\" w:after=\"60\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"26\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Quote\"><w:name w:val=\"Quote\"/><w:basedOn w:val=\"Normal\"/>" +
        "<w:pPr><w:ind w:left=\"720\"/></w:pPr><w:rPr><w:i/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Code\"><w:name w:val=\"Code\"/><w:basedOn w:val=\"Normal\"/>" +
        "<w:pPr><w:shd w:val=\"clear\" w:fill=\"F2F2F7\"/></w:pPr>" +
        "<w:rPr><w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\"/><w:sz w:val=\"19\"/></w:rPr></w:style>" +
        "<w:style w:type=\"table\" w:styleId=\"TableGrid\"><w:name w:val=\"Table Grid\"/>" +
        "<w:tblPr><w:tblBorders>" +
        "<w:top w:val=\"single\" w:sz=\"4\" w:color=\"B0B0B8\"/>" +
        "<w:left w:val=\"single\" w:sz=\"4\" w:color=\"B0B0B8\"/>" +
        "<w:bottom w:val=\"single\" w:sz=\"4\" w:color=\"B0B0B8\"/>" +
        "<w:right w:val=\"single\" w:sz=\"4\" w:color=\"B0B0B8\"/>" +
        "<w:insideH w:val=\"single\" w:sz=\"4\" w:color=\"B0B0B8\"/>" +
        "<w:insideV w:val=\"single\" w:sz=\"4\" w:color=\"B0B0B8\"/>" +
        "</w:tblBorders></w:tblPr></w:style>" +
        "</w:styles>";

    private static string CoreProperties(string title) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" " +
        "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" " +
        "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
        "<dc:title>" + Escape(title) + "</dc:title>" +
        "<dc:creator>evidence</dc:creator>" +
        "</cp:coreProperties>";

    private static void WriteEntry(ZipArchive archive, string name, string contents)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(contents);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string Escape(string value) => SecurityElement.Escape(value) ?? string.Empty;
}
