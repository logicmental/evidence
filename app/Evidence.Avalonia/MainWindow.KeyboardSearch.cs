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
    private async void OnMainWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (control && shift && e.Key == Key.F)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (control && shift && e.Key == Key.E)
        {
            await ExportAsync();
            e.Handled = true;
        }
        else if (control && e.Key == Key.N)
        {
            await CreateNoteAsync();
            e.Handled = true;
        }
        else if (control && e.Key == Key.S)
        {
            await SaveNoteAsync();
            e.Handled = true;
        }
        else if (control && e.Key == Key.K)
        {
            await InsertNoteLinkAsync();
            e.Handled = true;
        }
        else if (control && e.Key == Key.L)
        {
            await LockVaultAsync();
            e.Handled = true;
        }
        else if (control && e.Key == Key.Tab)
        {
            await CycleTabAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            e.Handled = true;
        }
        else if (alt && e.Key == Key.Left)
        {
            await GoBackAsync();
            e.Handled = true;
        }
        else if (alt && e.Key == Key.Right)
        {
            await GoForwardAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.F2)
        {
            await RenameNoteAsync();
            e.Handled = true;
        }
        else if (control && e.Key == Key.F && _currentPath.Length > 0)
        {
            EditorSearchPanel.IsVisible = true;
            EditorSearchBox.Focus();
            EditorSearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && EditorSearchPanel.IsVisible)
        {
            CloseEditorSearch();
            e.Handled = true;
        }
    }

    private async Task FindNextInEditorAsync()
    {
        var query = EditorSearchBox.Text?.Trim();
        if (string.IsNullOrEmpty(query))
            return;
        var text = CurrentEditorText;
        if (text.Length == 0)
        {
            StatusLabel.Text = T("No matching text");
            return;
        }

        var start = Math.Clamp(_lastEditorSearchOffset, 0, text.Length);
        var match = text.IndexOf(query, start, StringComparison.CurrentCultureIgnoreCase);
        if (match < 0 && start > 0)
            match = text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        if (match < 0)
        {
            _lastEditorSearchOffset = 0;
            StatusLabel.Text = T("No matching text");
            return;
        }

        var line = text[..match].Count(character => character == '\n') + 1;
        _markdownEditor.NavigateToSourceLine(line, true);
        await Task.Delay(16);
        SelectMatchInEditor(match, query.Length);

        var total = CountOccurrences(text, query);
        var position = CountOccurrences(text[..match], query) + 1;
        _lastEditorSearchOffset = match + Math.Max(query.Length, 1);
        StatusLabel.Text = total > 0
            ? $"{T("Match found")} {position}/{total}"
            : T("Match found");
    }

        private void SelectMatchInEditor(int documentOffset, int length)
    {
        var document = CurrentEditorText;
        var inputs = EditorHost.GetVisualDescendants().OfType<TextBox>()
            .Where(input => input.IsVisible && !string.IsNullOrEmpty(input.Text)).ToArray();
        var ordered = inputs.OrderByDescending(input => input.IsFocused).ToArray();
        foreach (var input in ordered)
        {
            var blockText = input.Text!;
            
            
            for (var offsetInBlock = Math.Min(blockText.Length - 1, documentOffset); offsetInBlock >= 0; offsetInBlock--)
            {
                var blockStart = documentOffset - offsetInBlock;
                if (blockStart < 0 || blockStart + blockText.Length > document.Length)
                    continue;
                if (!document.AsSpan(blockStart, blockText.Length).SequenceEqual(blockText))
                    continue;
                input.Focus();
                input.CaretIndex = offsetInBlock;
                input.SelectionStart = offsetInBlock;
                input.SelectionEnd = Math.Min(blockText.Length, offsetInBlock + length);
                return;
            }
        }
    }

    private static int CountOccurrences(string source, string value)
    {
        if (value.Length == 0)
            return 0;
        var count = 0;
        for (var index = source.IndexOf(value, StringComparison.CurrentCultureIgnoreCase);
             index >= 0;
             index = source.IndexOf(value, index + value.Length, StringComparison.CurrentCultureIgnoreCase))
            count++;
        return count;
    }

        private void OnEditorTextInput(object? sender, TextInputEventArgs e)
    {
        if (_readOnly)
            e.Handled = true;
    }

        private void OnEditorCommandKeyDown(object? sender, KeyEventArgs e)
    {
        
        if (e.Handled)
            return;
        if (!_markdownEditor.IsKeyboardFocusWithin && !EditorHost.IsKeyboardFocusWithin)
            return;
        
        
        if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _ = SaveNoteAsync();
            return;
        }
        if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Control)
        {
            var hasSelection = _markdownEditor.SelectedText.Length > 0 ||
                EditorHost.GetVisualDescendants().OfType<TextBox>()
                    .Any(input => input.SelectionStart != input.SelectionEnd);
            if (!hasSelection)
                return;
            e.Handled = true;
            _ = _markdownEditor.CopyPlainTextAsync();
            return;
        }
        
        if (_readOnly)
        {
            e.Handled = true;
            return;
        }

        
        
        if (TryHandleStructuredBlockKey(e))
            return;

        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            
            
            
            if (EditorHost.GetVisualDescendants().OfType<TextBox>().Any(input => input.IsFocused))
                return;
            if (_markdownEditor.ActiveBlockIndex < 0)
                FocusNoteEditor();
            
        }
    }

        private void OnEditorTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        
        
        TryHandleStructuredBlockKey(e);
    }

        private bool TryHandleStructuredBlockKey(KeyEventArgs e)
    {
        if (_currentPath.Length == 0 || e.KeyModifiers != KeyModifiers.None)
            return false;
        if (!_editorMutations.TryGetModels(_markdownEditor, out var models))
            return false;
        var active = ResolveActiveBlockIndex(models.Count);
        var index = active;
        MarkdownBlockModel? block = active >= 0 && active < models.Count ? models[active] : null;
        if (e.Key == Key.Back &&
            (block is null || !EditorBlockRules.IsBlankStructured(block)))
        {
            
            
            
            
            var focusedIndex = FindFocusedBlockIndex(models);
            if (focusedIndex >= 0 && EditorBlockRules.IsBlankStructured(models[focusedIndex]))
            {
                index = focusedIndex;
                block = models[focusedIndex];
            }
            else if (active < 0)
            {
                var firstBlank = models.FindIndex(EditorBlockRules.IsBlankStructured);
                var lastBlank = models.FindLastIndex(EditorBlockRules.IsBlankStructured);
                if (firstBlank >= 0 && firstBlank == lastBlank)
                {
                    index = lastBlank;
                    block = models[lastBlank];
                }
            }
        }
        if (index < 0 || index >= models.Count || block is null)
            return false;
        var text = block.Text ?? string.Empty;
        var structured = block.Kind is MarkdownBlockKind.Quote or MarkdownBlockKind.ListItem;
        
        
        var blankStructured = EditorBlockRules.IsBlankStructured(block);

        if (e.Key == Key.Back && blankStructured)
        {
            
            
            if (models.Count > 1 &&
                MutateEditorBlocks(list => list.RemoveAt(index), Math.Max(0, index - 1), 0))
            {
                e.Handled = true;
                return true;
            }
            
            if (MutateEditorBlocks(list =>
                {
                    ClearBlockMarker(list[index]);
                    list[index].Text = string.Empty;
                }, index, 0))
            {
                e.Handled = true;
                return true;
            }
        }

        var input = EditorHost.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(box => box.IsFocused);
        if (input is null || input.SelectionStart != input.SelectionEnd)
            return false;
        var caret = Math.Clamp(input.CaretIndex, 0, text.Length);
        var atStart = caret == 0;

        if (e.Key == Key.Back && structured && atStart &&
            MutateEditorBlocks(list => ClearBlockMarker(list[index]), index, 0))
        {
            e.Handled = true;
            return true;
        }

        if (e.Key != Key.Enter)
            return false;

        if (atStart && block.Kind is MarkdownBlockKind.Quote or MarkdownBlockKind.ListItem)
        {
            
            
            if (MutateEditorBlocks(list => list.Insert(index, new MarkdownBlockModel()), index, 0))
            {
                e.Handled = true;
                return true;
            }
        }

        if (block.Kind == MarkdownBlockKind.Code && caret >= text.Length)
        {
            
            
            if (MutateEditorBlocks(
                    list => list.Insert(index + 1, new MarkdownBlockModel()),
                    index + 1, 0))
            {
                e.Handled = true;
                return true;
            }
        }

        if (block.Kind == MarkdownBlockKind.Quote)
        {
            
            
            var hardBreak = caret >= 2 && text[..caret].EndsWith("  ", StringComparison.Ordinal)
                ? "\n"
                : "  \n";
            var insertAt = caret;
            var nextCaret = caret + hardBreak.Length;
            if (MutateEditorBlocks(list => list[index].Text =
                    list[index].Text.Insert(insertAt, hardBreak), index, nextCaret))
            {
                e.Handled = true;
                return true;
            }
        }

        return false;
    }

        private int FindFocusedBlockIndex(List<MarkdownBlockModel> models)
    {
        var input = EditorHost.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(box => box.IsFocused);
        if (input is null)
            return -1;
        var origin = input.TranslatePoint(new Point(0, 0), _markdownEditor);
        if (origin is null)
            return -1;
        var index = FindEditorBlockAt(new Point(origin.Value.X + 2,
            origin.Value.Y + input.Bounds.Height / 2));
        return index >= 0 && index < models.Count ? index : -1;
    }

        private static void ClearBlockMarker(MarkdownBlockModel block)
    {
        block.Kind = MarkdownBlockKind.Paragraph;
        block.IsTask = false;
        block.IsChecked = false;
        block.IsOrdered = false;
        block.OrderedNumber = 0;
        block.QuoteDepth = 0;
        block.IndentLevel = 0;
    }

        private bool MutateEditorBlocks(Action<List<MarkdownBlockModel>> mutate, int focusIndex, int caret)
    {
        if (!_editorMutations.Mutate(_markdownEditor, mutate, RunWithoutEditorMarkdownChanged))
            return false;
        OnEditorMarkdownChanged(_markdownEditor, CurrentEditorText);
        Dispatcher.UIThread.Post(() =>
        {
            if (focusIndex < 0 || focusIndex >= _markdownEditor.BlockCount)
                return;
            _markdownEditor.FocusBlock(focusIndex);
            var input = EditorHost.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(box => box.IsFocused);
            if (input is null)
                return;
            var position = Math.Clamp(caret, 0, input.Text?.Length ?? 0);
            input.CaretIndex = position;
            input.SelectionStart = position;
            input.SelectionEnd = position;
        }, DispatcherPriority.Input);
        return true;
    }

        private void RunWithoutEditorMarkdownChanged(Action action)
    {
        _loadingNote = true;
        try
        {
            action();
        }
        finally
        {
            _loadingNote = false;
        }
    }

    private void CloseEditorSearch()
    {
        EditorSearchPanel.IsVisible = false;
        FocusNoteEditor();
    }

}
