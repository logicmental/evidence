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
    private async Task CreateFolderAsync() => await CreateFolderAsync(null);

        private async Task CreateSubfolderAsync()
    {
        var parent = SelectedFolderPath();
        if (parent.Length == 0 && _currentPath.Length > 0)
            parent = _vault.Relative(Path.GetDirectoryName(_vault.FullPath(_currentPath))!);
        await CreateFolderAsync(parent);
    }

    private async Task CreateFolderAsync(string? parentOverride)
    {
        var parent = (parentOverride ?? SelectedFolderPath()).Replace('\\', '/').Trim('/');
        var prompt = parent.Length == 0 ? T("Folder name") : $"{T("Subfolder in")} {parent}";
        var requested = await ShowTextDialogAsync(T("New folder"), prompt, string.Empty);
        if (string.IsNullOrWhiteSpace(requested))
            return;
        try
        {
            var folder = _vault.CreateFolder(parent.Length == 0 ? requested : $"{parent}/{requested}");
            RefreshFolderFilter();
            FolderFilter.SelectedItem = folder;
            RefreshNotes();
        }
        catch (ArgumentException)
        {
            StatusLabel.Text = T("The note name is invalid.");
        }
        catch (IOException)
        {
            StatusLabel.Text = T("Could not create the folder.");
        }
    }

    private async Task ProtectFolderAsync()
    {
        var folder = SelectedFolderPath();
        if (folder.Length == 0)
            return;

        var protectedFolder = _vault.FindProtectedFolder(folder);
        if (protectedFolder is not null)
        {
            if (_unlockedFolders.ContainsKey(protectedFolder))
            {
                if (IsInsideFolder(_currentPath, protectedFolder) &&
                    !await PrepareToLeaveNoteAsync())
                    return;
                if (IsInsideFolder(_currentPath, protectedFolder))
                    SetCurrentNote(null);
                if (_unlockedFolders.Remove(protectedFolder, out var savedPassword))
                    savedPassword.Dispose();
                RefreshNotes();
                return;
            }

            var unlockPassword = await ShowPasswordDialogAsync(T("Unlock folder"), T("Password"));
            if (unlockPassword is null)
                return;
            if (!_vault.VerifyFolderPassword(protectedFolder, unlockPassword))
            {
                unlockPassword.Dispose();
                StatusLabel.Text = T("The password is incorrect.");
                return;
            }
            _unlockedFolders[protectedFolder] = unlockPassword;
            RefreshNotes();
            return;
        }

        if (!await PrepareToLeaveNoteAsync())
            return;
        using var password = await ShowPasswordDialogAsync(T("Protect folder"), T("Password"));
        if (password is null || password.IsEmpty)
        {
            if (password is not null)
                StatusLabel.Text = T("The password cannot be empty.");
            return;
        }
        using var confirmation = await ShowPasswordDialogAsync(T("Protect folder"), T("Confirm password"));
        if (confirmation is null)
            return;
        if (!password.Matches(confirmation))
        {
            StatusLabel.Text = T("Passwords do not match.");
            return;
        }

        try
        {
            var absoluteFolder = _vault.FullPath(folder);
            var noteFiles = Directory.EnumerateFiles(absoluteFolder, "*", SearchOption.AllDirectories)
                .Where(path => Path.GetExtension(path) is var extension &&
                    (extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                     extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase) ||
                     extension.Equals(".evnote", StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            var pending = new List<(string Source, string Destination, byte[] Contents, string Title,
                IReadOnlyList<string> Tags, bool Rename)>();
            var existingEncrypted = new List<(string Relative, string Title, IReadOnlyList<string> Tags)>();
            foreach (var source in noteFiles)
            {
                var bytes = await File.ReadAllBytesAsync(source);
                var oldRelative = _vault.Relative(source);
                if (Path.GetExtension(source).Equals(".evnote", StringComparison.OrdinalIgnoreCase))
                {
                    
                    EncryptedNotePayload? notePayload = null;
                    byte[]? verifiedContents = null;
                    var sourceName = Path.GetFileName(source);
                    if (!_encryptionService.TryDecryptNote(bytes, password, out notePayload, sourceName) &&
                        !_encryptionService.TryDecrypt(bytes, password, out verifiedContents, sourceName))
                    {
                        StatusLabel.Text = T("A note in this folder uses a different password.");
                        return;
                    }
                    if (notePayload is not null)
                    {
                        existingEncrypted.Add((oldRelative, notePayload.Title,
                            notePayload.Tags ?? []));
                    }
                    else if (verifiedContents is not null)
                    {
                        
                        var legacyTitle = Path.GetFileNameWithoutExtension(source);
                        var legacyTags = _vault.Tags.GetValueOrDefault(oldRelative) ?? [];
                        var legacyPayload = EncryptedNotePayload.Create(legacyTitle,
                            Encoding.UTF8.GetString(verifiedContents), legacyTags);
                        var legacyDestination = Path.Combine(Path.GetDirectoryName(source)!,
                            "enc-" + Guid.NewGuid().ToString("N")[..12] + ".evnote");
                        if (File.Exists(legacyDestination))
                        {
                            StatusLabel.Text = T("A note with that name already exists.");
                            return;
                        }
                        pending.Add((source, legacyDestination,
                            _encryptionService.EncryptNote(legacyPayload, password,
                                Path.GetFileName(legacyDestination)),
                            legacyTitle, legacyTags, true));
                    }
                    if (verifiedContents is not null)
                        CryptographicOperations.ZeroMemory(verifiedContents);
                    continue;
                }

                
                
                var title = Path.GetFileNameWithoutExtension(source);
                var tags = _vault.Tags.GetValueOrDefault(oldRelative) ?? [];
                var payload = EncryptedNotePayload.Create(title, Encoding.UTF8.GetString(bytes), tags);
                var destination = Path.Combine(Path.GetDirectoryName(source)!,
                    "enc-" + Guid.NewGuid().ToString("N")[..12] + ".evnote");
                if (File.Exists(destination))
                {
                    StatusLabel.Text = T("A note with that name already exists.");
                    return;
                }
                pending.Add((source, destination,
                    _encryptionService.EncryptNote(payload, password, Path.GetFileName(destination)),
                    title, tags, false));
            }

            
            foreach (var (source, destination, contents, title, tags, rename) in pending)
            {
                var oldRelative = _vault.Relative(source);
                var newRelative = _vault.Relative(destination);
                await VaultFileService.WriteAtomicAsync(destination, contents);
                if (rename)
                    File.Delete(source);
                _vault.RemoveTags(oldRelative);
                if (rename)
                {
                    _encryptedTitles.Remove(oldRelative);
                    _encryptedTags.Remove(oldRelative);
                }
                _encryptedTitles[newRelative] = title;
                _encryptedTags[newRelative] = [.. tags];
                if (_titles.Remove(oldRelative, out var oldTitle))
                    _titles[newRelative] = oldTitle;
                if (_links.Remove(oldRelative, out var oldLinks))
                    _links[newRelative] = oldLinks;
                if (_noteLayouts.Remove(oldRelative, out var oldLayout))
                    _noteLayouts[newRelative] = oldLayout;
            }
            foreach (var (relative, title, tags) in existingEncrypted)
            {
                _vault.RemoveTags(relative);
                _encryptedTitles[relative] = title;
                _encryptedTags[relative] = [.. tags];
            }
            _vault.InvalidateFileCache();
            _vault.SetFolderPassword(folder, password);
            var protectedPath = _vault.FindProtectedFolder(folder) ?? folder.Replace('\\', '/');
            if (_unlockedFolders.Remove(protectedPath, out var previousPassword))
                previousPassword.Dispose();
            _unlockedFolders[protectedPath] = password.Clone();
            SetCurrentNote(null);
            RefreshNotes();
            StatusLabel.Text = T("Folder protected.");
            Toast(T("Folder protected."), NotificationType.Success);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            StatusLabel.Text = T("Could not protect the folder.");
        }
    }

}
