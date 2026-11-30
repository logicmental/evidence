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
    private void MigrateLegacyVault(string destination)
    {
        _legacyMigrationPending = false;
        if (!TryMigrateVault(_legacyVaultPath, destination))
            StatusLabel.Text = T("Could not copy notes from the previous default folder.");
    }

    private Task OpenTrashAsync()
    {
        var root = Path.Combine(_vaultPath, ".evidence", "trash");
        Directory.CreateDirectory(root);
        var entries = ReadTrashEntries(root);
        var list = new ListBox { ItemsSource = entries, MinHeight = 180 };
        list.ItemTemplate = new FuncDataTemplate<TrashEntry>((entry, _) =>
        {
            
            
            var storedName = entry?.Manifest.StoredName ?? string.Empty;
            return new StackPanel
            {
                Spacing = 2,
                Margin = new Thickness(4, 6),
                Children =
                {
                    new TextBlock
                    {
                        Text = Path.GetFileNameWithoutExtension(storedName),
                        FontSize = 13,
                        FontWeight = FontWeight.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    },
                    new TextBlock
                    {
                        Text = entry?.Manifest.OriginalPath ?? string.Empty,
                        FontSize = 10,
                        Classes = { "tertiary" },
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                }
            };
        });
        var empty = new TextBlock { Text = T("No notes in trash"), IsVisible = entries.Count == 0,
            Classes = { "tertiary" } };
        var restore = new Button { Content = T("Restore"), IsEnabled = false };
        var delete = new Button { Content = T("Delete permanently"), IsEnabled = false };
        delete.Classes.Add("danger");
        
        
        
        var mainPanel = new StackPanel
        {
            Spacing = 12, Width = 440,
            Children =
            {
                list, empty,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                    Children = { restore, delete } }
            }
        };
        var question = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 400 };
        var confirmYes = new Button { Content = T("Continue"), Classes = { "danger" } };
        var confirmNo = new Button { Content = T("Cancel"), Classes = { "Flat" } };
        var confirmPanel = new StackPanel
        {
            IsVisible = false, Spacing = 12, Width = 440,
            Children =
            {
                question,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                    Children = { confirmYes, confirmNo } }
            }
        };
        var content = new Grid { Children = { mainPanel, confirmPanel } };
        list.SelectionChanged += (_, _) =>
        {
            var selected = list.SelectedItem is TrashEntry;
            restore.IsEnabled = selected;
            delete.IsEnabled = selected;
        };

        TrashEntry? pendingEntry = null;
        Func<TrashEntry, Task>? pendingAction = null;
        void ShowConfirmation(string message, TrashEntry entry, Func<TrashEntry, Task> action)
        {
            pendingEntry = entry;
            pendingAction = action;
            question.Text = message;
            mainPanel.IsVisible = false;
            confirmPanel.IsVisible = true;
        }

        void HideConfirmation()
        {
            pendingEntry = null;
            pendingAction = null;
            confirmPanel.IsVisible = false;
            mainPanel.IsVisible = true;
        }

        async Task RestoreEntryAsync(TrashEntry entry)
        {
            var destination = ResolveTrashDestination(entry.Manifest.OriginalPath);
            if (destination is null)
                return;
            try
            {
                if (File.Exists(destination))
                {
                    StatusLabel.Text = T("A note already exists at that location.");
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Move(Path.Combine(entry.Directory, entry.Manifest.StoredName), destination);
                _vault.InvalidateFileCache();
                _vault.RestoreTags(entry.Manifest.OriginalPath, entry.Manifest.Tags ?? []);
                Directory.Delete(entry.Directory, true);
                entries.Remove(entry);
                empty.IsVisible = entries.Count == 0;
                HideConfirmation();
                restore.IsEnabled = list.SelectedItem is TrashEntry;
                delete.IsEnabled = list.SelectedItem is TrashEntry;
                _dialogManager.DismissDialog();
                RefreshTagsFilter();
                RefreshNotes();
                Toast(T("Restore"), NotificationType.Success);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusLabel.Text = T("Could not restore the note.");
            }
        }

        async Task DeleteEntryAsync(TrashEntry entry)
        {
            try
            {
                Directory.Delete(entry.Directory, true);
                _history.Clear(entry.Manifest.OriginalPath);
                _writeGuard.Forget(_vault.FullPath(entry.Manifest.OriginalPath));
                entries.Remove(entry);
                empty.IsVisible = entries.Count == 0;
                HideConfirmation();
                restore.IsEnabled = list.SelectedItem is TrashEntry;
                delete.IsEnabled = list.SelectedItem is TrashEntry;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusLabel.Text = T("Could not delete the note permanently.");
            }
        }

        restore.Click += (_, _) =>
        {
            if (list.SelectedItem is TrashEntry entry)
                ShowConfirmation(T("Restore this note?"), entry, RestoreEntryAsync);
        };
        list.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual source &&
                source.FindAncestorOfType<ListBoxItem>(true) is not null &&
                list.SelectedItem is TrashEntry entry)
            {
                ShowConfirmation(T("Restore this note?"), entry, RestoreEntryAsync);
                e.Handled = true;
            }
        };
        delete.Click += (_, _) =>
        {
            if (list.SelectedItem is TrashEntry entry)
                ShowConfirmation(T("Delete this note permanently?"), entry, DeleteEntryAsync);
        };
        confirmYes.Click += async (_, _) =>
        {
            if (pendingEntry is not { } entry || pendingAction is not { } action)
                return;
            confirmYes.IsEnabled = false;
            try
            {
                await action(entry);
            }
            finally
            {
                confirmYes.IsEnabled = true;
            }
        };
        confirmNo.Click += (_, _) => HideConfirmation();
        _dialogManager.CreateDialog()
            .WithTitle(T("Trash"))
            .WithContent(content)
            .WithActionButton(T("Close"), _ => { }, true, ["Flat"])
            .TryShow();
        return Task.CompletedTask;
    }

    private string? ResolveTrashDestination(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        if (Path.IsPathRooted(relativePath) || normalized.Split('/').Any(part => part is ".." or ".evidence" or "attachments"))
            return null;
        var destination = Path.GetFullPath(Path.Combine(_vaultPath, relativePath));
        var root = Path.GetFullPath(_vaultPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return destination.StartsWith(root, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? destination : null;
    }

    private static ObservableCollection<TrashEntry> ReadTrashEntries(string trashRoot)
    {
        var entries = new ObservableCollection<TrashEntry>();
        foreach (var directory in Directory.EnumerateDirectories(trashRoot).OrderByDescending(path => path))
        {
            var manifestPath = Path.Combine(directory, "manifest.json");
            if (!File.Exists(manifestPath))
                continue;
            try
            {
                var manifest = JsonSerializer.Deserialize<TrashManifest>(File.ReadAllText(manifestPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (manifest is not null && Path.GetFileName(manifest.StoredName) == manifest.StoredName &&
                    File.Exists(Path.Combine(directory, manifest.StoredName)))
                    entries.Add(new TrashEntry(directory, manifest));
            }
            catch (JsonException)
            {
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        return entries;
    }

    private async Task<UnsavedChoice> ShowUnsavedDialogAsync()
    {
        var completion = new TaskCompletionSource<UnsavedChoice>();
        var content = new TextBlock
        {
            Text = T("Save changes?"),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 380
        };
        _dialogManager.CreateDialog()
            .WithTitle(T("Unsaved changes"))
            .WithContent(content)
            .WithActionButton(T("Cancel"), _ => completion.TrySetResult(UnsavedChoice.Cancel), true, ["Flat"])
            .WithActionButton(T("Discard"), _ => completion.TrySetResult(UnsavedChoice.Discard), true, ["Flat"])
            .WithActionButton(T("Save"), _ => completion.TrySetResult(UnsavedChoice.Save), true, ["Accent"])
            .OnDismissed(_ => completion.TrySetResult(UnsavedChoice.Cancel))
            .TryShow();
        return await completion.Task;
    }

        private async Task<(int Rows, int Columns)?> ShowTableDialogAsync()
    {
        var completion = new TaskCompletionSource<(int, int)?>();
        var rows = new NumericUpDown { Minimum = 1, Maximum = 30, Value = 2, Increment = 1 };
        var columns = new NumericUpDown { Minimum = 1, Maximum = 12, Value = 2, Increment = 1 };
        var content = new StackPanel
        {
            Spacing = 12, Width = 320,
            Children =
            {
                new TextBlock { Text = T("Rows"), Classes = { "secondary" } }, rows,
                new TextBlock { Text = T("Columns"), Classes = { "secondary" } }, columns
            }
        };
        void Confirm()
        {
            completion.TrySetResult(((int)rows.Value, (int)columns.Value));
        }
        _dialogManager.CreateDialog()
            .WithTitle(T("Insert table"))
            .WithContent(content)
            .WithActionButton(T("Cancel"), _ => completion.TrySetResult(null), true, ["Flat"])
            .WithActionButton(T("Insert"), _ => Confirm(), true, ["Accent"])
            .OnDismissed(_ => completion.TrySetResult(null))
            .TryShow();
        return await completion.Task;
    }

    private async Task InsertTableAsync()
    {
        if (_readOnly || _currentPath.Length == 0)
            return;
        var size = await ShowTableDialogAsync();
        if (size is not { } dimensions)
            return;
        var blocks = MarkdownBlockParser.Parse(CurrentEditorText);
        var table = new MarkdownBlockModel
        {
            Kind = MarkdownBlockKind.Table,
            HasHeader = true,
            Alignments = Enumerable.Repeat(TableCellAlignment.None, dimensions.Columns).ToList(),
            Cells = Enumerable.Range(0, dimensions.Rows)
                .Select(_ => Enumerable.Repeat(string.Empty, dimensions.Columns).ToList())
                .ToList()
        };
        var index = Math.Clamp(_markdownEditor.ActiveBlockIndex + 1, 0, blocks.Count);
        blocks.Insert(index, table);
        ApplyExternalMarkdown(MarkdownBlockParser.Write(blocks));
        if (_markdownEditor.BlockCount > 0)
            _markdownEditor.FocusBlock(Math.Clamp(index, 0, _markdownEditor.BlockCount - 1));
    }

    private async Task<string?> ShowTextDialogAsync(string title, string prompt, string initialValue)
    {
        var completion = new TaskCompletionSource<string?>();
        var input = new TextBox { Name = "TextDialogInput", Text = initialValue };
        
        
        var focusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        var focusAttempts = 0;
        focusTimer.Tick += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
            if (input.IsFocused)
            {
                focusTimer.Stop();
            }
            else if (++focusAttempts >= 50)
            {
                focusTimer.Stop();
            }
        };
        input.GotFocus += (_, _) => focusTimer.Stop();
        input.AttachedToVisualTree += (_, _) => focusTimer.Start();
        var content = new StackPanel
        {
            Spacing = 12, Width = 400,
            Children =
            {
                new TextBlock { Text = prompt, Classes = { "secondary" } },
                input
            }
        };
        _dialogManager.CreateDialog()
            .WithTitle(title)
            .WithContent(content)
            .WithActionButton(T("Cancel"), _ =>
            {
                focusTimer.Stop();
                completion.TrySetResult(null);
            }, true, ["Flat"])
            .WithActionButton(T("Save"), _ =>
            {
                focusTimer.Stop();
                completion.TrySetResult(input.Text?.Trim());
            }, true, ["Accent"])
            .OnDismissed(_ =>
            {
                focusTimer.Stop();
                completion.TrySetResult(null);
            })
            .TryShow();
        return await completion.Task;
    }

    private async Task<bool> ShowConfirmationAsync(string title, string message)
    {
        var completion = new TaskCompletionSource<bool>();
        var content = new TextBlock
        {
            Text = message,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 400
        };
        _dialogManager.CreateDialog()
            .WithTitle(title)
            .WithContent(content)
            .WithActionButton(T("Cancel"), _ => completion.TrySetResult(false), true, ["Flat"])
            .WithActionButton(T("Continue"), _ => completion.TrySetResult(true), true, ["Accent"])
            .OnDismissed(_ => completion.TrySetResult(false))
            .TryShow();
        return await completion.Task;
    }

    private async Task SaveCurrentTagsAsync()
    {
        if (_currentPath.Length == 0 || IsEncrypted(_currentPath) && _notePassword is null)
            return;
        try
        {
            var path = _currentPath;
            var previousTags = _vault.Tags.GetValueOrDefault(path)?.ToArray() ?? [];
            _vault.SetTags(path, (TagsInput.Text ?? string.Empty).Split(','));
            var currentTags = _vault.Tags.GetValueOrDefault(path) ?? [];
            var tagsChanged = !previousTags.SequenceEqual(currentTags, StringComparer.OrdinalIgnoreCase);
            RefreshTagsFilter();
            RefreshNotes();
            if (tagsChanged)
                await AnimateNoteTagsAsync(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusLabel.Text = T("Could not save the note.");
        }
    }

    private async Task AnimateNoteRowAsync(string relativePath, bool fadeOut = false)
    {
        var container = FindNoteContainer(relativePath);
        if (container is null)
            return;

        if (fadeOut)
        {
            container.Opacity = 0;
            await Task.Delay(230);
            return;
        }

        container.Opacity = 0;
        await Task.Delay(16);
        container.Opacity = 1;
    }

    private async Task AnimateNoteTagsAsync(string relativePath)
    {
        var container = FindNoteContainer(relativePath);
        var tags = container?.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(textBlock => textBlock.Classes.Contains("note-tags"));
        if (tags is null)
            return;

        tags.Opacity = 0;
        await Task.Delay(16);
        tags.Opacity = 1;
    }

    private ListBoxItem? FindNoteContainer(string relativePath)
    {
        NotesList.UpdateLayout();
        return NotesList.GetVisualDescendants().OfType<ListBoxItem>()
            .FirstOrDefault(container => container.DataContext is NoteItem note &&
                note.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
    }

}
