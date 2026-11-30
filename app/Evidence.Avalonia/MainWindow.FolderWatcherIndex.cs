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
    private string SelectedFolderPath()
    {
        var folder = FolderFilter.SelectedItem?.ToString() ?? string.Empty;
        return folder == T("All folders") ? string.Empty : folder;
    }

    private static bool IsInsideFolder(string relativePath, string folder)
    {
        var path = relativePath.Replace('\\', '/');
        var normalizedFolder = folder.Replace('\\', '/').TrimEnd('/');
        return path.StartsWith(normalizedFolder + "/", StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateFolderProtectionAction()
    {
        var folder = SelectedFolderPath();
        var protectedFolder = folder.Length == 0 ? null : _vault.FindProtectedFolder(folder);
        ProtectFolderButton.IsEnabled = folder.Length > 0;
        ProtectFolderButton.Content = T(protectedFolder is null
            ? "Protect folder"
            : _unlockedFolders.ContainsKey(protectedFolder) ? "Lock folder" : "Unlock folder");
    }

    private void RefreshFolderFilter()
    {
        var previous = FolderFilter.SelectedItem?.ToString();
        var options = _vault.GetFolders().Select(folder =>
            folder.Length == 0 ? T("All folders") : folder).ToArray();
        FolderFilter.ItemsSource = options;
        FolderFilter.SelectedItem = options.Contains(previous) ? previous : options.FirstOrDefault();
    }

    private void SetupWatcher()
    {
        _watcher?.Dispose();
        _watcher = new FileSystemWatcher(_vaultPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
            EnableRaisingEvents = true
        };
        FileSystemEventHandler changed = (_, e) =>
        {
            if (!IsSearchIndexArtifact(e.FullPath))
                Dispatcher.UIThread.Post(ScheduleRefresh);
        };
        RenamedEventHandler renamed = (_, e) =>
        {
            
            
            if (!IsSearchIndexArtifact(e.FullPath) || !IsSearchIndexArtifact(e.OldFullPath))
                Dispatcher.UIThread.Post(ScheduleRefresh);
        };
        _watcher.Changed += changed;
        _watcher.Created += changed;
        _watcher.Deleted += changed;
        _watcher.Renamed += renamed;
    }

    private void ScheduleRefresh()
    {
        _vault.InvalidateFileCache();
        _searchIndex.MarkDirty();
        _searchIndexBuildFailed = false;
        
        
        _refreshWorker?.Request();
    }

    private bool IsSearchIndexArtifact(string fullPath)
    {
        var relative = Path.GetRelativePath(_vaultPath, fullPath).Replace('\\', '/');
        
        return relative.Equals(".evidence", StringComparison.OrdinalIgnoreCase) ||
               relative.StartsWith(".evidence" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               relative.StartsWith(".evidence/", StringComparison.OrdinalIgnoreCase);
    }

    private async Task BuildSearchIndexAsync()
    {
        var index = _searchIndex;
        if (ReferenceEquals(_searchIndexBuildingFor, index))
            return;

        var manager = _vault;
        var cancellationToken = _lifetimeCancellation.Token;
        _searchIndexBuildingFor = index;
        _searchIndexBuildFailed = false;
        OperationProgress.Value = 0;
        OperationProgress.IsVisible = true;
        StatusLabel.Text = T("Indexing notes...");
        var completed = false;
        try
        {
            var documents = await Task.Run(
                () => manager.GetSearchDocuments(cancellationToken), cancellationToken);
            var progress = new Progress<int>(value =>
            {
                if (ReferenceEquals(index, _searchIndex))
                    OperationProgress.Value = value;
            });
            await index.SynchronizeAsync(documents, progress, cancellationToken);
            completed = true;
            if (ReferenceEquals(index, _searchIndex))
            {
                OperationProgress.IsVisible = false;
                if (index.IsReady)
                {
                    StatusLabel.Text = T("Ready");
                    RefreshNotes();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           SqliteException or InvalidOperationException)
        {
            if (ReferenceEquals(index, _searchIndex))
            {
                _searchIndexBuildFailed = true;
                OperationProgress.IsVisible = false;
                StatusLabel.Text = T("Could not index the notes.");
            }
        }
        finally
        {
            if (ReferenceEquals(_searchIndexBuildingFor, index))
                _searchIndexBuildingFor = null;
            if (completed && ReferenceEquals(index, _searchIndex) && !index.IsReady &&
                !cancellationToken.IsCancellationRequested)
                _ = BuildSearchIndexAsync();
        }
    }

    private static SearchIndex CreateSearchIndex(string vaultPath) =>
        new(Path.Combine(vaultPath, ".evidence", "search-index.sqlite3"));

    private bool IsEncrypted(string path) =>
        Path.GetExtension(path).Equals(".evnote", StringComparison.OrdinalIgnoreCase);

    private void UpdateEncryptionAction()
    {
        var source = IsEncrypted(_currentPath)
            ? (_notePassword is null ? "Unlock note" : "Lock note")
            : "Encrypt note";
        EncryptButton.Content = T(source);
        EncryptButton.IsEnabled = _currentPath.Length > 0;
        var canRemovePassword = IsEncrypted(_currentPath) && _notePassword is not null &&
                                _vault.FindProtectedFolder(_currentPath) is null;
        RemovePasswordButton.IsVisible = canRemovePassword;
        RemovePasswordButton.IsEnabled = canRemovePassword;
    }

    private void UpdateCurrentLinks()
    {
        if (_currentPath.Length == 0 || IsEncrypted(_currentPath) && _notePassword is null)
            return;
        var outgoing = _markdownService.ExtractWikiLinks(CurrentEditorText)
            .Select(ResolveWikiLink)
            .Where(path => path is not null).Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _links[_currentPath] = outgoing;
        if (!IsEncrypted(_currentPath))
        {
            var fileInfo = new FileInfo(_vault.FullPath(_currentPath));
            if (fileInfo.Exists)
                _linkFileVersions[_currentPath] = (fileInfo.LastWriteTimeUtc, fileInfo.Length);
        }
    }

    private void RebuildLinks()
    {
        foreach (var path in _links.Keys.Where(path => !_titles.ContainsKey(path)).ToArray())
        {
            _links.Remove(path);
            _linkFileVersions.Remove(path);
        }
        foreach (var path in _titles.Keys)
        {
            if (IsEncrypted(path))
            {
                _links.Remove(path);
                _linkFileVersions.Remove(path);
                continue;
            }

            var fullPath = _vault.FullPath(path);
            if (!File.Exists(fullPath))
            {
                _links.Remove(path);
                _linkFileVersions.Remove(path);
                continue;
            }
            var fileInfo = new FileInfo(fullPath);
            var version = (fileInfo.LastWriteTimeUtc, fileInfo.Length);
            if (_links.ContainsKey(path) && _linkFileVersions.TryGetValue(path, out var cachedVersion) &&
                cachedVersion == version)
                continue;

            _links[path] = _markdownService.ExtractWikiLinks(ReadTextFile(fullPath))
                .Select(ResolveWikiLink)
                .Where(path => path is not null).Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _linkFileVersions[path] = version;
        }
        if (_currentPath.Length > 0 && IsEncrypted(_currentPath) && _notePassword is not null)
            UpdateCurrentLinks();
    }

    private string? ResolveWikiLink(string target)
    {
        var match = _titles.FirstOrDefault(pair =>
            pair.Value.Equals(target, StringComparison.OrdinalIgnoreCase) ||
            pair.Key.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(match.Key))
            return match.Key;
        var normalized = target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? target : target + ".md";
        return _titles.Keys.FirstOrDefault(path => path.Equals(normalized,
            StringComparison.OrdinalIgnoreCase));
    }

    private static string ReadTextFile(string path)
    {
        try { return File.ReadAllText(path, Encoding.UTF8); }
        catch (IOException) { return string.Empty; }
    }

}
