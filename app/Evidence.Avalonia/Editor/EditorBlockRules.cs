using CodeWF.Avalonia.Markdown.Editor.Controls.Wysiwyg;

namespace Evidence.Editor;

internal static class EditorBlockRules
{
        public static bool IsBlankStructured(MarkdownBlockModel block)
    {
        if (block.Kind is MarkdownBlockKind.Code or MarkdownBlockKind.Raw or MarkdownBlockKind.Table)
            return false;
        var text = block.Text ?? string.Empty;
        var markerOnly = text.Trim() is ">" or "- [ ]" or "- [x]" or "- " or "* " or "+ ";
        if (!string.IsNullOrWhiteSpace(text) && !markerOnly)
            return false;
        if (block.Kind is MarkdownBlockKind.Quote or MarkdownBlockKind.ListItem)
            return true;
        return block.Kind == MarkdownBlockKind.Paragraph && markerOnly;
    }
}
