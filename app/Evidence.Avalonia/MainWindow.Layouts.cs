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
    private void SetNoteAlignment(string alignment)
    {
        ApplyNoteAlignment(alignment);
        if (_currentPath.Length == 0)
            return;
        _noteLayouts[_currentPath] = _noteAlignment;
        SaveNoteLayouts();
    }

    private void ApplyNoteAlignment(string alignment)
    {
        _noteAlignment = alignment is "center" or "right" ? alignment : "left";
        EditorHost.Classes.Remove("align-center");
        EditorHost.Classes.Remove("align-right");
        if (_noteAlignment == "center")
            EditorHost.Classes.Add("align-center");
        else if (_noteAlignment == "right")
            EditorHost.Classes.Add("align-right");
        SetAlignmentButtonState(AlignLeftButton, _noteAlignment == "left");
        SetAlignmentButtonState(AlignCenterButton, _noteAlignment == "center");
        SetAlignmentButtonState(AlignRightButton, _noteAlignment == "right");
    }

    private static void SetAlignmentButtonState(Button button, bool active)
    {
        if (active && !button.Classes.Contains("active"))
            button.Classes.Add("active");
        else if (!active && button.Classes.Contains("active"))
            button.Classes.Remove("active");
    }

    private string NoteLayoutsPath => Path.Combine(_vaultPath, ".evidence", "note-layouts.json");

    private void LoadNoteLayouts()
    {
        _noteLayouts.Clear();
        try
        {
            if (!File.Exists(NoteLayoutsPath))
                return;
            var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(NoteLayoutsPath));
            if (stored is null)
                return;
            foreach (var pair in stored)
                _noteLayouts[pair.Key] = pair.Value;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
        }
    }

    private void SaveNoteLayouts()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(NoteLayoutsPath)!);
            VaultFileService.WriteAtomic(NoteLayoutsPath,
                JsonSerializer.SerializeToUtf8Bytes(_noteLayouts));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string MediaSizesPath => Path.Combine(_vaultPath, ".evidence", "media-sizes.json");

    private sealed record MediaSizeEntry(double Width, double Height);

    private void LoadMediaSizes()
    {
        _mediaSizes.Clear();
        try
        {
            if (!File.Exists(MediaSizesPath))
                return;
            var stored = JsonSerializer.Deserialize<Dictionary<string, MediaSizeEntry>>(
                File.ReadAllText(MediaSizesPath));
            if (stored is null)
                return;
            foreach (var pair in stored)
                _mediaSizes[pair.Key] = pair.Value;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
        }
    }

    private void SaveMediaSizes()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MediaSizesPath)!);
            VaultFileService.WriteAtomic(MediaSizesPath,
                JsonSerializer.SerializeToUtf8Bytes(_mediaSizes));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

        private string? MediaSizeKey(string fullPath)
    {
        if (_currentPath.Length == 0)
            return null;
        var noteDirectory = Path.GetDirectoryName(_vault.FullPath(_currentPath));
        if (noteDirectory is null)
            return null;
        var relative = Path.GetRelativePath(noteDirectory, fullPath).Replace('\\', '/');
        return _currentPath.Replace('\\', '/') + "|" + relative;
    }

    private MediaEmbedSize? GetMediaSize(string fullPath)
    {
        var key = MediaSizeKey(fullPath);
        if (key is null || !_mediaSizes.TryGetValue(key, out var size))
            return null;
        return new MediaEmbedSize(size.Width, size.Height);
    }

    private void SaveMediaSize(string fullPath, MediaEmbedSize size)
    {
        if (_readOnly)
            return;
        var key = MediaSizeKey(fullPath);
        if (key is null || size.Width <= 0 || size.Height <= 0)
            return;
        _mediaSizes[key] = new MediaSizeEntry(size.Width, size.Height);
        SaveMediaSizes();
    }

    }
