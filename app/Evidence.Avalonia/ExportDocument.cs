using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Evidence;

internal enum ExportBlockKind
{
    Heading1,
    Heading2,
    Heading3,
    Paragraph,
    BulletItem,
    NumberedItem,
    Quote,
    Code,
    Image,
    Separator,
    Table
}

internal sealed record ExportImageData(string Name, byte[] Bytes);

internal readonly record struct ExportRun(string Text, bool Bold = false, bool Italic = false,
    bool Monospace = false);

internal sealed class ExportBlock
{
    public ExportBlockKind Kind { get; init; }
    public List<ExportRun> Runs { get; init; } = [];
    public int Number { get; init; }
    public string? ImagePath { get; init; }
    public byte[]? ImageBytes { get; init; }
    public string? ImageName { get; init; }
    public List<List<string>> Rows { get; init; } = [];

    public string Text => string.Concat(Runs.Select(run => run.Text));
}

internal sealed class ExportDocument
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseAutoLinks()
        .Build();

    public string Title { get; init; } = string.Empty;
    public List<ExportBlock> Blocks { get; init; } = [];

    private IReadOnlyDictionary<string, ExportImageData>? Images { get; init; }

    public static ExportDocument FromMarkdown(string title, string markdown, string? baseDirectory,
        IReadOnlyDictionary<string, ExportImageData>? images = null)
    {
        var document = new ExportDocument { Title = title, Images = images };
        var parsed = Markdig.Markdown.Parse(markdown, Pipeline);
        foreach (var block in parsed)
            document.AddBlock(block, baseDirectory);
        return document;
    }

    private void AddBlock(Block block, string? baseDirectory)
    {
        switch (block)
        {
            case HeadingBlock heading:
                Blocks.Add(new ExportBlock
                {
                    Kind = heading.Level switch
                    {
                        1 => ExportBlockKind.Heading1,
                        2 => ExportBlockKind.Heading2,
                        _ => ExportBlockKind.Heading3
                    },
                    Runs = CollectRuns(heading.Inline, baseDirectory)
                });
                break;
            case ParagraphBlock paragraph:
                AddParagraph(paragraph, baseDirectory);
                break;
            case FencedCodeBlock fenced:
                AddCode(string.Join('\n', fenced.Lines.Lines
                    .Take(fenced.Lines.Count)
                    .Select(line => line.ToString())));
                break;
            case CodeBlock code:
                AddCode(string.Join('\n', code.Lines.Lines
                    .Take(code.Lines.Count)
                    .Select(line => line.ToString())));
                break;
            case ListBlock list:
                AddList(list, baseDirectory);
                break;
            case QuoteBlock quote:
                foreach (var child in quote)
                {
                    if (child is ParagraphBlock quoteParagraph)
                    {
                        Blocks.Add(new ExportBlock
                        {
                            Kind = ExportBlockKind.Quote,
                            Runs = CollectRuns(quoteParagraph.Inline, baseDirectory)
                        });
                    }
                    else
                    {
                        AddBlock(child, baseDirectory);
                    }
                }
                break;
            case Table table:
                AddTable(table);
                break;
            case ThematicBreakBlock:
                Blocks.Add(new ExportBlock { Kind = ExportBlockKind.Separator });
                break;
            case ContainerBlock container:
                foreach (var child in container)
                    AddBlock(child, baseDirectory);
                break;
        }
    }

    private void AddParagraph(ParagraphBlock paragraph, string? baseDirectory)
    {
        var image = FindImage(paragraph.Inline, baseDirectory, Images);
        if (image is not null)
        {
            Blocks.Add(new ExportBlock
            {
                Kind = ExportBlockKind.Image,
                ImagePath = image.Value.Key,
                ImageBytes = image.Value.Bytes,
                ImageName = image.Value.Name
            });
            return;
        }
        var runs = CollectRuns(paragraph.Inline, baseDirectory);
        if (runs.Any(run => run.Text.Trim().Length > 0))
            Blocks.Add(new ExportBlock { Kind = ExportBlockKind.Paragraph, Runs = runs });
    }

    private void AddCode(string text)
    {
        Blocks.Add(new ExportBlock
        {
            Kind = ExportBlockKind.Code,
            Runs = [new ExportRun(text.Replace("\t", "    "), Monospace: true)]
        });
    }

    private void AddList(ListBlock list, string? baseDirectory)
    {
        var number = 1;
        foreach (var item in list)
        {
            if (item is not ListItemBlock listItem)
                continue;
            var runs = new List<ExportRun>();
            foreach (var child in listItem)
            {
                if (child is ParagraphBlock paragraph)
                    runs.AddRange(CollectRuns(paragraph.Inline, baseDirectory));
                else if (child is ListBlock nested)
                    AddList(nested, baseDirectory);
            }
            Blocks.Add(new ExportBlock
            {
                Kind = list.IsOrdered ? ExportBlockKind.NumberedItem : ExportBlockKind.BulletItem,
                Runs = runs,
                Number = number++
            });
        }
    }

    private void AddTable(Table table)
    {
        var rows = new List<List<string>>();
        foreach (var row in table.OfType<TableRow>())
        {
            var cells = new List<string>();
            foreach (var cell in row.OfType<TableCell>())
            {
                var text = new StringBuilder();
                if (cell is ContainerBlock container)
                {
                    foreach (var child in container.OfType<ParagraphBlock>())
                        text.Append(string.Concat(CollectRuns(child.Inline, null).Select(run => run.Text)));
                }
                cells.Add(text.ToString().Trim());
            }
            rows.Add(cells);
        }
        if (rows.Count > 0)
            Blocks.Add(new ExportBlock { Kind = ExportBlockKind.Table, Rows = rows });
    }

    private static (string Key, byte[]? Bytes, string Name)? FindImage(ContainerInline? inline,
        string? baseDirectory, IReadOnlyDictionary<string, ExportImageData>? images)
    {
        if (inline is null)
            return null;
        foreach (var child in inline)
        {
            if (child is LinkInline { IsImage: true } link)
            {
                var image = Resolve(link.Url, baseDirectory, images);
                if (image is not null)
                    return image;
            }
            if (child is ContainerInline container &&
                FindImage(container, baseDirectory, images) is { } nested)
                return nested;
        }
        return null;
    }

    private static (string Key, byte[]? Bytes, string Name)? Resolve(string? url, string? baseDirectory,
        IReadOnlyDictionary<string, ExportImageData>? images)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;
        if (images is not null && images.TryGetValue(url, out var memory))
            return (url, memory.Bytes, memory.Name);
        if (url.Contains("://", StringComparison.Ordinal))
            return null;
        try
        {
            var target = Uri.UnescapeDataString(url.Trim('<', '>'));
            var full = Path.IsPathRooted(target) ? target : Path.Combine(baseDirectory ?? string.Empty, target);
            full = Path.GetFullPath(full);
            
            
            if (SecureAttachmentService.IsEncrypted(full))
                return null;
            return File.Exists(full) ? (full, null, Path.GetFileName(full)) : null;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or
                                           PathTooLongException or IOException)
        {
            return null;
        }
    }

    private static List<ExportRun> CollectRuns(ContainerInline? inline, string? baseDirectory)
    {
        var runs = new List<ExportRun>();
        if (inline is null)
            return runs;
        Append(inline, runs, bold: false, italic: false, baseDirectory);
        return runs;
    }

    private static void Append(ContainerInline container, List<ExportRun> runs, bool bold, bool italic,
        string? baseDirectory)
    {
        foreach (var child in container)
        {
            switch (child)
            {
                case LiteralInline literal:
                    runs.Add(new ExportRun(literal.Content.ToString(), bold, italic));
                    break;
                case CodeInline code:
                    runs.Add(new ExportRun(code.Content, bold, italic, Monospace: true));
                    break;
                case EmphasisInline emphasis:
                    var isBold = bold || emphasis.DelimiterCount >= 2;
                    var isItalic = italic || emphasis.DelimiterCount == 1;
                    Append(emphasis, runs, isBold, isItalic, baseDirectory);
                    break;
                case LinkInline link when !link.IsImage:
                    Append(link, runs, bold, italic, baseDirectory);
                    break;
                case LinkInline image when image.IsImage:
                    runs.Add(new ExportRun(image.Title ?? image.Url ?? string.Empty, bold, italic));
                    break;
                case LineBreakInline:
                    runs.Add(new ExportRun(" ", bold, italic));
                    break;
                case ContainerInline nested:
                    Append(nested, runs, bold, italic, baseDirectory);
                    break;
            }
        }
    }
}

internal static class ExportImageAccess
{
    public static string Extension(ExportBlock block) =>
        Path.GetExtension(block.ImageName ?? block.ImagePath ?? string.Empty).ToLowerInvariant();

    public static bool TryRead(ExportBlock block, out byte[] bytes)
    {
        if (block.ImageBytes is not null)
        {
            bytes = block.ImageBytes;
            return true;
        }
        if (block.ImagePath is not null && File.Exists(block.ImagePath))
        {
            try
            {
                bytes = File.ReadAllBytes(block.ImagePath);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
        bytes = [];
        return false;
    }
}
