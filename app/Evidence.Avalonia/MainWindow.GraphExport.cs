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
    private async Task ShowGraphAsync()
    {
        var paths = _titles.Keys.ToArray();
        if (paths.Length == 0)
            return;
        const double graphWidth = 900;
        const double graphHeight = 620;
        var canvas = new Canvas { Width = graphWidth, Height = graphHeight };
        Window? graph = null;
        var layout = _graphModel.GetLayout(paths, _links, (float)graphWidth, (float)graphHeight);
        var points = layout.ToDictionary(item => item.Key,
            item => new Avalonia.Point(item.Value.X, item.Value.Y), StringComparer.OrdinalIgnoreCase);
        foreach (var edge in _links)
        {
            if (!points.TryGetValue(edge.Key, out var from))
                continue;
            foreach (var target in edge.Value)
            {
                if (!points.TryGetValue(target, out var to))
                    continue;
                var line = new Avalonia.Controls.Shapes.Line
                {
                    StartPoint = from,
                    EndPoint = to,
                    Stroke = new SolidColorBrush(Color.Parse("#C8CBD0")),
                    StrokeThickness = 1.4
                };
                canvas.Children.Add(line);
            }
        }
        foreach (var (path, point) in points)
        {
            var title = _titles.GetValueOrDefault(path, path);
            var isCurrent = path.Equals(_currentPath, StringComparison.OrdinalIgnoreCase);
            var node = new Border
            {
                Width = 150,
                Padding = new Avalonia.Thickness(10, 7),
                CornerRadius = new Avalonia.CornerRadius(8),
                Background = new SolidColorBrush(Color.Parse(isCurrent ? "#E5F1FF" : "#FFFFFF")),
                BorderBrush = new SolidColorBrush(Color.Parse(isCurrent ? "#007AFF" : "#D8D8DE")),
                BorderThickness = new Avalonia.Thickness(1),
                Child = new TextBlock { Text = title, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                    Foreground = new SolidColorBrush(Color.Parse("#1D1D1F")),
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center }
            };
            Canvas.SetLeft(node, point.X - 75);
            Canvas.SetTop(node, point.Y - 18);
            node.PointerPressed += async (_, e) =>
            {
                e.Handled = true;
                graph?.Close();
                if (path != _currentPath)
                    await LoadNoteAsync(path);
            };
            canvas.Children.Add(node);
        }
        graph = new Window
        {
            Title = T("Graph"), Width = 960, Height = 700, MinWidth = 640, MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border
            {
                Margin = new Avalonia.Thickness(14), Padding = new Avalonia.Thickness(10),
                Background = new SolidColorBrush(Color.Parse("#F5F5F7")),
                Child = new ScrollViewer { Content = canvas }
            }
        };
        await graph.ShowDialog(this);
    }

        private static (string Content, Dictionary<string, ExportImageData> Images)
        PrepareEncryptedImagesForExport(string content, string noteDirectory,
            EncryptionService.SecurePassword password)
    {
        var images = new Dictionary<string, ExportImageData>(StringComparer.Ordinal);
        var pattern = @"(?<prefix>\]\(\s*<?)(?<target>[^)>]+" +
                      Regex.Escape(SecureAttachmentService.Extension) + @")(?<suffix>>?\s*\))";
        var result = Regex.Replace(content, pattern, match =>
        {
            var url = match.Groups["target"].Value.Trim();
            try
            {
                var full = Path.IsPathRooted(url)
                    ? Path.GetFullPath(url)
                    : Path.GetFullPath(Path.Combine(noteDirectory, url));
                if (!SecureAttachmentService.IsEncrypted(full) ||
                    !SecureAttachmentService.TryRead(full, password, out var name, out var bytes))
                    return match.Value;
                var token = "evmem-" + Guid.NewGuid().ToString("N");
                images[token] = new ExportImageData(name, bytes);
                return match.Groups["prefix"].Value + token + match.Groups["suffix"].Value;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or
                                               PathTooLongException or IOException)
            {
                return match.Value;
            }
        }, RegexOptions.IgnoreCase);
        return (result, images);
    }

    private async Task ExportAsync()
    {
        var selectedNotes = NotesList.SelectedItems?.OfType<NoteItem>()
            .Where(item => !item.IsAttachment).ToArray() ?? [];
        var folder = SelectedFolderPath();
        var scopes = new List<string>();
        if (_currentPath.Length > 0)
            scopes.Add(T("Current note"));
        if (selectedNotes.Length > 0)
            scopes.Add(T("Selected notes"));
        if (folder.Length > 0)
            scopes.Add(T("Current folder"));
        scopes.Add(T("Entire vault"));
        var scope = await ShowChoiceDialogAsync(T("Export notes"), T("Choose what to export"), scopes);
        if (scope is null)
            return;
        IEnumerable<string> selectedPaths = scope switch
        {
            var value when value == T("Current note") && _currentPath.Length > 0 => [_currentPath],
            var value when value == T("Selected notes") => selectedNotes.Select(item => item.RelativePath),
            var value when value == T("Current folder") && folder.Length > 0 =>
                _vault.GetItems(string.Empty, folder).Where(item => !item.IsAttachment)
                    .Select(item => item.RelativePath),
            _ => _vault.GetItems(string.Empty, string.Empty).Where(item => !item.IsAttachment)
                .Select(item => item.RelativePath)
        };
        var paths = selectedPaths.ToArray();
        if (paths.Length == 0)
        {
            StatusLabel.Text = T("No notes selected for export.");
            return;
        }

        var exportPaths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var records = new List<ExportNote>();
        OperationProgress.Value = 0;
        OperationProgress.IsVisible = true;
        StatusLabel.Text = T("Exporting notes...");
        for (var index = 0; index < exportPaths.Length; index++)
        {
            var path = exportPaths[index];
            string content;
            EncryptedNotePayload? sealedNote = null;
            EncryptionService.SecurePassword? attachmentPassword = null;
            var ownsAttachmentPassword = false;
            try
            {
                if (path == _currentPath && (!IsEncrypted(path) || _notePassword is not null))
                {
                    content = CurrentEditorText;
                    attachmentPassword = CurrentAttachmentPassword();
                }
                else
                {
                    var bytes = await File.ReadAllBytesAsync(_vault.FullPath(path));
                    if (IsEncrypted(path))
                    {
                        var protectedFolder = _vault.FindProtectedFolder(path);
                        EncryptionService.SecurePassword? password =
                            path == _currentPath ? _notePassword : null;
                        if (password is null && protectedFolder is not null)
                            _unlockedFolders.TryGetValue(protectedFolder, out password);
                        using var promptedPassword = password is null
                            ? await ShowPasswordDialogAsync(T("Export notes"), T("Password")) : null;
                        password ??= promptedPassword;
                        if (password is null)
                        {
                            OperationProgress.IsVisible = false;
                            return;
                        }
                        
                        
                        attachmentPassword = password.Clone();
                        ownsAttachmentPassword = true;
                        var exportName = Path.GetFileName(_vault.FullPath(path));
                        if (!_encryptionService.TryDecrypt(bytes, password, out var decrypted, exportName))
                        {
                            if (!_encryptionService.TryDecryptNote(bytes, password, out sealedNote, exportName) ||
                                sealedNote is null)
                            {
                                StatusLabel.Text = T("The password is incorrect or the note is damaged.");
                                OperationProgress.IsVisible = false;
                                return;
                            }
                            decrypted = Encoding.UTF8.GetBytes(sealedNote.Content);
                        }
                        bytes = decrypted;
                    }
                    content = sealedNote?.Content ?? Encoding.UTF8.GetString(bytes);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                               CryptographicException)
            {
                OperationProgress.IsVisible = false;
                StatusLabel.Text = exception is CryptographicException
                    ? T("Could not lock sensitive memory; encryption was not completed.")
                    : T("Could not export the selected notes.");
                return;
            }
            var exportTitle = sealedNote is { Title.Length: > 0 } namedTitle
                ? namedTitle.Title
                : _titles.GetValueOrDefault(path, Path.GetFileNameWithoutExtension(path));
            var exportTags = sealedNote?.Tags ?? _vault.Tags.GetValueOrDefault(path) ?? [];
            Dictionary<string, ExportImageData>? images = null;
            if (attachmentPassword is not null &&
                content.Contains(SecureAttachmentService.Extension, StringComparison.OrdinalIgnoreCase))
            {
                
                
                var prepared = PrepareEncryptedImagesForExport(content,
                    Path.GetDirectoryName(_vault.FullPath(path))!, attachmentPassword);
                content = prepared.Content;
                images = prepared.Images;
                if (ownsAttachmentPassword)
                    attachmentPassword.Dispose();
            }
            records.Add(new ExportNote(path, exportTitle, content, exportTags,
                Path.GetDirectoryName(_vault.FullPath(path)), images));
            OperationProgress.Value = (index + 1) * 25 / exportPaths.Length;
        }

        var formats = new[]
        {
            new FilePickerFileType("Markdown (*.md)") { Patterns = ["*.md"] },
            new FilePickerFileType("Plain text (*.txt)") { Patterns = ["*.txt"] },
            new FilePickerFileType("HTML (*.html)") { Patterns = ["*.html"] },
            new FilePickerFileType("PDF (*.pdf)") { Patterns = ["*.pdf"] },
            new FilePickerFileType("XML (*.xml)") { Patterns = ["*.xml"] },
            new FilePickerFileType("CSV (*.csv)") { Patterns = ["*.csv"] },
            new FilePickerFileType("Word (*.docx)") { Patterns = ["*.docx"] },
            new FilePickerFileType("Word 97 (*.doc)") { Patterns = ["*.doc"] },
            new FilePickerFileType("Rich text (*.rtf)") { Patterns = ["*.rtf"] },
            new FilePickerFileType("EPUB (*.epub)") { Patterns = ["*.epub"] },
            new FilePickerFileType("FictionBook (*.fb2)") { Patterns = ["*.fb2"] }
        };
        var destination = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = T("Export notes"),
            SuggestedFileName = records.Count == 1 ? records[0].Title + ".md" : "notes.md",
            DefaultExtension = "md",
            FileTypeChoices = formats
        });
        if (destination is null)
        {
            OperationProgress.IsVisible = false;
            return;
        }
        var output = destination.Path.LocalPath;
        var extension = Path.GetExtension(output).TrimStart('.').ToLowerInvariant();
        if (extension.Length == 0)
        {
            extension = "md";
            output += ".md";
        }
        var exportProgress = new Progress<int>(value =>
            OperationProgress.Value = 25 + value * 75 / 100);
        try
        {
            await _exportService.ExportAsync(records, output, exportProgress, _lifetimeCancellation.Token);
            StatusLabel.Text = T("Export complete");
            Toast(T("Export complete"), NotificationType.Success);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or
                          UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StatusLabel.Text = T("Could not export the selected notes.");
        }
        finally
        {
            OperationProgress.IsVisible = false;
        }
    }

}
