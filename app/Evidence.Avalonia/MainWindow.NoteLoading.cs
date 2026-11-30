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
    private async Task LoadNoteAsync(string relativePath)
    {
        if (_notes.FirstOrDefault(note => note.RelativePath == relativePath) is { IsAttachment: true })
        {
            try
            {
                if (IsPreviewableMedia(relativePath))
                    await ShowAttachmentPreviewAsync(relativePath);
                else
                    Process.Start(new ProcessStartInfo(_vault.FullPath(relativePath)) { UseShellExecute = true });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                               InvalidOperationException or NotSupportedException)
            {
                StatusLabel.Text = T("The folder could not be opened.");
            }
            return;
        }
        EncryptionService.SecurePassword? password = null;
        EncryptedNotePayload? loadedPayload = null;
        var promptedPassword = false;
        try
        {
            var fullPath = _vault.FullPath(relativePath);
            var bytes = await File.ReadAllBytesAsync(fullPath);
            await _writeGuard.RememberAsync(fullPath);
            if (IsEncrypted(relativePath))
            {
                var protectedFolder = _vault.FindProtectedFolder(relativePath);
                var folderPassword = protectedFolder is not null &&
                                     _unlockedFolders.TryGetValue(protectedFolder, out var savedPassword)
                    ? savedPassword : null;
                var notePassword = relativePath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase)
                    ? _notePassword : null;
                password = notePassword ?? folderPassword;
                if (password is null)
                {
                    password = await ShowPasswordDialogAsync(T("Unlock note"), T("Password"));
                    promptedPassword = true;
                }
                if (password is null)
                    return;
                var fileName = Path.GetFileName(fullPath);
                if (!_encryptionService.TryDecrypt(bytes, password, out var decrypted, fileName))
                {
                    
                    if (!_encryptionService.TryDecryptNote(bytes, password, out var sealedNote, fileName) ||
                        sealedNote is null)
                    {
                        StatusLabel.Text = T("The password is incorrect or the note is damaged.");
                        return;
                    }
                    loadedPayload = sealedNote;
                    decrypted = Encoding.UTF8.GetBytes(sealedNote.Content);
                }
                bytes = decrypted;
            }
            var contents = loadedPayload?.Content ?? Encoding.UTF8.GetString(bytes);
            var title = loadedPayload is { Title.Length: > 0 } named ? named.Title
                : Path.GetFileNameWithoutExtension(fullPath);
            IReadOnlyList<string> tags = loadedPayload?.Tags ??
                                         _vault.Tags.GetValueOrDefault(relativePath) ?? [];
            if (IsEncrypted(relativePath))
            {
                _encryptedTitles[relativePath] = title;
                _encryptedTags[relativePath] = [.. tags];
                if (_searchProtectedNotes)
                {
                    _protectedIndex.Unlock();
                    _protectedIndex.Add(relativePath, title, contents, tags);
                    _protectedIndex.Save();
                }
            }
            _loadingNote = true;
            _currentPath = relativePath;
            SetNotePassword(IsEncrypted(relativePath) ? password?.Clone() : null);
            SetEditorText(contents, Path.GetDirectoryName(fullPath));
            NoteTitle.Text = title;
            NoteSubtitle.Text = relativePath.Replace(Path.DirectorySeparatorChar, '/');
            TagsInput.Text = string.Join(", ", tags);
            _autoSaveTimer.Stop();
            _dirty = false;
            DirtyIndicator.IsVisible = false;
            ApplyNoteAlignment(_noteLayouts.GetValueOrDefault(relativePath) ?? "left");
            SetNoteActionsEnabled(true);
            if (contents.Length == 0)
                FocusNoteEditor();
            UpdateEncryptionAction();
            UpdateCurrentLinks();
            RememberOpenedNote(relativePath);
            SaveNavigation();
            StatusLabel.Text = T("Ready");
        }
        catch (IOException)
        {
            StatusLabel.Text = T("The folder could not be opened.");
        }
        catch (CryptographicException)
        {
            StatusLabel.Text = T("Could not lock sensitive memory; encryption was not completed.");
        }
        finally
        {
            if (promptedPassword)
                password?.Dispose();
            _loadingNote = false;
        }
    }

    private void SetCurrentNote(string? relativePath)
    {
        _loadingNote = true;
        _currentPath = relativePath ?? string.Empty;
        SetNotePassword(null);
        SetEditorText(string.Empty, _vaultPath);
        TagsInput.Text = string.Empty;
        _autoSaveTimer.Stop();
        NoteTitle.Text = T("Select a note");
        NoteSubtitle.Text = string.Empty;
        _dirty = false;
        DirtyIndicator.IsVisible = false;
        ApplyNoteAlignment("left");
        SetNoteActionsEnabled(relativePath is not null);
        UpdateDeleteAction();
        UpdateEncryptionAction();
        _loadingNote = false;
    }

    private void SetNotePassword(EncryptionService.SecurePassword? password)
    {
        if (ReferenceEquals(_notePassword, password))
            return;
        
        
        SecureAttachmentService.ClearCache();
        _notePassword?.Dispose();
        _notePassword = password;
    }

    private void ClearUnlockedFolderPasswords()
    {
        foreach (var password in _unlockedFolders.Values)
            password.Dispose();
        _unlockedFolders.Clear();
        
        SecureAttachmentService.ClearCache();
    }

    private void UpdateDeleteAction()
    {
        var selectedAttachment = NotesList.SelectedItems?.OfType<NoteItem>()
            .FirstOrDefault(note => note.IsAttachment);
        if (selectedAttachment is not null)
        {
            DeleteButton.Content = T("Delete attachment");
            DeleteButton.IsEnabled = true;
            UpdateNotesContextMenu();
            return;
        }

        DeleteButton.Content = T("Move to trash");
        DeleteButton.IsEnabled = _currentPath.Length > 0;
        UpdateNotesContextMenu();
    }

    private void UpdateNotesContextMenu()
    {
        var selected = NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault();
        ContextOpenItem.IsEnabled = selected is not null;
        ContextRenameItem.IsEnabled = selected is { IsAttachment: false };
        ContextDeleteItem.IsEnabled = selected is not null || _currentPath.Length > 0;
        ContextDeleteItem.Header = selected?.IsAttachment == true
            ? T("Delete attachment")
            : T("Move to trash");
        ContextSaveItem.IsEnabled = _currentPath.Length > 0;
        ContextCopyPlainTextItem.IsEnabled = selected is { IsAttachment: false } ||
            selected is null && _currentPath.Length > 0;
        ContextAttachItem.IsEnabled = selected is { IsAttachment: false } || _currentPath.Length > 0;
    }

    private void StopNoteTitleRenameTimer()
    {
        _noteTitleRenameTimer.Stop();
        _noteTitleRenamePath = null;
    }

    private void CancelNoteTitleRename()
    {
        StopNoteTitleRenameTimer();
        _noteTitleRenameArmed = false;
    }

        private void OnNoteTitlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(NotesList).Properties.IsLeftButtonPressed)
            return;
        _noteTitlePressed = true;
        _noteTitleRenameArmed = true;
        StopNoteTitleRenameTimer();
    }

        private void OnNoteTitleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not TextBlock { DataContext: NoteItem { IsAttachment: false } note })
            return;
        
        
        StopNoteTitleRenameTimer();
        _noteTitleRenamePath = note.RelativePath;
        _noteTitleRenameTimer.Start();
    }

        private async void OnEditorTitleTapped(object? sender, TappedEventArgs e)
    {
        if (_currentPath.Length > 0 && !_readOnly)
            await RenameNoteAsync(_currentPath);
    }

    private void OnNotesListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(NotesList).Properties;
        if (!_noteTitlePressed)
        {
            StopNoteTitleRenameTimer();
            _noteTitleRenameArmed = false;
        }
        _noteTitlePressed = false;
        if (e.Source is not Control { DataContext: NoteItem note })
            return;

        if (properties.IsLeftButtonPressed && !note.IsAttachment)
        {
            _noteDragStart = e.GetPosition(NotesList);
            _noteDragPath = note.RelativePath;
            _noteDragPressedEvent = e;
            _noteDragStarted = false;
        }
        else if (properties.IsRightButtonPressed)
        {
            var isSelected = NotesList.SelectedItems?.OfType<NoteItem>().Contains(note) == true;
            if (!isSelected)
                NotesList.SelectedItem = note;
        }
    }

    private async void OnNotesListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_noteDragStarted || _noteDragStart is not { } start || _noteDragPath is null ||
            _noteDragPressedEvent is not { } pressedEvent ||
            !e.GetCurrentPoint(NotesList).Properties.IsLeftButtonPressed)
            return;

        var current = e.GetPosition(NotesList);
        if (Math.Abs(current.X - start.X) < 8 && Math.Abs(current.Y - start.Y) < 8)
            return;

        _noteDragStarted = true;
        CancelNoteTitleRename();
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.CreateText(NoteDragPrefix + _noteDragPath));
        await DragDrop.DoDragDropAsync(pressedEvent, transfer, DragDropEffects.Move);
        ResetNoteDrag();
    }

    private void ResetNoteDrag()
    {
        _noteDragStart = null;
        _noteDragPath = null;
        _noteDragPressedEvent = null;
        _noteDragStarted = false;
    }

    private void OnFolderDragOver(object? sender, DragEventArgs e)
    {
        var text = e.DataTransfer.TryGetText();
        e.DragEffects = text?.StartsWith(NoteDragPrefix, StringComparison.Ordinal) == true
            ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnFolderDrop(object? sender, DragEventArgs e)
    {
        var text = e.DataTransfer.TryGetText();
        if (text?.StartsWith(NoteDragPrefix, StringComparison.Ordinal) != true)
            return;

        e.Handled = true;
        var sourcePath = text[NoteDragPrefix.Length..];
        var destinationFolder = SelectedFolderPath();
        var sourceProtectedFolder = _vault.FindProtectedFolder(sourcePath);
        var destinationProtectedFolder = destinationFolder.Length == 0
            ? null : _vault.FindProtectedFolder(destinationFolder);
        if (!string.Equals(sourceProtectedFolder, destinationProtectedFolder,
                StringComparison.OrdinalIgnoreCase))
        {
            StatusLabel.Text = T("A note cannot be moved across a protected-folder boundary.");
            return;
        }

        if (sourcePath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase) && _dirty &&
            !await SaveNoteAsync())
            return;

        try
        {
            var movedPath = _vault.MoveNoteToFolder(sourcePath, destinationFolder);
            RefreshFolderFilter();
            FolderFilter.SelectedItem = destinationFolder.Length == 0 ? T("All folders") : destinationFolder;
            if (sourcePath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase))
                _currentPath = movedPath;
            RefreshNotes();
            if (_currentPath.Equals(movedPath, StringComparison.OrdinalIgnoreCase))
                await LoadNoteAsync(movedPath);
            StatusLabel.Text = T("Ready");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           ArgumentException or System.Security.SecurityException)
        {
            StatusLabel.Text = T("Could not move the note.");
        }
    }

    private async Task<bool> OpenSelectedNoteForContextActionAsync()
    {
        var selected = NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault();
        if (selected is null || selected.IsAttachment)
            return false;
        if (selected.RelativePath == _currentPath)
            return true;
        if (!await PrepareToLeaveNoteAsync())
            return false;

        await LoadNoteAsync(selected.RelativePath);
        return selected.RelativePath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase);
    }

    private void SetNoteActionsEnabled(bool enabled)
    {
        EditorFormatBar.IsEnabled = !_readOnly;
        AttachButton.IsEnabled = !_readOnly;
        ImageButton.IsEnabled = !_readOnly;
        EditorHost.IsEnabled = enabled || _currentPath.Length == 0;
        TagsInput.IsEnabled = enabled;
        SaveButton.IsEnabled = enabled;
        RenameButton.IsEnabled = enabled;
        DeleteButton.IsEnabled = enabled;
        UpdateNotesContextMenu();
    }

}
