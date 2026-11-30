using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls.Notifications;
using Avalonia.Platform.Storage;
using SukiUI.Enums;

namespace Evidence;

public partial class MainWindow
{
        private void ClearProtectedSearchIndex() => _protectedIndex?.Clear();

        private sealed record ProtectedIndexJob(string FullPath, string Relative, string Name,
        EncryptionService.SecurePassword Password, string Title, IReadOnlyList<string> Tags);

    private sealed record ProtectedIndexEntry(string Relative, string Title, string Content,
        IReadOnlyList<string> Tags);

    private async Task BuildProtectedIndexAsync()
    {
        if (!_searchProtectedNotes)
            _searchProtectedNotes = true;
        _protectedIndex.Unlock();

        
        
        var jobs = new List<ProtectedIndexJob>();
        foreach (var file in Directory.EnumerateFiles(_vaultPath, "*.evnote", SearchOption.AllDirectories))
        {
            if (file.Contains(".evidence" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;
            var relative = _vault.Relative(file);
            EncryptionService.SecurePassword? password = null;
            if (relative.Equals(_currentPath, StringComparison.OrdinalIgnoreCase))
                password = _notePassword;
            password ??= _vault.FindProtectedFolder(relative) is { } folder &&
                         _unlockedFolders.TryGetValue(folder, out var unlocked)
                ? unlocked : null;
            if (password is null)
                continue;
            var title = _encryptedTitles.GetValueOrDefault(relative) ??
                        Path.GetFileNameWithoutExtension(file);
            var tags = _encryptedTags.GetValueOrDefault(relative) ?? [];
            jobs.Add(new ProtectedIndexJob(file, relative, Path.GetFileName(file), password,
                title, [.. tags]));
        }

        var entries = await Task.Run(() => DecryptProtectedNotes(jobs, _encryptionService));
        foreach (var entry in entries)
        {
            _encryptedTitles[entry.Relative] = entry.Title;
            _encryptedTags[entry.Relative] = [.. entry.Tags];
            _protectedIndex.Add(entry.Relative, entry.Title, entry.Content, entry.Tags);
        }
        await _protectedIndex.SaveAsync();
        var message = T("Saved %1").Replace("%1", entries.Count.ToString());
        StatusLabel.Text = message;
        Toast(message, NotificationType.Success);
    }

    private static List<ProtectedIndexEntry> DecryptProtectedNotes(
        IReadOnlyList<ProtectedIndexJob> jobs, EncryptionService encryption)
    {
        var entries = new List<ProtectedIndexEntry>(jobs.Count);
        foreach (var job in jobs)
        {
            byte[]? bytes = null;
            try
            {
                bytes = File.ReadAllBytes(job.FullPath);
                var title = job.Title;
                var tags = job.Tags;
                string? content = null;
                if (encryption.TryDecryptNote(bytes, job.Password, out var payload, job.Name) &&
                    payload is not null)
                {
                    title = payload.Title;
                    content = payload.Content;
                    tags = payload.Tags;
                }
                else if (encryption.TryDecrypt(bytes, job.Password, out var plain, job.Name))
                {
                    content = Encoding.UTF8.GetString(plain);
                    CryptographicOperations.ZeroMemory(plain);
                }
                if (content is null)
                    continue;
                entries.Add(new ProtectedIndexEntry(job.Relative, title, content, tags));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                
            }
            finally
            {
                if (bytes is not null)
                    CryptographicOperations.ZeroMemory(bytes);
            }
        }
        return entries;
    }

        private async Task BackupVaultAsync()
    {
        var decrypt = T("Decrypt notes");
        var keep = T("Keep .evnote/.evatt as is");
        var choice = await ShowChoiceDialogAsync(T("Export vault to ZIP"),
            T("Choose what to export"), [decrypt, keep]);
        if (choice is null)
            return;
        var destination = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = T("Export vault to ZIP"),
            SuggestedFileName = "evidence-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".zip",
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType("ZIP (*.zip)") { Patterns = ["*.zip"] }]
        });
        if (destination is null)
            return;
        OperationProgress.IsVisible = true;
        try
        {
            var backup = new VaultBackupService(_encryptionService);
            var count = await Task.Run(() => backup.Create(_vaultPath, destination.Path.LocalPath,
                string.Equals(choice, decrypt, StringComparison.Ordinal), BackupPassword));
            StatusLabel.Text = T("Saved %1").Replace("%1", count.ToString());
            Toast(T("Export complete"), NotificationType.Success);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusLabel.Text = exception.Message;
            Toast(StatusLabel.Text, NotificationType.Error);
        }
        finally
        {
            OperationProgress.IsVisible = false;
        }
    }

        private EncryptionService.SecurePassword? BackupPassword(string fullPath)
    {
        var relative = _vault.Relative(fullPath);
        if (relative.Equals(_currentPath, StringComparison.OrdinalIgnoreCase))
            return _notePassword;
        var folder = _vault.FindProtectedFolder(relative);
        return folder is not null && _unlockedFolders.TryGetValue(folder, out var password)
            ? password : null;
    }

        private IReadOnlyList<string> ProtectedSearchMatches(string query)
    {
        if (!_searchProtectedNotes || !_protectedIndex.IsUnlocked)
            return [];
        return _protectedIndex.Search(query);
    }
}
