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
    private void ApplyLanguage()
    {
        if (Application.Current is App app)
            app.Theme.Locale = LocalizationService.LocaleFor(_language);

        Title = "evidence";
        SidebarEyebrow.Text = T("YOUR NOTES");
        SearchBox.PlaceholderText = T("Search notes");
        TagsFilter.PlaceholderText = T("All tags");
        NotesHeading.Text = T("Notes");
        NewNoteLabel.Text = T("New note");
        NewSubfolderButton.Content = T("New subfolder");
        ToolTip.SetTip(NewSubfolderButton, T("Create a subfolder inside the selected folder"));
        ToolTip.SetTip(AlignLeftButton, T("Align left"));
        ToolTip.SetTip(AlignCenterButton, T("Align center"));
        ToolTip.SetTip(AlignRightButton, T("Align right"));
        ToolTip.SetTip(SaveButton, T("Save"));
        AllNotesNavLabel.Text = T("All notes");
        TemplatesNavLabel.Text = T("Templates");
        TrashNavLabel.Text = T("Trash");
        GraphNavLabel.Text = T("Graph");
        FoldersHeading.Text = T("Folders");
        TagsHeading.Text = T("Tags");
        ToolTip.SetTip(FolderAddButton, T("New category"));
        ToolTip.SetTip(TagsButton, T("Tags"));
        ToolTip.SetTip(MoreButton, T("More"));
        UpdateReadOnlyVisuals();
        ContextCopyMarkdownItem.Header = T("Copy text with Markdown markup");
        ContextCopyPlainTextItem.Header = T("Copy text without Markdown markup");
        
        SourceEditorBox.ContextMenu = BuildEditorContextMenu();
        MarkdownEditorHost.ContextMenu = BuildEditorContextMenu();
        foreach (var input in MarkdownEditorHost.GetVisualDescendants().OfType<TextBox>())
            input.ContextMenu = BuildEditorContextMenu();
        CleanupAttachmentsButton.Content = T("Remove unused attachments");
        ToolTip.SetTip(SplitViewButton, T(_splitView
            ? "Show the formatted note only"
            : "Source code and preview side by side"));
        AutoSaveLabel.Text = T("Auto-save");
        ((ComboBoxItem)AutoSaveSelector.Items[0]!).Content = T("Off");
        ((ComboBoxItem)AutoSaveSelector.Items[1]!).Content = AutoSaveDurationLabel(15);
        ((ComboBoxItem)AutoSaveSelector.Items[2]!).Content = AutoSaveDurationLabel(30);
        ((ComboBoxItem)AutoSaveSelector.Items[3]!).Content = AutoSaveDurationLabel(60);
        OpenFolderButton.Content = T("Notes location...");
        ToolTip.SetTip(OpenFolderButton, T("Choose the default folder for your notes"));
        ToolTip.SetTip(FolderFilter, T("Select a destination folder, then drop a note here to move it"));
        ToolTip.SetTip(BoldButton, T("Bold"));
        ToolTip.SetTip(ItalicButton, T("Italic"));
        ToolTip.SetTip(CodeButton, T("Inline code"));
        ToolTip.SetTip(LinkFormatButton, T("Markdown link"));
        ToolTip.SetTip(Heading1Button, T("Heading 1"));
        ToolTip.SetTip(Heading2Button, T("Heading 2"));
        ToolTip.SetTip(ListButton, T("List"));
        ToolTip.SetTip(QuoteButton, T("Quote"));
        ToolTip.SetTip(UndoButton, T("Undo"));
        ToolTip.SetTip(RedoButton, T("Redo"));
        ToolTip.SetTip(StrikeButton, T("Strikethrough"));
        ToolTip.SetTip(HighlightButton, T("Highlight"));
        ToolTip.SetTip(ImageButton, T("Image or GIF"));
        ToolTip.SetTip(VideoButton, T("Insert video"));
        ToolTip.SetTip(AudioButton, T("Insert audio"));
        ToolTip.SetTip(AttachButton, T("Image, GIF, audio or video — inserted at the cursor"));
        ToolTip.SetTip(GitHubLinkButton, T("App developer"));
        ToolTip.SetTip(MinimizeButton, T("Minimize"));
        ToolTip.SetTip(CloseButton, T("Close"));
        GitHubLinkLabel.Text = T("App developer");
        UpdateCaptionButtons();
        TrashButton.Content = T("Trash");
        RenameButton.Content = T("Rename");
        UpdateDeleteAction();
        DirtyIndicator.Text = T(_autoSaving ? "Saved automatically" : "Saved");
        FooterStatus.Text = T("Markdown · UTF-8");
        NewFolderButton.Content = T("New category");
        OpenNoteButton.Content = T("Open note");
        AttachButton.Content = T("Attach file");
        TemplatesButton.Content = T("Templates");
        EncryptButton.Content = T(IsEncrypted(_currentPath)
            ? (_notePassword is null ? "Unlock note" : "Lock note") : "Encrypt note");
        RemovePasswordButton.Content = T("Remove password");
        UpdateFolderProtectionAction();
        LinkButton.Content = T("Link notes");
        GraphButton.Content = T("Graph");
        ExportButton.Content = T("Export");
        HistoryButton.Content = T("Version history");
        SettingsButton.Content = T("Settings");
        ContextNewNoteItem.Header = T("New note");
        ContextNewCategoryItem.Header = T("New category");
        ContextOpenItem.Header = T("Open note");
        ContextRenameItem.Header = T("Rename");
        ContextSaveItem.Header = T("Save");
        ContextAttachItem.Header = T("Attach file");
        ContextTemplatesItem.Header = T("Templates");
        ContextTrashItem.Header = T("Trash");
        ContextNewSubfolderItem.Header = T("New subfolder");
        FolderFilter.PlaceholderText = T("All folders");
        EditorSearchBox.PlaceholderText = T("Find in note");
        EditorFindNextButton.Content = T("Find next");
        EditorFindCloseButton.Content = T("Close");
        ToolTip.SetTip(ThemeToggleButton, T("Light / dark theme"));
        ToolTip.SetTip(NoteThemeSelector, T("Note typography theme"));
        EmptyNotesTitle.Text = T("No notes yet");
        EmptyNotesHint.Text = T("Create a note or start typing in the editor");
        EditorEmptyTitle.Text = T("Start writing in Markdown...");
        UpdateEditorEmptyState();
        RefreshFolderFilter();
        RefreshTagsFilter();
        StatusLabel.Text = T("Ready");
        UpdateDeleteAction();
        if (_currentPath.Length == 0)
            NoteTitle.Text = T("Select a note");
        ApplyEditorStructureAvailability();
    }

        private void ApplyEditorStructureAvailability()
    {
        TaskButton.IsEnabled = true;
        TableButton.IsEnabled = _editorMutations.IsAvailable;
        if (_editorMutations.IsAvailable)
            return;
        var message = T("Editor structure actions are disabled: Markdown engine %1 is not supported (%2 expected).")
            .Replace("%1", _editorMutations.DetectedEngineVersion)
            .Replace("%2", EditorMutationFacade.ExpectedEngineVersion);
        FooterStatus.Text = message;
        if (_editorStructureWarningShown)
            return;
        _editorStructureWarningShown = true;
        Toast(message, NotificationType.Warning);
    }

        private void SetSplitView(bool enabled)
    {
        _splitView = enabled;
        SourceEditorPane.IsVisible = enabled;
        EditorSplitter.IsVisible = enabled;
        EditorPanesGrid.ColumnDefinitions[0].Width = enabled
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0, GridUnitType.Pixel);
        if (enabled)
        {
            _syncingSourceEditor = true;
            try
            {
                SourceEditorBox.Text = CurrentEditorText;
            }
            finally
            {
                _syncingSourceEditor = false;
            }
        }
        ToolTip.SetTip(SplitViewButton, T(enabled
            ? "Show the formatted note only"
            : "Source code and preview side by side"));
        if (enabled)
            StatusLabel.Text = T("Source and preview");
        else if (_currentPath.Length > 0)
            StatusLabel.Text = T("Ready");
    }

        private void OnSplitLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_splitView || _scrollSyncAttached)
            return;
        _sourceScroll ??= SourceEditorBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        _previewScroll ??= MarkdownEditorHost.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (_sourceScroll is null || _previewScroll is null)
            return;
        _scrollSyncAttached = true;
        _sourceScroll.ScrollChanged += (_, _) => SyncScroll(_sourceScroll, _previewScroll);
        _previewScroll.ScrollChanged += (_, _) => SyncScroll(_previewScroll, _sourceScroll);
    }

    private void SyncScroll(ScrollViewer from, ScrollViewer to)
    {
        if (_syncingScroll || from is null || to is null)
            return;
        var fromRange = from.Extent.Height - from.Viewport.Height;
        var toRange = to.Extent.Height - to.Viewport.Height;
        if (fromRange <= 0 || toRange <= 0)
            return;
        var target = Math.Clamp(from.Offset.Y / fromRange, 0, 1) * toRange;
        if (Math.Abs(to.Offset.Y - target) < 1)
            return;
        _syncingScroll = true;
        try
        {
            to.Offset = new Vector(to.Offset.X, target);
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private void SyncSourceEditor(string markdown)
    {
        if (!_splitView || _syncingSourceEditor)
            return;
        if (string.Equals(SourceEditorBox.Text, markdown, StringComparison.Ordinal))
            return;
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

    private void OnSourceEditorTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_splitView || _syncingSourceEditor || _loadingNote)
            return;
        var text = SourceEditorBox.Text ?? string.Empty;
        if (string.Equals(text, CurrentEditorText, StringComparison.Ordinal))
            return;
        _syncingSourceEditor = true;
        try
        {
            _markdownEditor.SetText(text, _markdownEditor.ImageBasePath);
        }
        finally
        {
            _syncingSourceEditor = false;
        }
        OnEditorMarkdownChanged(_markdownEditor, text);
        UpdateEditorEmptyState();
    }

        private async Task<string?> ReadNoteMarkdownAsync()
    {
        var selected = NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault();
        var targetPath = selected is { IsAttachment: false } ? selected.RelativePath : _currentPath;
        if (targetPath.Length == 0)
            return null;
        if (targetPath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase))
            return CurrentEditorText;
        if (IsEncrypted(targetPath))
        {
            StatusLabel.Text = T("Unlock the note to copy its text.");
            return null;
        }
        try
        {
            return await File.ReadAllTextAsync(_vault.FullPath(targetPath), Encoding.UTF8);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusLabel.Text = T("Could not copy the text.");
            return null;
        }
    }

    private async Task CopyNoteAsMarkdownAsync()
    {
        if (await ReadNoteMarkdownAsync() is not { } markdown)
            return;
        var text = markdown.Trim();
        if (text.Length == 0)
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
            StatusLabel.Text = T("Copied with Markdown markup");
            Toast(T("Copied with Markdown markup"), NotificationType.Success);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or
                                           System.Runtime.InteropServices.ExternalException)
        {
            StatusLabel.Text = T("Could not copy the text.");
        }
    }

        private async Task CleanupUnusedAttachmentsAsync()
    {
        var notes = _vault.GetItems(string.Empty, string.Empty)
            .Where(note => !note.IsAttachment).ToArray();
        var texts = new List<string>();
        var locked = 0;
        foreach (var note in notes)
        {
            if (note.RelativePath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase))
            {
                
                
                if (IsEncrypted(note.RelativePath) && _notePassword is null)
                {
                    locked++;
                    continue;
                }
                texts.Add(IsEncrypted(note.RelativePath) &&
                          TryReadEncryptedNoteContent(note.RelativePath, _notePassword, out var currentText)
                    ? currentText : CurrentEditorText);
                continue;
            }
            if (IsEncrypted(note.RelativePath))
            {
                
                
                var notePassword = note.RelativePath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase)
                    ? _notePassword : null;
                var protectedFolder = _vault.FindProtectedFolder(note.RelativePath);
                if (notePassword is null && protectedFolder is not null &&
                    _unlockedFolders.TryGetValue(protectedFolder, out var folderPassword))
                    notePassword = folderPassword;
                if (!TryReadEncryptedNoteContent(note.RelativePath, notePassword, out var encryptedText))
                {
                    locked++;
                    continue;
                }
                texts.Add(encryptedText);
                continue;
            }
            try
            {
                texts.Add(await File.ReadAllTextAsync(_vault.FullPath(note.RelativePath), Encoding.UTF8));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
        if (locked > 0)
        {
            StatusLabel.Text = T("Unlock encrypted notes before cleaning up attachments.");
            Toast(T("Unlock encrypted notes before cleaning up attachments."),
                NotificationType.Warning);
            return;
        }
        var attachments = _vault.GetAttachmentFiles();
        var unused = AttachmentCleanupService.FindUnusedAttachments(attachments, texts);
        if (unused.Count == 0)
        {
            StatusLabel.Text = T("No unused attachments");
            Toast(T("No unused attachments"), NotificationType.Information);
            return;
        }
        var names = string.Join(", ", unused.Take(12).Select(Path.GetFileName));
        var message = T("Attachments that no note references anymore: %1").Replace("%1", names) +
                      (unused.Count > 12 ? "\u2026" : string.Empty) + "\n\n" +
                      T("Delete these files permanently?");
        if (!await ShowConfirmationAsync(T("Remove unused attachments"), message))
            return;
        var removed = 0;
        foreach (var attachment in unused)
        {
            try
            {
                _vault.DeleteAttachment(_vault.Relative(attachment));
                removed++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                               ArgumentException or FileNotFoundException)
            {
            }
        }
        _vault.InvalidateFileCache();
        RefreshNotes();
        var result = T("Removed %1 unused attachments").Replace("%1", removed.ToString());
        StatusLabel.Text = result;
        Toast(result, NotificationType.Success);
    }

        private bool TryReadEncryptedNoteContent(string relativePath,
        EncryptionService.SecurePassword? password, out string content)
    {
        content = string.Empty;
        if (password is null)
            return false;
        try
        {
            var fullPath = _vault.FullPath(relativePath);
            var bytes = File.ReadAllBytes(fullPath);
            var fileName = Path.GetFileName(fullPath);
            if (_encryptionService.TryDecryptNote(bytes, password, out var payload, fileName) && payload is not null)
            {
                content = payload.Content;
                return true;
            }
            if (_encryptionService.TryDecrypt(bytes, password, out var plaintext, fileName))
            {
                content = Encoding.UTF8.GetString(plaintext);
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           CryptographicException)
        {
        }
        return false;
    }

    private static List<string> NormalizeTags(string? text) =>
        (text ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        private static string SanitizeNoteTitle(string title)
    {
        var cleaned = new string(title.Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) ? '-' : character).ToArray()).Trim();
        if (cleaned.Length == 0 || cleaned is "." or "..")
            return "Untitled";
        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }

    private string T(string text) => _localization.GetString(text);

    private string AutoSaveDurationLabel(int seconds) => seconds >= 60
        ? "1" + T("min")
        : seconds + T("sec");

    private void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (LanguageSelector.SelectedItem is not ComboBoxItem item || item.Tag is not string language)
            return;
        _language = language;
        _localization = new LocalizationService(_language);
        ApplyLanguage();
        SaveSettings();
    }

    private string CurrentEditorText => _markdownEditor.Text;

    private void FocusNoteEditor()
    {
        if (!_readOnly)
            _markdownEditor.FocusEditor();
    }

    }
