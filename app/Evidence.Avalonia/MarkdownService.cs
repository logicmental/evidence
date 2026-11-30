using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Evidence;

internal interface IMarkdownService
{
    MarkdownDocument Parse(string markdown);
    string RenderHtml(string markdown);
    string RenderPlainText(string markdown);
    IReadOnlyList<string> ExtractWikiLinks(string markdown);
}

internal sealed class MarkdownService : IMarkdownService
{
    private static readonly Regex WikiLinkPattern = new("\\[\\[([^]|#]+)(?:\\|([^]]+))?\\]\\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex HtmlTagPattern = new("<[^>]+>", RegexOptions.Compiled);
    
    
    
    private readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .Build();

    public MarkdownService()
    {
    }

    public MarkdownDocument Parse(string markdown) => global::Markdig.Markdown.Parse(markdown, _pipeline);

    public string RenderHtml(string markdown)
    {
        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        _pipeline.Setup(renderer);
        renderer.Render(Parse(markdown));
        writer.Flush();
        return writer.ToString();
    }

    public string RenderPlainText(string markdown) =>
        WebUtility.HtmlDecode(HtmlTagPattern.Replace(RenderHtml(markdown), string.Empty));

    public IReadOnlyList<string> ExtractWikiLinks(string markdown) =>
        TextBlocks(Parse(markdown)).SelectMany(text => WikiLinkPattern.Matches(text)
                .Select(match => match.Groups[1].Value.Trim()))
            .Where(target => target.Length > 0).ToArray();

    private static IEnumerable<string> TextBlocks(ContainerBlock container)
    {
        foreach (var block in container)
        {
            if (block is ContainerBlock nested)
            {
                foreach (var text in TextBlocks(nested))
                    yield return text;
            }
            else if (block is LeafBlock { Inline: not null } leaf)
            {
                var text = new StringBuilder();
                AppendLiteralText(leaf.Inline, text);
                yield return text.ToString();
            }
        }
    }

    private static void AppendLiteralText(ContainerInline container, StringBuilder text)
    {
        foreach (var inline in container)
        {
            if (inline is LiteralInline literal)
                text.Append(literal.Content.ToString());
            else if (inline is ContainerInline nested)
                AppendLiteralText(nested, text);
        }
    }
}
