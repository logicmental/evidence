using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CodeWF.Avalonia.Markdown.Editor.Controls.Wysiwyg;
using Evidence;
using Evidence.Editor;
using Xunit;

namespace Evidence.Avalonia.Tests;

public sealed class EditorBlockTests
{
    [Fact]
    public void AttachmentUrlIsSafeAfterBlockRewrite()
    {
        var escaped = MediaLinkHelper.Escape("attachments/надпись (1).gif");
        Assert.Contains("%20", escaped);
        Assert.Contains("%281%29", escaped);
        Assert.DoesNotContain(" ", escaped);

        var markdown = $"![надпись.gif](<{escaped}>)";
        var rewritten = MarkdownBlockParser.Write(MarkdownBlockParser.Parse(markdown));
        Assert.Contains(escaped, rewritten);
        Assert.Single(MarkdownBlockParser.Parse(rewritten));
    }

    [Fact]
    public void MediaReferenceWithSpacesIsNormalizedBeforeMove()
    {
        var directory = Path.Combine(Path.GetTempPath(), "evidence-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var fullPath = Path.Combine(directory, "надпись (1).gif");
            var line = "![надпись.gif](надпись (1).gif)";
            var normalized = MediaLinkHelper.NormalizeReference(line, directory, fullPath);
            Assert.Contains("%20%281%29", normalized);
            Assert.Contains("(<", normalized);
            Assert.Equal(line, MediaLinkHelper.NormalizeReference(line, directory,
                Path.Combine(directory, "другое.gif")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void SplitQuoteKeepsQuotePrefixOnBothParts()
    {
        var blocks = MarkdownBlockParser.Parse("> first\n> second");
        Assert.NotEmpty(blocks);
        var model = blocks[0];
        Assert.Equal(MarkdownBlockKind.Quote, model.Kind);
        var text = model.Text ?? string.Empty;
        var caret = text.IndexOf(' ', StringComparison.Ordinal) + 1;
        model.Text = text[..caret];
        blocks.Insert(1, new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Quote,
            QuoteDepth = model.QuoteDepth,
            Text = text[caret..]
        });

        var markdown = MarkdownBlockParser.Write(blocks);
        Assert.All(markdown.Split('\n').Where(line => line.Length > 0),
            line => Assert.StartsWith(">", line));
    }

    [Fact]
    public void ParagraphInsertedBeforeTaskKeepsTaskIntact()
    {
        var blocks = MarkdownBlockParser.Parse("before\n\n- [ ] task");
        blocks.Insert(1, new MarkdownBlockModel { Kind = MarkdownBlockKind.Paragraph });

        var markdown = MarkdownBlockParser.Write(blocks);
        var reparsed = MarkdownBlockParser.Parse(markdown);
        var task = Assert.Single(reparsed, block => block.Kind == MarkdownBlockKind.ListItem && block.IsTask);
        Assert.Equal("task", task.Text);
        Assert.Contains("- [ ] task", markdown);
    }

    [Fact]
    public void QuoteHardBreakSurvivesBlockRewrite()
    {
        var blocks = MarkdownBlockParser.Parse("> first\n> second");
        var quote = Assert.Single(blocks);
        Assert.Equal(MarkdownBlockKind.Quote, quote.Kind);
        quote.Text = "first  \nsecond";

        var markdown = MarkdownBlockParser.Write(blocks);
        Assert.Contains("  \n", markdown);
        Assert.Contains("> second", markdown);
    }

    [Fact]
    public void TaskItemCanBeConvertedToParagraphWithoutSourceEditor()
    {
        var blocks = MarkdownBlockParser.Parse("- [ ] task");
        var task = Assert.Single(blocks);
        Assert.True(task.IsTask);
        task.Kind = MarkdownBlockKind.Paragraph;
        task.IsTask = false;
        task.IsChecked = false;

        var markdown = MarkdownBlockParser.Write(blocks);
        Assert.DoesNotContain("- [ ]", markdown);
        Assert.Contains("task", markdown);
    }

    [Fact]
    public void QuoteMarkerCanBeClearedWithoutLosingText()
    {
        var blocks = MarkdownBlockParser.Parse("> quoted text");
        var quote = Assert.Single(blocks);
        Assert.Equal(MarkdownBlockKind.Quote, quote.Kind);
        quote.Kind = MarkdownBlockKind.Paragraph;
        quote.QuoteDepth = 0;

        var markdown = MarkdownBlockParser.Write(blocks);
        Assert.DoesNotContain(">", markdown);
        Assert.Contains("quoted text", markdown);
    }

    [Fact]
    public void EmptyQuoteCanBeRemovedFromBlockList()
    {
        var blocks = MarkdownBlockParser.Parse("before\n\nafter");
        blocks.Insert(1, new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Quote,
            QuoteDepth = 1
        });

        blocks.RemoveAt(1);
        var markdown = MarkdownBlockParser.Write(blocks);
        Assert.DoesNotContain(">", markdown);
        Assert.Contains("before", markdown);
        Assert.Contains("after", markdown);
    }

    [Fact]
    public void ParagraphCanBeInsertedAfterCodeBlock()
    {
        var blocks = MarkdownBlockParser.Parse("```csharp\nvar x = 1;\n```");
        var code = Assert.Single(blocks);
        Assert.Equal(MarkdownBlockKind.Code, code.Kind);
        blocks.Insert(1, new MarkdownBlockModel { Kind = MarkdownBlockKind.Paragraph, Text = "after" });

        var markdown = MarkdownBlockParser.Write(blocks);
        var reparsed = MarkdownBlockParser.Parse(markdown);
        Assert.Contains(reparsed, block => block.Kind == MarkdownBlockKind.Code);
        Assert.Contains(reparsed, block => block.Kind == MarkdownBlockKind.Paragraph &&
                                            block.Text == "after");
    }

    [Fact]
    public void TableBlockSurvivesWriteAndParse()
    {
        var blocks = MarkdownBlockParser.Parse("before");
        blocks.Add(new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Table,
            HasHeader = true,
            Alignments = Enumerable.Repeat(TableCellAlignment.None, 2).ToList(),
            Cells = Enumerable.Range(0, 3)
                .Select(row => new List<string> { $"A{row}", $"B{row}" })
                .ToList()
        });

        var parsed = MarkdownBlockParser.Parse(MarkdownBlockParser.Write(blocks));
        var table = Assert.Single(parsed, block => block.Kind == MarkdownBlockKind.Table);
        Assert.True(table.HasHeader);
        Assert.Equal(3, table.Cells.Count);
        Assert.All(table.Cells, row => Assert.Equal(2, row.Count));
    }

    [Fact]
    public void EditorMutationFacadePassesVersionGuardForTestedEngine()
    {
        Assert.Equal("12.2.48", EditorMutationFacade.Instance.DetectedEngineVersion);
        Assert.True(EditorMutationFacade.Instance.IsAvailable);
    }

    [Fact]
    public void BlankQuoteIsDetectedEvenWhenPackageLeavesWhitespace()
    {
        Assert.True(EditorBlockRules.IsBlankStructured(new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Quote,
            Text = string.Empty
        }));
        Assert.True(EditorBlockRules.IsBlankStructured(new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Quote,
            Text = "  \n"
        }));
        Assert.True(EditorBlockRules.IsBlankStructured(new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Paragraph,
            Text = ">"
        }));
        Assert.False(EditorBlockRules.IsBlankStructured(new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Quote,
            Text = "text"
        }));
        Assert.False(EditorBlockRules.IsBlankStructured(new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Paragraph,
            Text = string.Empty
        }));
        Assert.False(EditorBlockRules.IsBlankStructured(new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Paragraph,
            Text = "regular paragraph"
        }));
    }
}
