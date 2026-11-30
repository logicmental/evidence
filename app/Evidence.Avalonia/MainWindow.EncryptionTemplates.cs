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
    private void OpenExternalLink(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or
                                           System.ComponentModel.Win32Exception)
        {
            StatusLabel.Text = T("Could not open the link.");
        }
    }

    private async Task<EncryptionService.SecurePassword?> ShowPasswordDialogAsync(
        string title, string prompt)
    {
        var completion = new TaskCompletionSource<EncryptionService.SecurePassword?>();
        var input = new TextBox { PasswordChar = '\u2022' };
        var content = new StackPanel
        {
            Spacing = 12, Width = 380,
            Children =
            {
                new TextBlock
                {
                    Text = prompt, Classes = { "secondary" },
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                },
                input
            }
        };
        _dialogManager.CreateDialog()
            .WithTitle(title)
            .WithContent(content)
            .WithActionButton(T("Cancel"), _ => completion.TrySetResult(null), true, ["Flat"])
            .WithActionButton(T("Continue"), _ =>
            {
                try
                {
                    completion.TrySetResult(new EncryptionService.SecurePassword(input.Text ?? string.Empty));
                }
                catch (CryptographicException)
                {
                    StatusLabel.Text = T("Could not lock sensitive memory; encryption was not completed.");
                    completion.TrySetResult(null);
                }
            }, true, ["Accent"])
            .OnDismissed(_ => completion.TrySetResult(null))
            .TryShow();
        var value = await completion.Task;
        input.Text = string.Empty;
        return value;
    }

    private async Task EncryptOrUnlockAsync()
    {
        if (_currentPath.Length == 0)
            return;
        if (IsEncrypted(_currentPath))
        {
            if (_notePassword is null)
            {
                await LoadNoteAsync(_currentPath);
                return;
            }
            if (_dirty && !await SaveNoteAsync())
                return;
            SetNotePassword(null);
            _links.Remove(_currentPath);
            _loadingNote = true;
            SetEditorText(string.Empty, _vaultPath);
            TagsInput.Text = string.Empty;
            _loadingNote = false;
            _dirty = false;
            DirtyIndicator.IsVisible = false;
            EditorHost.IsEnabled = false;
            TagsInput.IsEnabled = false;
            SaveButton.IsEnabled = false;
            UpdateEncryptionAction();
            return;
        }
        if (_dirty && !await SaveNoteAsync())
            return;
        using var password = await ShowPasswordDialogAsync(T("Encrypt note"), T("Password"));
        if (password is null || password.IsEmpty)
        {
            if (password is not null)
                StatusLabel.Text = T("The password cannot be empty.");
            return;
        }
        var oldPath = _currentPath;
        var oldFile = _vault.FullPath(oldPath);
        var title = Path.GetFileNameWithoutExtension(oldPath);
        var tags = _vault.Tags.GetValueOrDefault(oldPath) ?? [];
        
        
        var opaqueName = "enc-" + Guid.NewGuid().ToString("N")[..12];
        var newPath = Path.Combine(Path.GetDirectoryName(oldPath) ?? string.Empty,
            opaqueName + ".evnote");
        var newFile = _vault.FullPath(newPath);
        if (File.Exists(newFile))
        {
            StatusLabel.Text = T("A note with that name already exists.");
            return;
        }
        try
        {
            var envelope = _encryptionService.EncryptNote(
                EncryptedNotePayload.Create(title, CurrentEditorText, tags), password,
                Path.GetFileName(newPath));
            await VaultFileService.WriteAtomicAsync(newFile, envelope);
            File.Delete(oldFile);
            
            _vault.RemoveTags(oldPath);
            _encryptedTitles[newPath] = title;
            _encryptedTags[newPath] = NormalizeTags(string.Join(",", tags));
            _vault.InvalidateFileCache();
            _currentPath = newPath;
            SetNotePassword(password.Clone());
            RefreshNotes();
            await LoadNoteAsync(newPath);
        }
        catch (Exception exception) when (exception is IOException or CryptographicException)
        {
            StatusLabel.Text = T("Could not encrypt the note.");
        }
    }

    private async Task RemoveNotePasswordAsync()
    {
        if (!IsEncrypted(_currentPath) || _notePassword is null ||
            _vault.FindProtectedFolder(_currentPath) is not null)
            return;
        if (_dirty && !await SaveNoteAsync())
            return;

        using var confirmedPassword = await ShowPasswordDialogAsync(T("Remove password"), T("Password"));
        if (confirmedPassword is null)
            return;
        if (!_notePassword.Matches(confirmedPassword))
        {
            StatusLabel.Text = T("The password is incorrect.");
            return;
        }

        var oldPath = _currentPath;
        var oldFile = _vault.FullPath(oldPath);
        var envelope = await File.ReadAllBytesAsync(oldFile);
        string title;
        IReadOnlyList<string> tags;
        byte[] contents;
        var oldName = Path.GetFileName(oldFile);
        if (_encryptionService.TryDecryptNote(envelope, _notePassword, out var sealedNote, oldName) &&
            sealedNote is not null)
        {
            title = sealedNote.Title;
            tags = sealedNote.Tags;
            contents = Encoding.UTF8.GetBytes(sealedNote.Content);
        }
        else if (_encryptionService.TryDecrypt(envelope, _notePassword, out var plain, oldName))
        {
            title = Path.GetFileNameWithoutExtension(oldPath);
            tags = _vault.Tags.GetValueOrDefault(oldPath) ?? [];
            contents = plain;
        }
        else
        {
            StatusLabel.Text = T("The password is incorrect or the note is damaged.");
            return;
        }
        var safeTitle = SanitizeNoteTitle(title);
        var newPath = Path.Combine(Path.GetDirectoryName(oldPath) ?? string.Empty, safeTitle + ".md");
        var newFile = _vault.FullPath(newPath);
        if (File.Exists(newFile))
        {
            StatusLabel.Text = T("A note with that name already exists.");
            return;
        }

        try
        {
            await VaultFileService.WriteAtomicAsync(newFile, contents);
            try
            {
                File.Delete(oldFile);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                File.Delete(newFile);
                throw;
            }
            _vault.MoveTags(oldPath, newPath);
            if (tags.Count > 0)
                _vault.SetTags(newPath, tags);
            _encryptedTitles.Remove(oldPath);
            _encryptedTags.Remove(oldPath);
            _vault.InvalidateFileCache();
            _currentPath = newPath;
            SetNotePassword(null);
            RefreshNotes();
            await LoadNoteAsync(newPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           CryptographicException or ArgumentException or
                                           System.Security.SecurityException)
        {
            StatusLabel.Text = T("Could not remove the note password.");
        }
    }

    private async Task InsertNoteLinkAsync()
    {
        if (_currentPath.Length == 0 || IsEncrypted(_currentPath) && _notePassword is null)
            return;
        var choices = _titles.Where(item => item.Key != _currentPath)
            .Select(item => new LinkChoice(item.Value, item.Key)).ToArray();
        if (choices.Length == 0)
            return;
        var selected = await ShowChoiceDialogAsync(T("Link note"), T("Choose a note to link"),
            choices.Select(item => item.Title + "  ·  " + item.RelativePath).ToArray());
        if (selected is null)
            return;
        var target = choices.First(item =>
            (item.Title + "  ·  " + item.RelativePath) == selected).RelativePath;
        InsertAtCaret($"[[{target}]]");
        UpdateCurrentLinks();
    }

    private void InsertAtCaret(string text)
    {
        if (_readOnly)
            return;
        _markdownEditor.InsertText(text);
        FocusNoteEditor();
    }

    private async Task<string?> ShowChoiceDialogAsync(string title, string prompt, IReadOnlyList<string> choices)
    {
        if (choices.Count == 0)
            return null;
        var completion = new TaskCompletionSource<string?>();
        var selection = new ComboBox { ItemsSource = choices, SelectedIndex = 0 };
        var content = new StackPanel
        {
            Spacing = 12, Width = 400,
            Children =
            {
                new TextBlock
                {
                    Text = prompt, Classes = { "secondary" },
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                },
                selection
            }
        };
        _dialogManager.CreateDialog()
            .WithTitle(title)
            .WithContent(content)
            .WithActionButton(T("Cancel"), _ => completion.TrySetResult(null), true, ["Flat"])
            .WithActionButton(T("Continue"), _ => completion.TrySetResult(selection.SelectedItem?.ToString()),
                true, ["Accent"])
            .OnDismissed(_ => completion.TrySetResult(null))
            .TryShow();
        return await completion.Task;
    }

    private Task ManageTemplatesAsync()
    {
        var templates = _vault.GetTemplateNames().ToList();
        var selector = new ComboBox
        {
            ItemsSource = templates, SelectedIndex = templates.Count > 0 ? 0 : -1,
            
            IsEnabled = templates.Count > 0
        };
        var name = new TextBox();
        var body = new TextBox { AcceptsReturn = true, AcceptsTab = true, MinHeight = 220,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Top,
            Padding = new Avalonia.Thickness(12, 9) };
        var save = new Button { Content = T("Save"), Classes = { "primary" } };
        var delete = new Button { Content = T("Delete permanently"), IsEnabled = templates.Count > 0,
            Classes = { "danger" } };
        var fresh = new Button { Content = T("New note") };
        var form = new StackPanel
        {
            Spacing = 10, Width = 520,
            Children =
            {
                new TextBlock { Text = T("Existing template"), Classes = { "secondary" } }, selector,
                new TextBlock { Text = T("Name"), Classes = { "secondary" } }, name,
                new TextBlock { Text = T("Markdown"), Classes = { "secondary" } }, body,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Children = { fresh, delete, save } }
            }
        };
        
        
        var question = new TextBlock { Text = T("Delete template?"),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var confirmDelete = new Button { Content = T("Delete permanently"), Classes = { "danger" } };
        var cancelDelete = new Button { Content = T("Cancel"), Classes = { "Flat" } };
        var confirmation = new StackPanel
        {
            IsVisible = false, Spacing = 12, Width = 520,
            Children =
            {
                question,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Children = { cancelDelete, confirmDelete } }
            }
        };
        var content = new Grid { Children = { form, confirmation } };
        string? pendingTemplate = null;
        void HideConfirmation()
        {
            pendingTemplate = null;
            confirmation.IsVisible = false;
            form.IsVisible = true;
        }
        if (templates.Count > 0)
        {
            name.Text = templates[0];
            body.Text = _vault.ReadTemplate(templates[0]);
        }
        selector.SelectionChanged += (_, _) =>
        {
            var selected = selector.SelectedItem?.ToString() ?? string.Empty;
            name.Text = selected;
            body.Text = selected.Length == 0 ? string.Empty : _vault.ReadTemplate(selected);
        };
        fresh.Click += (_, _) => { selector.SelectedItem = null; name.Text = string.Empty; body.Text = string.Empty; };
        save.Click += (_, _) =>
        {
            var oldName = selector.SelectedItem?.ToString();
            if (!_vault.SaveTemplate(name.Text ?? string.Empty, body.Text ?? string.Empty, oldName))
            {
                StatusLabel.Text = T("Enter a valid template name.");
                Toast(T("Enter a valid template name."), NotificationType.Warning);
                return;
            }
            var savedName = name.Text!.Trim();
            if (!templates.Contains(savedName, StringComparer.OrdinalIgnoreCase))
                templates.Add(savedName);
            templates.Sort(StringComparer.CurrentCultureIgnoreCase);
            selector.ItemsSource = templates.ToList();
            selector.SelectedItem = savedName;
            selector.IsEnabled = true;
            delete.IsEnabled = true;
            _dialogManager.DismissDialog();
        };
        delete.Click += (_, _) =>
        {
            if (selector.SelectedItem is not string selected)
                return;
            pendingTemplate = selected;
            form.IsVisible = false;
            confirmation.IsVisible = true;
        };
        confirmDelete.Click += (_, _) =>
        {
            if (pendingTemplate is not { } selected)
                return;
            _vault.DeleteTemplate(selected);
            templates.Remove(selected);
            selector.ItemsSource = templates.ToList();
            selector.SelectedIndex = templates.Count > 0 ? 0 : -1;
            selector.IsEnabled = templates.Count > 0;
            delete.IsEnabled = templates.Count > 0;
            HideConfirmation();
        };
        cancelDelete.Click += (_, _) => HideConfirmation();
        _dialogManager.CreateDialog()
            .WithTitle(T("Templates"))
            .WithContent(content)
            .WithActionButton(T("Close"), _ => { }, true, ["Flat"])
            .TryShow();
        return Task.CompletedTask;
    }

}
