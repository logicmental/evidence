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
    private async Task CreateNoteFromEditorAsync(string markdown)
    {
        _creatingNoteFromEditor = true;
        try
        {
            var folder = SelectedFolderPath();
            var protectedFolder = folder.Length == 0 ? null : _vault.FindProtectedFolder(folder);
            if (protectedFolder is not null && !_unlockedFolders.TryGetValue(protectedFolder, out _))
            {
                var password = await ShowPasswordDialogAsync(T("Unlock folder"), T("Password"));
                if (password is null)
                    return;
                if (!_vault.VerifyFolderPassword(protectedFolder, password))
                {
                    password.Dispose();
                    StatusLabel.Text = T("The password is incorrect.");
                    return;
                }
                _unlockedFolders[protectedFolder] = password;
            }

            if (markdown.Length == 0)
                return;
            var parent = folder.Length == 0 ? _vault.Root : _vault.FullPath(folder);
            Directory.CreateDirectory(parent);
            string title;
            string path;
            if (protectedFolder is not null)
            {
                
                title = T("Untitled");
                path = Path.Combine(parent, "enc-" + Guid.NewGuid().ToString("N")[..12] + ".evnote");
            }
            else
            {
                var number = 1;
                do
                {
                    title = number == 1 ? T("Untitled") : $"{T("Untitled")} {number}";
                    path = Path.Combine(parent, title + ".md");
                    number++;
                } while (File.Exists(path));
            }

            byte[] content;
            EncryptionService.SecurePassword? folderPassword = null;
            if (protectedFolder is not null)
            {
                folderPassword = _unlockedFolders[protectedFolder];
                content = _encryptionService.EncryptNote(
                    EncryptedNotePayload.Create(title, markdown, []), folderPassword,
                    Path.GetFileName(path));
            }
            else
            {
                content = new UTF8Encoding(false).GetBytes(markdown);
            }
            await VaultFileService.WriteAtomicAsync(path, content);
            _vault.InvalidateFileCache();

            var relativePath = Path.GetRelativePath(_vaultPath, path);
            if (folderPassword is not null)
            {
                _encryptedTitles[relativePath] = title;
                _encryptedTags[relativePath] = [];
            }
            _loadingNote = true;
            _currentPath = relativePath;
            SetNotePassword(folderPassword?.Clone());
            
            
            _markdownEditor.ImageBasePath = Path.GetDirectoryName(path);
            NoteTitle.Text = title;
            NoteSubtitle.Text = relativePath.Replace(Path.DirectorySeparatorChar, '/');
            TagsInput.Text = string.Empty;
            _dirty = !string.Equals(CurrentEditorText, markdown, StringComparison.Ordinal);
            DirtyIndicator.IsVisible = _dirty;
            SetNoteActionsEnabled(true);
            UpdateEncryptionAction();
            _loadingNote = false;

            RefreshNotes();
            NotesList.SelectedItem = _notes.FirstOrDefault(note => note.RelativePath == relativePath);
            UpdateCurrentLinks();
            FocusNoteEditor();
            if (_dirty)
                await SaveNoteAsync();
            StatusLabel.Text = T("Ready");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           CryptographicException or ArgumentException or
                                           System.Security.SecurityException)
        {
            _loadingNote = false;
            StatusLabel.Text = T("Could not save the note.");
        }
        finally
        {
            _loadingNote = false;
            _creatingNoteFromEditor = false;
        }
    }

    private async Task OpenSelectedNoteAsync()
    {
        if (NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault() is not NoteItem note ||
            note.RelativePath == _currentPath)
            return;
        if (!await PrepareToLeaveNoteAsync())
        {
            _refreshingNotes = true;
            NotesList.SelectedItem = _notes.FirstOrDefault(item => item.RelativePath == _currentPath);
            _refreshingNotes = false;
            return;
        }
        await LoadNoteAsync(note.RelativePath);
    }

    private async Task<bool> PrepareToLeaveNoteAsync()
    {
        if (!_dirty)
            return true;
        var choice = await ShowUnsavedDialogAsync();
        if (choice == UnsavedChoice.Cancel)
            return false;
        return choice == UnsavedChoice.Discard || await SaveNoteAsync();
    }

        private void RefreshNotes() => _ = RefreshNotesAsync();

    private int _refreshGeneration;

    private async Task RefreshNotesAsync()
    {
        var generation = Interlocked.Increment(ref _refreshGeneration);
        var selectedPath = _currentPath;
        var folder = FolderFilter.SelectedItem?.ToString() ?? string.Empty;
        if (folder == T("All folders"))
            folder = string.Empty;
        var selectedTag = TagsFilter.SelectedItem?.ToString();
        if (selectedTag == T("All tags"))
            selectedTag = null;
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        var protectedMatches = query.Length > 0 ? ProtectedSearchMatches(query) : [];
        ISet<string>? indexedPaths = null;
        var shouldBuildSearchIndex = query.Length > 0 &&
                                     _vault.CountNotes() >= SearchIndex.MinimumNotes &&
                                     !_searchIndex.IsReady && !_searchIndexBuildFailed;
        if (_searchIndex.IsReady && query.Length > 0)
        {
            try
            {
                indexedPaths = new HashSet<string>(await _searchIndex.SearchAsync(query),
                    StringComparer.OrdinalIgnoreCase);
            }
            catch (SqliteException)
            {
                _searchIndex.MarkDirty();
                _searchIndexBuildFailed = false;
                shouldBuildSearchIndex = _vault.CountNotes() >= SearchIndex.MinimumNotes;
                StatusLabel.Text = T("Could not index the notes.");
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        
        
        if (generation != Volatile.Read(ref _refreshGeneration))
            return;

        var allNotes = _vault.GetItems(string.Empty, string.Empty);
        _titles.Clear();
        foreach (var note in allNotes.Where(note => !note.IsAttachment &&
                     (_vault.FindProtectedFolder(note.RelativePath) is not { } protectedFolder ||
                      _unlockedFolders.ContainsKey(protectedFolder))))
            _titles[note.RelativePath] = note.Title;

        var found = _vault.GetItems(query, folder,
                IsEncrypted(_currentPath) && _notePassword is not null ? _currentPath : string.Empty,
                IsEncrypted(_currentPath) && _notePassword is not null ? CurrentEditorText : string.Empty,
                indexedPaths, searchContents: !shouldBuildSearchIndex)
            .Concat(allNotes.Where(note => protectedMatches.Contains(note.RelativePath,
                StringComparer.OrdinalIgnoreCase)))
            .GroupBy(note => note.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            
            .Where(note => !note.IsAttachment)
            .Where(note => selectedTag is null ||
                           _vault.Tags.TryGetValue(note.RelativePath, out var tags) &&
                           tags.Contains(selectedTag, StringComparer.OrdinalIgnoreCase));
        _refreshingNotes = true;
        try
        {
            _notes.Clear();
            foreach (var note in found.Where(note => note.IsAttachment ||
                         _vault.FindProtectedFolder(note.RelativePath) is not { } protectedFolder ||
                         _unlockedFolders.ContainsKey(protectedFolder)))
                _notes.Add(DescribeNote(note));
            NoteCount.Text = _notes.Count.ToString();
            NotesList.SelectedItem = _notes.FirstOrDefault(note => note.RelativePath == selectedPath);
        }
        finally
        {
            _refreshingNotes = false;
        }
        UpdateDeleteAction();
        UpdateNotesEmptyState();
        RebuildLinks();
        RebuildTabStrip();
        UpdateFolderProtectionAction();
        if (shouldBuildSearchIndex)
            _ = BuildSearchIndexAsync();
    }

        private NoteItem DescribeNote(NoteItem note)
    {
        var described = note;
        if (_encryptedTitles.TryGetValue(note.RelativePath, out var title) && title.Length > 0)
            described = described with { Title = title };
        if (_encryptedTags.TryGetValue(note.RelativePath, out var tags))
            described = described with { TagsDisplay = string.Join(", ", tags) };
        if (_protectedIndex.TitleFor(note.RelativePath) is { Length: > 0 } cachedTitle)
            described = described with { Title = cachedTitle };
        return described with { DateDisplay = ListDate(note.RelativePath) };
    }

    private string ListDate(string relativePath)
    {
        try
        {
            var fullPath = _vault.FullPath(relativePath);
            return File.GetLastWriteTime(fullPath).ToString("d MMMM yyyy  h:mm tt",
                System.Globalization.CultureInfo.CurrentCulture);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           ArgumentException or NotSupportedException)
        {
            return string.Empty;
        }
    }

    private void RefreshTagsFilter()
    {
        var previous = TagsFilter.SelectedItem?.ToString();
        var options = new[] { T("All tags") }.Concat(_vault.Tags.Values.SelectMany(tags => tags)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(tag => tag, StringComparer.CurrentCultureIgnoreCase)).ToArray();
        _updatingTagsFilter = true;
        TagsFilter.ItemsSource = options;
        TagsFilter.SelectedItem = options.Contains(previous) ? previous : options[0];
        _updatingTagsFilter = false;
    }

    private void OnAutoSaveSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (AutoSaveSelector.SelectedItem is not ComboBoxItem { Tag: string value } ||
            !int.TryParse(value, out var seconds) || seconds is not (0 or 15 or 30 or 60))
            return;
        _autoSaveSeconds = seconds;
        _autoSaveTimer.Stop();
        if (_dirty && seconds > 0)
        {
            _autoSaveTimer.Interval = TimeSpan.FromSeconds(seconds);
            _autoSaveTimer.Start();
        }
        SaveSettings();
    }

}
