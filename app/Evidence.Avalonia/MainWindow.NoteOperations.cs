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
    private async Task CreateNoteAsync()
    {
        if (!await PrepareToLeaveNoteAsync())
            return;
        var templates = _vault.GetTemplateNames();
        string? selectedTemplate = null;
        if (templates.Count > 0)
        {
            var choices = new[] { T("Blank") }.Concat(templates).ToArray();
            var choice = await ShowChoiceDialogAsync(T("New note"), T("Template"), choices);
            if (choice is null)
                return;
            if (choice != T("Blank"))
                selectedTemplate = choice;
        }
        var folder = SelectedFolderPath();
        var protectedFolder = folder.Length == 0 ? null : _vault.FindProtectedFolder(folder);
        if (protectedFolder is not null && !_unlockedFolders.ContainsKey(protectedFolder))
        {
            StatusLabel.Text = T("Unlock the folder before creating a note.");
            return;
        }
        var parent = folder.Length == 0 ? _vault.Root : _vault.FullPath(folder);
        Directory.CreateDirectory(parent);
        var number = 1;
        string title;
        string path;
        do
        {
            title = number == 1 ? T("Untitled") : $"{T("Untitled")} {number}";
            
            var fileName = protectedFolder is null
                ? title + ".md"
                : "enc-" + Guid.NewGuid().ToString("N")[..12] + ".evnote";
            path = Path.Combine(parent, fileName);
            number++;
        } while (File.Exists(path));

        try
        {
            var content = selectedTemplate is null ? string.Empty : _vault.ReadTemplate(selectedTemplate)
                .Replace("{{title}}", title, StringComparison.Ordinal)
                .Replace("{{date}}", DateTime.Now.ToString("yyyy-MM-dd"), StringComparison.Ordinal);
            var bytes = new UTF8Encoding(false).GetBytes(content);
            if (protectedFolder is not null)
                bytes = _encryptionService.EncryptNote(
                    EncryptedNotePayload.Create(title, content, []), _unlockedFolders[protectedFolder],
                    Path.GetFileName(path));
            await VaultFileService.WriteAtomicAsync(path, bytes);
            _vault.InvalidateFileCache();
            var relative = Path.GetRelativePath(_vaultPath, path);
            if (protectedFolder is not null)
            {
                _encryptedTitles[relative] = title;
                _encryptedTags[relative] = [];
            }
            RefreshNotes();
            var createdNote = _notes.FirstOrDefault(note => note.RelativePath == relative);
            NotesList.SelectedItem = createdNote;
            await AnimateNoteRowAsync(relative);
            await LoadNoteAsync(relative);
            NotesList.SelectedItem = _notes.FirstOrDefault(note => note.RelativePath == relative);
            FocusNoteEditor();
        }
        catch (IOException)
        {
            StatusLabel.Text = T("Could not save the note.");
        }
        catch (CryptographicException)
        {
            StatusLabel.Text = T("Could not lock sensitive memory; encryption was not completed.");
        }
    }

    private async Task<bool> SaveNoteAsync()
    {
        if (_currentPath.Length == 0)
            return false;
        try
        {
            var path = _vault.FullPath(_currentPath);
            var external = await _writeGuard.CheckAsync(path);
            if (external != ExternalChange.None && !await ResolveExternalChangeAsync(path, external))
                return false;
            byte[] content;
            if (IsEncrypted(_currentPath))
            {
                if (_notePassword is null)
                    return false;
                var title = NoteTitle.Text ?? string.Empty;
                var tags = NormalizeTags(TagsInput.Text);
                
                
                content = _encryptionService.EncryptNote(
                    EncryptedNotePayload.Create(title, CurrentEditorText, tags), _notePassword,
                    Path.GetFileName(path));
                _encryptedTitles[_currentPath] = title;
                _encryptedTags[_currentPath] = tags;
                if (_vault.Tags.ContainsKey(_currentPath))
                    _vault.RemoveTags(_currentPath);
            }
            else
            {
                content = Encoding.UTF8.GetBytes(CurrentEditorText);
                _vault.SetTags(_currentPath, (TagsInput.Text ?? string.Empty).Split(','));
            }
            
            if (File.Exists(path))
                await _history.SaveAsync(_currentPath, await File.ReadAllBytesAsync(path));
            await VaultFileService.WriteAtomicAsync(path, content);
            await _writeGuard.RememberAsync(path);
            UpdateCurrentLinks();
            _dirty = false;
            _autoSaveTimer.Stop();
            ShowSavedState(_autoSaving);
            RefreshTagsFilter();
            RefreshNotes();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusLabel.Text = T("Could not save the note.");
            Toast(T("Could not save the note."), NotificationType.Error);
            return false;
        }
        catch (CryptographicException)
        {
            StatusLabel.Text = T("Could not lock sensitive memory; encryption was not completed.");
            return false;
        }
    }

        private async Task ShowNoteHistoryAsync()
    {
        if (_currentPath.Length == 0)
        {
            StatusLabel.Text = T("Select a note");
            return;
        }
        var relative = _currentPath;
        var versions = _history.List(relative)
            .Select(timestamp =>
            {
                var bytes = _history.Read(relative, timestamp) ?? [];
                var label = timestamp.Split('-')[0];
                DateTimeOffset.TryParseExact(label, "yyyyMMddTHHmmssfffffffZ",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal |
                    DateTimeStyles.AdjustToUniversal, out var time);
                return new HistoryVersion(timestamp,
                    time == default ? DateTimeOffset.UtcNow : time, bytes.Length);
            })
            .ToArray();
        var list = new ListBox
        {
            MinHeight = 180,
            ItemTemplate = new FuncDataTemplate<HistoryVersion>((version, _) =>
                new TextBlock
                {
                    Text = version is null ? string.Empty :
                        version.Time.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.CurrentCulture) +
                        "  ·  " + version.Bytes + " " + T("bytes"),
                    FontSize = 13,
                    Padding = new Thickness(8, 6)
                })
        };
        list.ItemsSource = versions;
        var restore = new Button { Content = T("Restore this version"), Classes = { "primary" },
            IsEnabled = versions.Length > 0 };
        var empty = new TextBlock { Text = T("No saved versions"), IsVisible = versions.Length == 0,
            Classes = { "tertiary" } };
        var mainPanel = new StackPanel
        {
            Spacing = 12, Width = 440,
            Children = { list, empty, restore }
        };
        var question = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 400 };
        var confirmYes = new Button { Content = T("Continue"), Classes = { "danger" } };
        var confirmNo = new Button { Content = T("Cancel"), Classes = { "Flat" } };
        var confirmPanel = new StackPanel
        {
            IsVisible = false, Spacing = 12, Width = 440,
            Children = { question, new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 8, Children = { confirmYes, confirmNo } } }
        };
        var content = new Grid { Children = { mainPanel, confirmPanel } };
        HistoryVersion? pending = null;
        list.SelectionChanged += (_, _) =>
        {
            pending = list.SelectedItem as HistoryVersion;
            restore.IsEnabled = pending is not null;
        };
        void HideConfirmation()
        {
            pending = null;
            confirmPanel.IsVisible = false;
            mainPanel.IsVisible = true;
        }
        restore.Click += (_, _) =>
        {
            if (pending is null)
                return;
            question.Text = T("Restore this version") + "?";
            mainPanel.IsVisible = false;
            confirmPanel.IsVisible = true;
        };
        confirmNo.Click += (_, _) => HideConfirmation();
        confirmYes.Click += async (_, _) =>
        {
            var selected = pending;
            HideConfirmation();
            if (selected is null)
                return;
            confirmYes.IsEnabled = false;
            try
            {
                var bytes = _history.Read(relative, selected.Timestamp);
                if (bytes is null)
                    return;
                if (_dirty && !await SaveNoteAsync())
                    return;
                var path = _vault.FullPath(relative);
                if (File.Exists(path))
                    await _history.SaveAsync(relative, await File.ReadAllBytesAsync(path));
                await VaultFileService.WriteAtomicAsync(path, bytes);
                await _writeGuard.RememberAsync(path);
                _dialogManager.DismissDialog();
                await LoadNoteAsync(relative);
                Toast(T("Restored"), NotificationType.Success);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusLabel.Text = exception.Message;
                confirmYes.IsEnabled = true;
            }
        };
        _dialogManager.CreateDialog()
            .WithTitle(T("Version history"))
            .WithContent(content)
            .WithActionButton(T("Close"), _ => { }, true, ["Flat"])
            .TryShow();
        await Task.CompletedTask;
    }

        private async Task<bool> ResolveExternalChangeAsync(string path, ExternalChange change)
    {
        var message = change == ExternalChange.Missing
            ? T("The file was removed outside the application.")
            : T("The file was changed outside the application.");
        var reload = T("Reload");
        var overwrite = T("Overwrite");
        var saveCopy = T("Save a copy nearby");
        var choice = await ShowChoiceDialogAsync(T("External changes"), message,
            [reload, overwrite, saveCopy]);
        if (choice is null)
            return false;
        if (string.Equals(choice, overwrite, StringComparison.Ordinal))
            return true;
        if (string.Equals(choice, saveCopy, StringComparison.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var extension = Path.GetExtension(path);
            var target = Path.Combine(Path.GetDirectoryName(path)!,
                name + ".conflict-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + extension);
            await File.WriteAllBytesAsync(target, Encoding.UTF8.GetBytes(CurrentEditorText));
            StatusLabel.Text = T("Saved %1").Replace("%1", Path.GetFileName(target));
            _dirty = false;
        }
        else
        {
            await LoadNoteAsync(_currentPath);
        }
        await _writeGuard.RememberAsync(path);
        return false;
    }

        private async Task RenameNoteAsync(string? relativePath = null)
    {
        var targetPath = relativePath
            ?? NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault()?.RelativePath
            ?? _currentPath;
        if (string.IsNullOrWhiteSpace(targetPath))
            return;
        var currentFullPath = Path.Combine(_vaultPath, targetPath);
        if (!File.Exists(currentFullPath))
        {
            StatusLabel.Text = T("Could not rename the note.");
            return;
        }
        
        
        if (!await PrepareToLeaveNoteAsync())
            return;
        if (!targetPath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase))
        {
            if (_notes.FirstOrDefault(note => note.RelativePath == targetPath)
                is not { IsAttachment: false })
                return;
            await LoadNoteAsync(targetPath);
            if (!targetPath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase))
                return;
        }

        
        
        var oldTitle = IsEncrypted(targetPath)
            ? _encryptedTitles.GetValueOrDefault(targetPath)
              ?? _protectedIndex.TitleFor(targetPath)
              ?? Path.GetFileNameWithoutExtension(currentFullPath)
            : Path.GetFileNameWithoutExtension(currentFullPath);
        var newTitle = await ShowTextDialogAsync(T("Rename note"), T("Note name"), oldTitle);
        if (string.IsNullOrWhiteSpace(newTitle) || newTitle == oldTitle)
            return;
        if (newTitle.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            newTitle.IndexOfAny("<>:\"/\\|?*".ToCharArray()) >= 0 || newTitle is "." or "..")
        {
            StatusLabel.Text = T("The note name is invalid.");
            return;
        }

        if (IsEncrypted(targetPath))
        {
            
            
            if (_notePassword is null)
            {
                StatusLabel.Text = T("Unlock the note to rename it.");
                return;
            }
            NoteTitle.Text = newTitle;
            if (!await SaveNoteAsync())
                return;
            if (_searchProtectedNotes && _protectedIndex.IsUnlocked)
            {
                _protectedIndex.Add(targetPath, newTitle, CurrentEditorText,
                    NormalizeTags(TagsInput.Text));
                _protectedIndex.Save();
            }
            
            
            NoteTitle.Text = newTitle;
            NoteSubtitle.Text = targetPath.Replace(Path.DirectorySeparatorChar, '/');
            RefreshNotes();
            StatusLabel.Text = T("Saved");
            return;
        }

        var extension = Path.GetExtension(currentFullPath);
        var destination = Path.Combine(Path.GetDirectoryName(currentFullPath)!, newTitle + extension);
        if (File.Exists(destination))
        {
            StatusLabel.Text = T("A note with that name already exists.");
            return;
        }
        try
        {
            var oldRelative = Path.GetRelativePath(_vaultPath, currentFullPath);
            File.Move(currentFullPath, destination);
            
            
            
            _vault.InvalidateFileCache();
            var newRelative = Path.GetRelativePath(_vaultPath, destination);
            _currentPath = newRelative;
            
            _history.Move(oldRelative, newRelative);
            _writeGuard.Forget(currentFullPath);
            _vault.MoveTags(oldRelative, newRelative);
            if (_noteLayouts.Remove(oldRelative, out var layout))
            {
                _noteLayouts[newRelative] = layout;
                SaveNoteLayouts();
            }
            RenameNavigationPath(oldRelative, newRelative);
            _searchIndex.MarkDirty();
            RefreshNotes();
            await LoadNoteAsync(newRelative);
            NoteTitle.Text = newTitle;
            NoteSubtitle.Text = newRelative.Replace(Path.DirectorySeparatorChar, '/');
            NotesList.SelectedItem = _notes.FirstOrDefault(note => note.RelativePath == newRelative);
        }
        catch (IOException)
        {
            StatusLabel.Text = T("Could not rename the note.");
        }
    }

    private async Task MoveNoteToTrashAsync()
    {
        var selectedAttachment = NotesList.SelectedItems?.OfType<NoteItem>()
            .FirstOrDefault(note => note.IsAttachment);
        if (selectedAttachment is not null)
        {
            if (!await ShowConfirmationAsync(T("Delete attachment"),
                    T("Delete this attachment permanently? Links to it in notes will stop working.")))
                return;
            try
            {
                _vault.DeleteAttachment(selectedAttachment.RelativePath);
                _vault.InvalidateFileCache();
                RefreshNotes();
                StatusLabel.Text = T("Ready");
            }
            catch (Exception)
            {
                
                
                _vault.InvalidateFileCache();
                try
                {
                    RefreshNotes();
                }
                catch (Exception)
                {
                }
                StatusLabel.Text = T("Could not delete the attachment.");
                Toast(T("Could not delete the attachment."), NotificationType.Error);
            }
            return;
        }

        if (_currentPath.Length == 0 ||
            !await ShowConfirmationAsync(T("Delete note?"), T("Move this note to the trash?")))
            return;
        if (_dirty && !await SaveNoteAsync())
            return;
        var deletedPath = _currentPath;
        await AnimateNoteRowAsync(deletedPath, fadeOut: true);

        var currentNotes = _notes.Where(note => !note.IsAttachment).ToArray();
        var deletedNoteIndex = Array.FindIndex(currentNotes,
            note => note.RelativePath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase));
        var source = Path.Combine(_vaultPath, _currentPath);
        var trashRoot = Path.Combine(_vaultPath, ".evidence", "trash");
        var entryName = $"{DateTime.UtcNow:yyyyMMdd'T'HHmmssfff}-{Guid.NewGuid():N}";
        var entryDirectory = Path.Combine(trashRoot, entryName);
        try
        {
            Directory.CreateDirectory(entryDirectory);
            var storedName = Path.GetFileName(source);
            var tags = _vault.Tags.GetValueOrDefault(_currentPath) ?? [];
            await File.WriteAllTextAsync(Path.Combine(entryDirectory, "manifest.json"),
                JsonSerializer.Serialize(new TrashManifest(_currentPath, storedName, tags)), new UTF8Encoding(false));
            File.Move(source, Path.Combine(entryDirectory, storedName));
            
            
            _vault.InvalidateFileCache();
            _vault.RemoveTags(_currentPath);
            if (_noteLayouts.Remove(_currentPath))
                SaveNoteLayouts();
            SetCurrentNote(null);
            RefreshTagsFilter();
            RefreshNotes();
            var remainingNotes = _notes.Where(note => !note.IsAttachment).ToArray();
            if (remainingNotes.Length > 0)
            {
                var nextNote = remainingNotes[Math.Clamp(deletedNoteIndex, 0, remainingNotes.Length - 1)];
                NotesList.SelectedItem = nextNote;
                await LoadNoteAsync(nextNote.RelativePath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await AnimateNoteRowAsync(deletedPath);
            StatusLabel.Text = T("Could not move the note to the trash.");
        }
    }

    private async Task OpenFolderAsync()
    {
        if (!await PrepareToLeaveNoteAsync())
            return;
        var selection = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = T("Choose notes location"),
            AllowMultiple = false
        });
        if (selection.Count == 0)
            return;
        if (_legacyMigrationPending)
            MigrateLegacyVault(selection[0].Path.LocalPath);
        ClearUnlockedFolderPasswords();
        _vaultPath = selection[0].Path.LocalPath;
        _customVaultPath = !PathsEqual(_vaultPath, Path.Combine(AppContext.BaseDirectory, "Notes"));
        Directory.CreateDirectory(_vaultPath);
        _links.Clear();
        _linkFileVersions.Clear();
        _searchIndexBuildFailed = false;
        _vault = _vaultServiceFactory.Create(_vaultPath);
        _history = new NoteHistoryService(_vaultPath);
        _writeGuard = new NoteWriteGuard();
        _protectedIndex = new ProtectedSearchIndex(_vaultPath);
        ConfigureSecureAttachments();
        _searchIndex = CreateSearchIndex(_vaultPath);
        LoadNoteLayouts();
        LoadMediaSizes();
        VaultPathLabel.Text = _vaultPath;
        SetCurrentNote(null);
        RefreshFolderFilter();
        RefreshTagsFilter();
        RefreshNotes();
        SetupWatcher();
        SaveSettings();
    }

}
