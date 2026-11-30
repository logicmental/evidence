using System;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using CodeWF.Avalonia.Markdown.Editor.Controls;

namespace Evidence.Editor;

internal static class EditorSelectionPopupFix
{
    private const string PopupFieldName = "_selectionBarPopup";

    private static readonly FieldInfo? PopupField =
        typeof(MarkdownLiveEditorView).GetField(PopupFieldName,
            BindingFlags.Instance | BindingFlags.NonPublic);

    public static void Apply(MarkdownLiveEditorView editor)
    {
        if (PopupField is null || PopupField.GetValue(editor) is not null)
            return;
        
        
        PopupField.SetValue(editor, new Popup
        {
            PlacementTarget = editor,
            Placement = PlacementMode.Top,
            IsLightDismissEnabled = true,
            OverlayDismissEventPassThrough = true,
            OverlayInputPassThroughElement = editor,
            ShouldUseOverlayLayer = false,
            Child = new Avalonia.Controls.Border()
        });
    }
}
