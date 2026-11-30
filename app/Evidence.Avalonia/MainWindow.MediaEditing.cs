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
    private async Task MoveMediaReferenceAsync(string fullPath, PixelPoint screenPoint)
    {
        if (_readOnly || _currentPath.Length == 0)
            return;
        var noteDirectory = _markdownEditor.ImageBasePath is { Length: > 0 } imageBase
            ? imageBase
            : Path.GetDirectoryName(_vault.FullPath(_currentPath));
        if (noteDirectory is null)
            return;
        var windowPoint = this.PointToClient(screenPoint);
        var editorPoint = this.TranslatePoint(windowPoint, _markdownEditor);
        if (editorPoint is null)
            return;
        var targetBlock = FindEditorBlockAt(editorPoint.Value);
        var text = CurrentEditorText.Replace("\r\n", "\n");
        var lines = text.Split('\n').ToList();
        var mediaLine = -1;
        for (var index = 0; index < lines.Count; index++)
        {
            if (MediaEmbed.TryMatchReference(lines[index], noteDirectory, out var target) &&
                string.Equals(target, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                mediaLine = index;
                break;
            }
        }
        if (mediaLine < 0)
            return;
        var insertLine = lines.Count;
        if (targetBlock >= 0)
        {
            var models = MarkdownBlockParser.Parse(text);
            if (targetBlock < models.Count)
                insertLine = models[targetBlock].SourceLine - 1;
        }
        var moved = MediaLinkHelper.NormalizeReference(lines[mediaLine], noteDirectory, fullPath);
        lines.RemoveAt(mediaLine);
        if (insertLine > mediaLine)
            insertLine--;
        insertLine = Math.Clamp(insertLine, 0, lines.Count);
        lines.Insert(insertLine, moved);
        var edited = string.Join('\n', lines);
        if (string.Equals(edited, text, StringComparison.Ordinal))
            return;
        _loadingNote = true;
        try
        {
            _markdownEditor.SetText(edited, noteDirectory);
            _markdownEditor.ImageBasePath = noteDirectory;
        }
        finally
        {
            _loadingNote = false;
        }
        SetUnsavedState();
        UpdateEditorEmptyState();
        if (_autoSaveSeconds > 0)
            await SaveNoteAsync();
    }

        private void SetReadOnly(bool readOnly)
    {
        if (readOnly && !_readOnly)
            _readOnlyText = CurrentEditorText;
        _readOnly = readOnly;
        EditorFormatBar.IsEnabled = !readOnly;
        AttachButton.IsEnabled = !readOnly;
        ImageButton.IsEnabled = !readOnly;
        VideoButton.IsEnabled = !readOnly;
        AudioButton.IsEnabled = !readOnly;
        SourceEditorBox.IsReadOnly = readOnly;
        EditorEmptyHint.IsVisible = false;
        UpdateReadOnlyVisuals();
        if (readOnly)
        {
            ReadOnlyButton.Focus();
            StatusLabel.Text = T("Read-only");
        }
        else if (_currentPath.Length > 0)
        {
            StatusLabel.Text = T("Ready");
        }
    }

    private void UpdateReadOnlyVisuals()
    {
        ToolTip.SetTip(ReadOnlyButton, T(_readOnly
            ? "Editing is locked. Click to unlock."
            : "Lock text editing of this note"));
        if (_readOnly)
        {
            if (!ReadOnlyButton.Classes.Contains("active"))
                ReadOnlyButton.Classes.Add("active");
        }
        else
        {
            ReadOnlyButton.Classes.Remove("active");
        }
    }

    private ContextMenu BuildEditorContextMenu()
    {
        var withMarkup = new MenuItem { Header = T("Copy text with Markdown markup") };
        withMarkup.Click += (_, _) => _ = CopyEditorTextAsync(markdown: true);
        var withoutMarkup = new MenuItem { Header = T("Copy text without Markdown markup") };
        withoutMarkup.Click += (_, _) => _ = CopyEditorTextAsync(markdown: false);
        var deleteBlock = new MenuItem { Header = T("Delete block") };
        deleteBlock.Click += (_, _) =>
        {
            var index = ContextBlockIndex();
            if (index >= 0)
                DeleteEditorBlock(index);
        };
        var menu = new ContextMenu { Items = { withMarkup, withoutMarkup, deleteBlock } };
        menu.Opening += (_, _) => deleteBlock.IsEnabled =
            !_readOnly && _editorMutations.IsAvailable && ContextBlockIndex() >= 0;
        return menu;
    }

        private int ContextBlockIndex()
    {
        
        
        if (_editorContextPoint is { } point)
        {
            var underCursor = FindEditorBlockAt(point);
            if (underCursor >= 0)
                return underCursor;
        }
        var active = _markdownEditor.ActiveBlockIndex;
        if (active >= 0 && EditorHost.IsKeyboardFocusWithin)
            return active;
        return 0;
    }

        private async Task CopyEditorTextAsync(bool markdown)
    {
        var source = CurrentEditorText;
        var text = markdown ? source : _markdownService.RenderPlainText(source).Trim();
        if (text.Trim().Length == 0)
        {
            StatusLabel.Text = T("Nothing to copy");
            return;
        }
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
                return;
            await clipboard.SetTextAsync(text);
            var message = T(markdown ? "Copied with Markdown markup" : "Copied without Markdown markup");
            StatusLabel.Text = message;
            Toast(message, NotificationType.Success);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or
                                           System.Runtime.InteropServices.ExternalException)
        {
            StatusLabel.Text = T("Could not copy the text.");
        }
    }

        private async Task CopyNoteAsPlainTextAsync()
    {
        var selected = NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault();
        var targetPath = selected is { IsAttachment: false } ? selected.RelativePath : _currentPath;
        if (targetPath.Length == 0)
            return;
        string markdown;
        if (targetPath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase))
        {
            markdown = CurrentEditorText;
        }
        else if (IsEncrypted(targetPath))
        {
            StatusLabel.Text = T("Unlock the note to copy its text.");
            return;
        }
        else
        {
            markdown = ReadTextFile(_vault.FullPath(targetPath));
        }
        var plainText = _markdownService.RenderPlainText(markdown).Trim();
        if (plainText.Length == 0)
        {
            StatusLabel.Text = T("Nothing to copy");
            return;
        }
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
                return;
            await clipboard.SetTextAsync(plainText);
            StatusLabel.Text = T("Copied without Markdown markup");
            Toast(T("Copied without Markdown markup"), NotificationType.Success);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or
                                           System.Runtime.InteropServices.ExternalException)
        {
            StatusLabel.Text = T("Could not copy the text.");
        }
    }

    private static string BuildEmbedMarkup(string attachmentPath, string linkPath, string label)
    {
        var safeLink = MediaLinkHelper.Escape(linkPath);
        var safeLabel = label.Replace('[', '(').Replace(']', ')');
        return IsPreviewableImage(attachmentPath)
            ? $"![{safeLabel}](<{safeLink}>)"
            : $"[{safeLabel}](<{safeLink}>)";
    }

    private void InsertIntoEditor(string insertion)
    {
        if (_currentPath.Length == 0 || _readOnly)
            return;
        var before = CurrentEditorText;
        
        
        if (!_markdownEditor.IsKeyboardFocusWithin)
            FocusNoteEditor();
        string after;
        try
        {
            _markdownEditor.InsertText(insertion);
            after = CurrentEditorText;
        }
        catch (InvalidOperationException)
        {
            after = before;
        }
        var marker = insertion.Trim('\n');
        var index = marker.Length == 0 ? -1 : after.IndexOf(marker, StringComparison.Ordinal);
        
        
        var isolated = index >= 0 &&
            (index == 0 || after[index - 1] == '\n' && (index < 2 || after[index - 2] == '\n')) &&
            (index + marker.Length == after.Length ||
             after[index + marker.Length] == '\n' &&
             (index + marker.Length + 1 == after.Length || after[index + marker.Length + 1] == '\n'));
        if (string.Equals(before, after, StringComparison.Ordinal) || !isolated)
        {
            _loadingNote = true;
            try
            {
                _markdownEditor.SetText(before.TrimEnd('\n') + "\n\n" + marker + "\n",
                    _markdownEditor.ImageBasePath);
            }
            finally
            {
                _loadingNote = false;
            }
            after = CurrentEditorText;
        }
        if (!string.Equals(before, after, StringComparison.Ordinal))
            OnEditorMarkdownChanged(_markdownEditor, after);
        UpdateEditorEmptyState();
    }

        private void ApplyExternalMarkdown(string markdown)
    {
        if (_readOnly || _currentPath.Length == 0)
            return;
        if (string.Equals(CurrentEditorText, markdown, StringComparison.Ordinal))
            return;
        _loadingNote = true;
        try
        {
            _markdownEditor.SetText(markdown, _markdownEditor.ImageBasePath);
        }
        finally
        {
            _loadingNote = false;
        }
        OnEditorMarkdownChanged(_markdownEditor, markdown);
        UpdateEditorEmptyState();
    }

        private void DeleteEditorBlock(int index)
    {
        if (_readOnly || _currentPath.Length == 0 || index < 0)
            return;
        MutateEditorBlocks(
            list => { if (index < list.Count) list.RemoveAt(index); },
            Math.Max(0, index - 1), 0);
    }

    private static bool IsPreviewableMedia(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" or
            ".mp4" or ".m4v" or ".mov" or ".webm" or ".mp3" or ".m4a" or ".wav" or ".ogg" or
            ".flac" or SecureAttachmentService.Extension;

        private async Task RemoveMediaReferenceAsync(string fullPath)
    {
        if (_readOnly || _currentPath.Length == 0)
            return;
        var noteDirectory = _markdownEditor.ImageBasePath is { Length: > 0 } imageBase
            ? imageBase
            : Path.GetDirectoryName(_vault.FullPath(_currentPath));
        if (noteDirectory is null)
            return;
        var lines = CurrentEditorText.Replace("\r\n", "\n").Split('\n');
        var kept = new List<string>(lines.Length);
        var removed = false;
        foreach (var line in lines)
        {
            if (!removed && MediaEmbed.TryMatchReference(line, noteDirectory, out var target) &&
                string.Equals(target, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                removed = true;
                continue;
            }
            kept.Add(line);
        }
        if (!removed)
            return;
        
        MediaPlaybackStore.Forget(fullPath);
        var edited = string.Join('\n', kept);
        _loadingNote = true;
        try
        {
            _markdownEditor.SetText(edited, noteDirectory);
            _markdownEditor.ImageBasePath = noteDirectory;
        }
        finally
        {
            _loadingNote = false;
        }
        SetUnsavedState();
        UpdateEditorEmptyState();
        StatusLabel.Text = T("Attachment removed");
        if (_autoSaveSeconds > 0)
            await SaveNoteAsync();
    }

    private async Task ShowAttachmentPreviewAsync(string relativePath) =>
        await ShowMediaPreviewAsync(_vault.FullPath(relativePath));


        private async Task ShowMediaPreviewAsync(string path)
    {
        if (MediaPreview.Create(path) is not { } preview)
        {
            
            
            if (SecureAttachmentService.IsEncrypted(path) || !File.Exists(path))
            {
                StatusLabel.Text = T("Could not display the attachment.");
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or
                                               System.ComponentModel.Win32Exception)
            {
                StatusLabel.Text = T("Could not display the attachment.");
            }
            return;
        }
        var dialog = new Window
        {
            Title = preview.Name,
            Width = 900,
            Height = 620,
            MinWidth = 480,
            MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = preview.Content
        };
        dialog.Closed += (_, _) => preview.Disposable?.Dispose();
        await dialog.ShowDialog(this);
    }

}
