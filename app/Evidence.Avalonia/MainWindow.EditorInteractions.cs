using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CodeWF.Avalonia.Markdown;
using CodeWF.Avalonia.Markdown.Editor.Controls;
using CodeWF.Avalonia.Markdown.Editor.Controls.Wysiwyg;
using CodeWF.Avalonia.Markdown.Editor.Services;
using CodeWF.Avalonia.Markdown.Themes;
using Evidence.Editor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Avalonia.Controls.Notifications;
using Avalonia.Styling;
using SukiUI;
using SukiUI.Controls;
using SukiUI.Dialogs;
using SukiUI.Enums;
using SukiUI.Toasts;

namespace Evidence;

public partial class MainWindow
{
    private void OnEditorHostPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        
        
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            _editorContextPoint = e.GetPosition(_markdownEditor);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !EditorHost.IsEnabled)
            return;
        
        
        if (_readOnly)
        {
            if (e.Source is not Visual readOnlySource ||
                (!IsMediaEmbedSource(readOnlySource) &&
                 readOnlySource.FindAncestorOfType<ScrollBar>(true) is null))
                e.Handled = true;
            return;
        }
        
        if (e.Source is Visual source && IsMediaEmbedSource(source))
            return;
        
        
        if (e.Source is Visual pressed &&
            pressed.FindAncestorOfType<CheckBox>(true) is not null &&
            ToggleTaskAt(e.GetPosition(_markdownEditor)))
        {
            e.Handled = true;
            return;
        }
        EditorEmptyHint.IsVisible = false;
        var point = e.GetPosition(_markdownEditor);
        var blockIndex = FindEditorBlockAt(point);
        var belowContent = blockIndex < 0 && IsPointBelowLastBlock(point);
        Dispatcher.UIThread.Post(() =>
        {
            
            
            
            if (blockIndex >= 0 && blockIndex < _markdownEditor.BlockCount)
            {
                if (!EditorHost.GetVisualDescendants().OfType<TextBox>()
                        .Any(input => input.IsFocused))
                    _markdownEditor.FocusBlock(blockIndex);
                return;
            }
            
            
            if (belowContent)
                FocusLastOrAppendParagraph();
        }, DispatcherPriority.Input);
    }

        private bool IsPointBelowLastBlock(Point point)
    {
        var bottom = _markdownEditor.GetVisualDescendants()
            .OfType<Control>()
            .Where(control => control.GetType().Name == "LazyLiveBlock")
            .Select(control => control.TranslatePoint(new Point(0, control.Bounds.Height), _markdownEditor))
            .Where(origin => origin is not null)
            .Select(origin => origin!.Value.Y)
            .DefaultIfEmpty(0)
            .Max();
        return point.Y >= bottom - 1;
    }

        private void FocusLastOrAppendParagraph()
    {
        if (!_editorMutations.TryGetModels(_markdownEditor, out var models))
            return;
        if (models.Count > 0 && models[^1].Kind == MarkdownBlockKind.Paragraph &&
            !MediaEmbed.LooksLikeMediaReference(models[^1].Text))
        {
            var last = models.Count - 1;
            _markdownEditor.FocusBlock(last);
            var input = EditorHost.GetVisualDescendants().OfType<TextBox>().LastOrDefault();
            if (input is not null)
            {
                var position = input.Text?.Length ?? 0;
                input.CaretIndex = position;
                input.SelectionStart = position;
                input.SelectionEnd = position;
            }
            return;
        }
        var index = models.Count;
        MutateEditorBlocks(list => list.Add(new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Paragraph
        }), index, 0);
    }

        private bool ToggleTaskAt(Point point)
    {
        if (!_editorMutations.TryGetModels(_markdownEditor, out var models))
            return false;
        var index = FindEditorBlockAt(point);
        if (index < 0 || index >= models.Count)
            return false;
        var block = models[index];
        if (block.Kind != MarkdownBlockKind.ListItem || !block.IsTask)
            return false;
        var next = !block.IsChecked;
        return MutateEditorBlocks(list =>
        {
            list[index].IsChecked = next;
        }, index, 0);
    }

        private static bool IsMediaEmbedSource(Visual source)
    {
        for (Visual? current = source; current is not null; current = current.GetVisualParent())
        {
            if (current is StyledElement element &&
                (element.Classes.Contains("embed-image") || element.Classes.Contains("embed-player") ||
                 element.Classes.Contains("embed-video") || element.Classes.Contains("embed-remove") ||
                 element.Classes.Contains("embed-resize") || element.Classes.Contains("embed-resize-hit") ||
                 element.Classes.Contains("embed-drag")))
                return true;
        }
        return false;
    }

        private int FindEditorBlockAt(Point point)
    {
        var blocks = _markdownEditor.GetVisualDescendants()
            .OfType<Control>()
            .Where(control => control.GetType().Name == "LazyLiveBlock")
            .Select(control => (Control: control, Origin: control.TranslatePoint(new Point(0, 0), _markdownEditor)))
            .Where(item => item.Origin is not null)
            .OrderBy(item => item.Origin!.Value.Y)
            .ThenBy(item => item.Origin!.Value.X)
            .ToList();
        for (var index = 0; index < blocks.Count; index++)
        {
            var item = blocks[index];
            var width = Math.Max(item.Control.Bounds.Width, _markdownEditor.Bounds.Width);
            var bounds = new Rect(item.Origin!.Value, new Size(width, item.Control.Bounds.Height));
            if (bounds.Contains(point))
                return index;
        }
        return -1;
    }

    private void OnWindowChromePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (e.Source is Visual source && IsInteractiveChrome(source))
            return;
        BeginMoveDrag(e);
    }

    private void OnWindowChromeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && IsInteractiveChrome(source))
            return;
        ToggleMaximize();
    }

    private static bool IsInteractiveChrome(Visual source) =>
        source.FindAncestorOfType<Button>(true) is not null ||
        source.FindAncestorOfType<ComboBox>(true) is not null;

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void UpdateCaptionButtons()
    {
        if (MaximizeIcon is null)
            return;
        var maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.Data = Geometry.Parse(maximized
            ? "M7 3h12v12H7zM5 7v14h12v-2H7V7z"
            : "M5 5h14v14H5zM7 7v10h10V7z");
        ToolTip.SetTip(MaximizeButton, T(maximized ? "Restore" : "Maximize"));
    }

        private void OnFormatButtonPressed(object? sender, PointerPressedEventArgs e)
    {
        _pendingFormatSelection = CaptureEditorSelection();
    }

    private (int Block, int Start, int End)? CaptureEditorSelection()
    {
        if (_markdownEditor.ActiveBlockIndex < 0)
            return null;
        var input = EditorHost.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.IsFocused);
        return input is null
            ? null
            : (_markdownEditor.ActiveBlockIndex, input.SelectionStart, input.SelectionEnd);
    }

    private void RestoreEditorSelection((int Block, int Start, int End)? selection)
    {
        if (selection is not { } state)
            return;
        _markdownEditor.FocusBlock(state.Block);
        var input = EditorHost.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.IsFocused);
        if (input is null)
            return;
        input.CaretIndex = Math.Min(state.Start, state.End);
        input.SelectionStart = Math.Min(state.Start, state.End);
        input.SelectionEnd = Math.Max(state.Start, state.End);
    }

    private async Task ExecuteFormatAsync(MarkdownEditorAction action)
    {
        if (_readOnly)
            return;
        var selection = _pendingFormatSelection;
        _pendingFormatSelection = null;
        RestoreEditorSelection(selection);
        if (NeedsSelection(action) && !HasFormatSelection(selection))
        {
            
            
            return;
        }
        await _markdownEditor.ExecuteAsync(action);
        
        
        if (action is MarkdownEditorAction.TaskList or MarkdownEditorAction.Quote or
            MarkdownEditorAction.Paragraph or MarkdownEditorAction.Heading1 or
            MarkdownEditorAction.Heading2 or MarkdownEditorAction.UnorderedList or
            MarkdownEditorAction.OrderedList)
        {
            var index = _markdownEditor.ActiveBlockIndex;
            if (index >= 0)
                _markdownEditor.FocusBlock(index);
        }
        
    }

        private async void OnTaskButtonClickedAsync()
    {
        if (_readOnly)
            return;
        var selection = _pendingFormatSelection;
        _pendingFormatSelection = null;
        RestoreEditorSelection(selection);
        if (ToggleTaskList())
            return;
        
        
        await ExecuteFormatAsync(MarkdownEditorAction.TaskList);
    }

        private bool ToggleTaskList()
    {
        if (_readOnly || _currentPath.Length == 0)
            return false;
        if (!_editorMutations.TryGetModels(_markdownEditor, out var models))
            return false;
        var index = ResolveActiveBlockIndex(models.Count);
        if (models.Count == 0)
            return MutateEditorBlocks(list => list.Add(new MarkdownBlockModel
            {
                Kind = MarkdownBlockKind.ListItem,
                IsTask = true
            }), 0, 0);
        if (index < 0 || index >= models.Count)
            index = Math.Clamp(index < 0 ? models.Count - 1 : index, 0, models.Count - 1);
        var block = models[index];
        return MutateEditorBlocks(list =>
        {
            var target = list[index];
            if (target.Kind == MarkdownBlockKind.ListItem && target.IsTask)
                ClearBlockMarker(target);
            else
            {
                target.Kind = MarkdownBlockKind.ListItem;
                target.IsTask = true;
                target.IsChecked = false;
                target.IsOrdered = false;
                target.OrderedNumber = 0;
                target.QuoteDepth = 0;
            }
        }, index, block.Text.Length);
    }

        private int ResolveActiveBlockIndex(int modelCount)
    {
        var index = _markdownEditor.ActiveBlockIndex;
        if (index >= 0 && index < modelCount)
            return index;
        var input = EditorHost.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(box => box.IsFocused);
        if (input is not null)
        {
            var origin = input.TranslatePoint(new Point(0, 0), _markdownEditor);
            if (origin is not null)
            {
                var center = new Point(origin.Value.X + input.Bounds.Width / 2,
                    origin.Value.Y + input.Bounds.Height / 2);
                var byFocus = FindEditorBlockAt(center);
                if (byFocus >= 0 && byFocus < modelCount)
                    return byFocus;
            }
        }
        return index;
    }

    
    
    
    private static bool NeedsSelection(MarkdownEditorAction action) => action is
        MarkdownEditorAction.Bold or MarkdownEditorAction.Italic or
        MarkdownEditorAction.InlineCode or MarkdownEditorAction.Link or
        MarkdownEditorAction.Strikethrough or MarkdownEditorAction.Highlight;

    private bool HasFormatSelection((int Block, int Start, int End)? captured)
    {
        if (captured is { } state && state.Start != state.End)
            return true;
        return EditorHost.GetVisualDescendants().OfType<TextBox>()
            .Any(input => input.IsFocused && input.SelectionStart != input.SelectionEnd);
    }

    private void SetEditorText(string markdown, string? imageBasePath)
    {
        if (_readOnly)
            _readOnlyText = markdown;
        MarkdownEditorHost.Opacity = 0.7;
        _markdownEditor.SetText(markdown, imageBasePath);
        if (_splitView)
        {
            _syncingSourceEditor = true;
            try
            {
                SourceEditorBox.Text = markdown;
            }
            finally
            {
                _syncingSourceEditor = false;
            }
        }
        UpdateEditorEmptyState();
        Dispatcher.UIThread.Post(() => MarkdownEditorHost.Opacity = 1, DispatcherPriority.Background);
    }

    private void UpdateEditorEmptyState()
    {
        if (EditorEmptyHint is null)
            return;
        var empty = CurrentEditorText.Trim().Length == 0 && !_readOnly;
        EditorEmptyHint.IsVisible = empty && !_markdownEditor.IsKeyboardFocusWithin;
    }

    private void UpdateNotesEmptyState()
    {
        if (EmptyNotesState is null)
            return;
        var visible = _notes.Count == 0;
        EmptyNotesState.IsVisible = visible;
        if (!visible)
            return;
        var searching = !string.IsNullOrWhiteSpace(SearchBox.Text);
        EmptyNotesTitle.Text = T(searching ? "Nothing found" : "No notes yet");
        EmptyNotesHint.Text = T(searching
            ? "Try another search or clear the filters"
            : "Create a note or start typing in the editor");
    }

    private void ApplyAppearance(string? appearance, bool save = true)
    {
        _appearance = appearance is "Light" or "Dark" ? appearance : "Default";
        var requested = _appearance switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
        if (Application.Current is not App application)
            return;
        application.RequestedThemeVariant = requested;
        application.Theme.ChangeBaseTheme(requested == ThemeVariant.Default
            ? application.ActualThemeVariant
            : requested);
        if (save)
            SaveSettings();
    }

    private void ToggleAppearance()
    {
        var isDark = (Application.Current?.ActualThemeVariant ?? ThemeVariant.Light) == ThemeVariant.Dark;
        
        ApplyAppearance(isDark ? "Light" : "Dark");
    }

    private void OnNoteThemeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (NoteThemeSelector.SelectedItem is not string theme)
            return;
        ApplyNoteTheme(theme);
    }

    private void ApplyNoteTheme(string theme, bool save = true)
    {
        _noteTheme = NoteThemeNames.Contains(theme) ? theme : MarkdownTypographyThemes.Basic;
        _markdownEditor.TypographyTheme = _noteTheme;
        if (save)
            SaveSettings();
    }

    private void Toast(string message, NotificationType type = NotificationType.Information)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;
        _toastManager.CreateToast()
            .WithTitle(message)
            .OfType(type)
            .Dismiss().After(TimeSpan.FromSeconds(type == NotificationType.Error ? 6 : 3))
            .Dismiss().ByClicking()
            .Queue();
    }

    private void OnEditorMarkdownChanged(object? sender, string markdown)
    {
        if (_loadingNote || _creatingNoteFromEditor)
            return;
        if (string.Equals(markdown, _lastProcessedMarkdown, StringComparison.Ordinal))
            return;
        _lastProcessedMarkdown = markdown;
        if (_readOnly && _currentPath.Length > 0 && !_creatingNoteFromEditor &&
            !string.Equals(markdown, _readOnlyText, StringComparison.Ordinal))
        {
            
            
            _loadingNote = true;
            try
            {
                _markdownEditor.SetText(_readOnlyText, _markdownEditor.ImageBasePath);
                SyncSourceEditor(_readOnlyText);
            }
            finally
            {
                _loadingNote = false;
            }
            StatusLabel.Text = T("Editing is locked. Click to unlock.");
            return;
        }
        
        EditorEmptyHint.IsVisible = false;
        if (_currentPath.Length == 0)
        {
            if (markdown.Trim().Length > 0)
                _ = CreateNoteFromEditorAsync(markdown);
            return;
        }
        SetUnsavedState();
        AnimateTypingGlow();
        SyncSourceEditor(markdown);
        
        
        if (_autoSaveSeconds > 0 && !_autoSaveTimer.IsEnabled)
        {
            _autoSaveTimer.Interval = TimeSpan.FromSeconds(_autoSaveSeconds);
            _autoSaveTimer.Start();
        }
        UpdateCurrentLinks();
    }

    private void SetUnsavedState()
    {
        _dirty = true;
        _saveStateTimer.Stop();
        DirtyIndicator.Text = T("Unsaved");
        DirtyIndicator.Foreground = Application.Current?.FindResource("WarningBrush") as IBrush ?? Brushes.Orange;
        DirtyIndicator.IsVisible = true;
        StatusLabel.Text = T("Unsaved changes");
    }

        private void ShowSavedState(bool automatic)
    {
        DirtyIndicator.Text = T(automatic ? "Saved automatically" : "Saved");
        DirtyIndicator.Foreground = Application.Current?.FindResource("SuccessBrush") as IBrush ?? Brushes.Green;
        DirtyIndicator.IsVisible = true;
        StatusLabel.Text = T("Ready");
        _saveStateTimer.Stop();
        _saveStateTimer.Start();
    }

        private void AnimateTypingGlow()
    {
        if (_typingGlowPosted || EditorTypingGlow is null)
            return;
        _typingGlowPosted = true;
        EditorTypingGlow.Opacity = 0.9;
        Dispatcher.UIThread.Post(() =>
        {
            _typingGlowPosted = false;
            EditorTypingGlow.Opacity = 0;
        }, DispatcherPriority.Background);
    }

}
