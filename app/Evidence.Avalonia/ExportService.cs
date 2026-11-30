using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Evidence;

internal sealed record ExportNote(string Path, string Title, string Content, IReadOnlyList<string> Tags,
    string? BaseDirectory = null,
    IReadOnlyDictionary<string, ExportImageData>? Images = null);

internal sealed class ExportService
{
    private readonly IMarkdownService _markdownService;

    public ExportService(IMarkdownService markdownService) => _markdownService = markdownService;

        public static IReadOnlyList<string> StandaloneFormats { get; } =
        ["md", "txt", "html", "xml", "csv", "pdf", "docx", "doc", "rtf", "epub", "fb2"];

    public async Task ExportAsync(IReadOnlyList<ExportNote> notes, string outputPath,
        IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(outputPath).TrimStart('.').ToLowerInvariant();
        if (extension.Length == 0)
            throw new ArgumentException("The export file extension is missing.", nameof(outputPath));

        var markdown = string.Join("\n\n", notes.Select(note =>
            $"# {note.Title}\n\n" + (note.Tags.Count > 0
                ? $"**Tags:** {string.Join(", ", note.Tags)}\n\n" : "") + note.Content));
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(5);

        switch (extension)
        {
            case "md":
                await File.WriteAllTextAsync(outputPath, markdown, new UTF8Encoding(false), cancellationToken);
                break;
            case "txt":
                await File.WriteAllTextAsync(outputPath, _markdownService.RenderPlainText(markdown),
                    new UTF8Encoding(false), cancellationToken);
                break;
            case "html":
                await File.WriteAllTextAsync(outputPath, _markdownService.RenderHtml(markdown),
                    new UTF8Encoding(false), cancellationToken);
                break;
            case "xml":
                var xml = new System.Xml.Linq.XDocument(new System.Xml.Linq.XElement("notes",
                    notes.Select(note => new System.Xml.Linq.XElement("note",
                        new System.Xml.Linq.XAttribute("path", note.Path),
                        new System.Xml.Linq.XElement("title", note.Title),
                        new System.Xml.Linq.XElement("content", note.Content),
                        new System.Xml.Linq.XElement("tags", note.Tags.Select(tag =>
                            new System.Xml.Linq.XElement("tag", tag)))))));
                await File.WriteAllTextAsync(outputPath, xml.ToString(), new UTF8Encoding(false),
                    cancellationToken);
                break;
            case "csv":
                static string Csv(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
                var csv = "path,title,tags,content\r\n" + string.Join("\r\n", notes.Select(note =>
                    string.Join(',', Csv(note.Path), Csv(note.Title), Csv(string.Join(", ", note.Tags)),
                        Csv(note.Content))));
                await File.WriteAllTextAsync(outputPath, csv, new UTF8Encoding(false), cancellationToken);
                break;
            
            
            case "pdf":
                await Task.Run(() => PdfExporter.Write(BuildDocument(notes), outputPath),
                    cancellationToken);
                progress?.Report(100);
                return;
            case "docx":
                await Task.Run(() => DocxExporter.Write(BuildDocument(notes), outputPath),
                    cancellationToken);
                progress?.Report(100);
                return;
            case "rtf":
                await Task.Run(() => RtfExporter.Write(BuildDocument(notes), outputPath),
                    cancellationToken);
                progress?.Report(100);
                return;
            case "doc":
                
                
                await Task.Run(() => RtfExporter.Write(BuildDocument(notes), outputPath),
                    cancellationToken);
                progress?.Report(100);
                return;
            case "epub":
                await Task.Run(() => EpubExporter.Write(BuildDocument(notes), outputPath),
                    cancellationToken);
                progress?.Report(100);
                return;
            case "fb2":
                await Task.Run(() => Fb2Exporter.Write(BuildDocument(notes), outputPath),
                    cancellationToken);
                progress?.Report(100);
                return;
            default:
                throw new NotSupportedException(
                    $"The export format \".{extension}\" is not supported. " +
                    "Supported formats: " + string.Join(", ", StandaloneFormats.Select(format => "." + format)) + ".");
        }

        progress?.Report(100);
    }

        private static ExportDocument BuildDocument(IReadOnlyList<ExportNote> notes)
    {
        var document = new ExportDocument
        {
            Title = notes.Count == 1 ? notes[0].Title : string.Empty
        };
        foreach (var note in notes)
        {
            var parsed = ExportDocument.FromMarkdown(note.Title, note.Content, note.BaseDirectory, note.Images);
            if (notes.Count > 1)
            {
                document.Blocks.Add(new ExportBlock
                {
                    Kind = ExportBlockKind.Heading1,
                    Runs = [new ExportRun(note.Title, Bold: true)]
                });
            }
            if (note.Tags.Count > 0)
            {
                document.Blocks.Add(new ExportBlock
                {
                    Kind = ExportBlockKind.Paragraph,
                    Runs = [new ExportRun("Tags: " + string.Join(", ", note.Tags), Italic: true)]
                });
            }
            document.Blocks.AddRange(parsed.Blocks);
            if (notes.Count > 1)
                document.Blocks.Add(new ExportBlock { Kind = ExportBlockKind.Separator });
        }
        return document;
    }
}
