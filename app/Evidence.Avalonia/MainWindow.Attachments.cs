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
    private async Task AttachFileAsync(MediaAttachmentKind kind = MediaAttachmentKind.Any)
    {
        if (!await EnsureCurrentNoteAsync())
            return;
        if (IsEncrypted(_currentPath) && _notePassword is null)
            return;

        var filters = new List<FilePickerFileType>();
        if (kind is MediaAttachmentKind.Any or MediaAttachmentKind.Images)
            filters.Add(new FilePickerFileType(T("Images"))
            {
                Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp", "*.webp", "*.svg"]
            });
        if (kind is MediaAttachmentKind.Any or MediaAttachmentKind.Audio)
            filters.Add(new FilePickerFileType(T("Audio"))
            {
                Patterns = ["*.mp3", "*.m4a", "*.wav", "*.ogg", "*.flac"]
            });
        if (kind is MediaAttachmentKind.Any or MediaAttachmentKind.Video)
            filters.Add(new FilePickerFileType(T("Video"))
            {
                Patterns = ["*.mp4", "*.m4v", "*.mov", "*.webm"]
            });
        filters.Add(new FilePickerFileType(T("All files")) { Patterns = ["*"] });

        if (_readOnly)
            return;
        var title = kind switch
        {
            MediaAttachmentKind.Images => T("Insert image or GIF"),
            MediaAttachmentKind.Video => T("Insert video"),
            MediaAttachmentKind.Audio => T("Insert audio"),
            _ => T("Attach file")
        };
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = filters
        });
        if (files.Count == 0)
            return;
        try
        {
            InsertAttachmentFile(files[0].Path.LocalPath);
            RefreshNotes();
            StatusLabel.Text = T("Ready");
        }
        catch (Exception exception)
        {
            
            
            System.Diagnostics.Debug.WriteLine(exception);
            StatusLabel.Text = T("Could not copy the attachment into this notes folder.");
            Toast(StatusLabel.Text, NotificationType.Error);
        }
    }

        private void InsertAttachmentFile(string fullPath)
    {
        if (_readOnly)
            return;
        
        
        var relativeAttachment = CurrentAttachmentPassword() is { } attachmentPassword
            ? StoreEncryptedAttachment(fullPath, attachmentPassword)
            : _vault.CopyAttachment(fullPath);
        var noteDirectory = Path.GetDirectoryName(_vault.FullPath(_currentPath))!;
        var linkPath = Path.GetRelativePath(noteDirectory, _vault.FullPath(relativeAttachment))
            .Replace(Path.DirectorySeparatorChar, '/');
        
        
        
        
        
        var label = Path.GetFileName(fullPath).Replace('[', '(').Replace(']', ')');
        
        InsertIntoEditor($"\n\n{BuildEmbedMarkup(fullPath, linkPath, label)}\n\n");
    }

        private string StoreEncryptedAttachment(string fullPath, EncryptionService.SecurePassword password)
    {
        var directory = Path.Combine(_vaultPath, "attachments");
        var stored = SecureAttachmentService.Write(fullPath, directory, password);
        _vault.InvalidateFileCache();
        return _vault.Relative(stored);
    }

    private async void OnEditorDropFiles(object? sender, DragEventArgs e)
    {
        var dropped = e.DataTransfer.TryGetFiles()?
            .Select(item => item.Path.LocalPath)
            .Where(path => File.Exists(path))
            .ToArray() ?? [];
        if (dropped.Length == 0 || _readOnly)
            return;
        e.Handled = true;
        if (!await EnsureCurrentNoteAsync())
            return;
        try
        {
            foreach (var path in dropped)
                InsertAttachmentFile(path);
            RefreshNotes();
            StatusLabel.Text = T("Ready");
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(exception);
            StatusLabel.Text = T("Could not copy the attachment into this notes folder.");
            Toast(StatusLabel.Text, NotificationType.Error);
        }
    }

    private void OnEditorDragOver(object? sender, DragEventArgs e)
    {
        if (_readOnly)
        {
            e.DragEffects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        e.DragEffects = e.DataTransfer.TryGetFiles()?.Any() == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

        private async Task<bool> EnsureCurrentNoteAsync()
    {
        if (_currentPath.Length > 0)
            return true;
        var folder = SelectedFolderPath();
        var protectedFolder = folder.Length == 0 ? null : _vault.FindProtectedFolder(folder);
        if (protectedFolder is not null && !_unlockedFolders.ContainsKey(protectedFolder))
        {
            StatusLabel.Text = T("Unlock the folder before creating a note.");
            return false;
        }
        try
        {
            var parent = folder.Length == 0 ? _vault.Root : _vault.FullPath(folder);
            var extension = protectedFolder is null ? ".md" : ".evnote";
            Directory.CreateDirectory(parent);
            var number = 1;
            string title;
            string path;
            do
            {
                title = number == 1 ? T("Untitled") : $"{T("Untitled")} {number}";
                path = Path.Combine(parent, title + extension);
                number++;
            } while (File.Exists(path));

            var bytes = new UTF8Encoding(false).GetBytes(CurrentEditorText);
            if (protectedFolder is not null)
                bytes = _encryptionService.Encrypt(bytes, _unlockedFolders[protectedFolder],
                    Path.GetFileName(path));
            await VaultFileService.WriteAtomicAsync(path, bytes);
            _vault.InvalidateFileCache();

            var relative = Path.GetRelativePath(_vaultPath, path);
            _loadingNote = true;
            _currentPath = relative;
            SetNotePassword(protectedFolder is null ? null : _unlockedFolders[protectedFolder].Clone());
            _markdownEditor.ImageBasePath = Path.GetDirectoryName(path);
            NoteTitle.Text = title;
            NoteSubtitle.Text = relative.Replace(Path.DirectorySeparatorChar, '/');
            _loadingNote = false;
            SetNoteActionsEnabled(true);
            UpdateEncryptionAction();
            RefreshNotes();
            NotesList.SelectedItem = _notes.FirstOrDefault(note => note.RelativePath == relative);
            FocusNoteEditor();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           CryptographicException or ArgumentException or
                                           System.Security.SecurityException)
        {
            _loadingNote = false;
            StatusLabel.Text = T("Could not save the note.");
            return false;
        }
    }
}
