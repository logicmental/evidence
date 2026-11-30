using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml.Linq;

namespace Evidence;

internal static class Fb2Exporter
{
    private static readonly XNamespace Fb = "http://www.gribuser.ru/xml/fictionbook/2.0";
    private static readonly XNamespace Link = "http://www.w3.org/1999/xlink";

    public static void Write(ExportDocument document, string outputPath)
    {
        var title = document.Title.Length > 0 ? document.Title : "evidence";
        var images = new List<XElement>();
        var binaries = new List<XElement>();
        var section = new XElement(Fb + "section",
            new XElement(Fb + "title", new XElement(Fb + "p", title)));
        foreach (var block in document.Blocks)
            section.Add(Block(block, images, binaries));

        var root = new XElement(Fb + "FictionBook",
            new XAttribute(XNamespace.Xmlns + "l", Link.NamespaceName),
            new XElement(Fb + "description",
                new XElement(Fb + "title-info",
                    new XElement(Fb + "book-title", title),
                    new XElement(Fb + "lang", "en")),
                new XElement(Fb + "document-info",
                    new XElement(Fb + "program-used", "evidence"),
                    new XElement(Fb + "date",
                        new XAttribute("value", DateTime.UtcNow.ToString("yyyy-MM-dd")),
                        DateTime.UtcNow.ToString("yyyy-MM-dd")))),
            new XElement(Fb + "body", section));
        foreach (var binary in binaries)
            root.Add(binary);

        var xml = new XDocument(new XDeclaration("1.0", "utf-8", "no"), root);
        File.WriteAllText(outputPath, xml.ToString(), new UTF8Encoding(false));
    }

    private static XElement Block(ExportBlock block, List<XElement> images,
        List<XElement> binaries)
    {
        switch (block.Kind)
        {
            case ExportBlockKind.Heading1:
            case ExportBlockKind.Heading2:
            case ExportBlockKind.Heading3:
                return new XElement(Fb + "subtitle", Paragraph(block.Runs));
            case ExportBlockKind.Paragraph:
            case ExportBlockKind.Quote:
                return new XElement(Fb + "p", Paragraph(block.Runs));
            case ExportBlockKind.BulletItem:
                return new XElement(Fb + "p", "\u2022 ", Paragraph(block.Runs));
            case ExportBlockKind.NumberedItem:
                return new XElement(Fb + "p", block.Number + ". ", Paragraph(block.Runs));
            case ExportBlockKind.Code:
                return new XElement(Fb + "code", block.Text);
            case ExportBlockKind.Separator:
                return new XElement(Fb + "p", "\u2014\u2014\u2014");
            case ExportBlockKind.Image:
                return block.ImagePath is null
                    ? new XElement(Fb + "empty-line")
                    : Image(block, images, binaries);
            case ExportBlockKind.Table:
                return new XElement(Fb + "p", string.Join(" | ",
                    block.Rows.Select(row => string.Join(" | ", row))));
            default:
                return new XElement(Fb + "empty-line");
        }
    }

    private static IEnumerable<object> Paragraph(IReadOnlyList<ExportRun> runs)
    {
        foreach (var run in runs)
        {
            if (run.Text.Length == 0)
                continue;
            object textNode = run.Text;
            if (run.Monospace)
                textNode = new XElement(Fb + "code", run.Text);
            if (run.Italic)
                textNode = new XElement(Fb + "emphasis", textNode);
            if (run.Bold)
                textNode = new XElement(Fb + "strong", textNode);
            yield return textNode;
        }
    }

        private static XElement Image(ExportBlock block, List<XElement> images, List<XElement> binaries)
    {
        var path = block.ImagePath!;
        var existing = images.FirstOrDefault(image =>
            image.Attribute("source")?.Value.Equals(path, StringComparison.OrdinalIgnoreCase) == true);
        if (existing is not null)
            return new XElement(Fb + "image", new XAttribute(Link + "href", "#" + existing.Attribute("id")!.Value));

        if (!ExportImageAccess.TryRead(block, out var bytes))
            return new XElement(Fb + "empty-line");
        var extension = ExportImageAccess.Extension(block).TrimStart('.');
        var mediaType = extension switch
        {
            "jpg" or "jpeg" => "image/jpeg",
            "png" => "image/png",
            "gif" => "image/gif",
            "svg" => "image/svg+xml",
            "webp" => "image/webp",
            _ => "image/png"
        };
        var id = "img" + (images.Count + 1);
        var anchor = new XElement("image", new XAttribute("id", id), new XAttribute("source", path));
        images.Add(anchor);
        binaries.Add(new XElement(Fb + "binary",
            new XAttribute("id", id),
            new XAttribute("content-type", mediaType),
            Convert.ToBase64String(bytes)));
        return new XElement(Fb + "image", new XAttribute(Link + "href", "#" + id));
    }
}
