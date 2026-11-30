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
    private sealed record LinkChoice(string Title, string RelativePath);

    private static bool IsPreviewableImage(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg";

    private static string? ReadBootstrapLanguage()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "initial-language.ini");
        if (!File.Exists(path))
            return null;
        foreach (var line in File.ReadLines(path))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0 || !line[..separator].Trim().Equals("language", StringComparison.OrdinalIgnoreCase))
                continue;
            var language = line[(separator + 1)..].Trim().Trim('"');
            if (language is "ru" or "en")
                return language;
        }
        return null;
    }

    private static UserSettings LoadSettings()
    {
        try
        {
            var path = SettingsPath();
            if (File.Exists(path))
                return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path)) ?? new UserSettings();
        }
        catch (IOException)
        {
        }
        catch (JsonException)
        {
        }
        return new UserSettings();
    }

    private static string DetectLanguage() =>
        System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? "ru" : "en";

    private static bool PathsEqual(string first, string second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
            return false;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar)
            .Equals(Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar), comparison);
    }

    private static bool IsApplicationAdjacentVault(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            if (!Path.GetFileName(fullPath).Equals("Notes", StringComparison.OrdinalIgnoreCase))
                return false;

            var applicationDirectory = Path.GetDirectoryName(fullPath);
            return applicationDirectory is not null &&
                   (File.Exists(Path.Combine(applicationDirectory, "evidence.exe")) ||
                    File.Exists(Path.Combine(applicationDirectory, "evidence")) ||
                    File.Exists(Path.Combine(applicationDirectory, "evidence.dll")));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool TryMigrateVault(string source, string destination)
    {
        if (!Directory.Exists(source) || PathsEqual(source, destination))
            return true;
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(destination, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target))
                    File.Copy(file, target);
            }
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string SettingsPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "evidence", "settings.json");

    private static string VaultPathMetadataPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "evidence", "vault-path.txt");

    private void SaveSettings()
    {
        try
        {
            var path = SettingsPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new UserSettings(_language, _vaultPath,
                    _customVaultPath, _autoSaveSeconds, "Blue", _noteTheme, _appearance,
                    _idleLockMinutes, _lockOnMinimize, _lockOnSessionSwitch,
                    _clearClipboardOnLock, _editorFontSize, _searchProtectedNotes, _restoreTabs)),
                new UTF8Encoding(false));
            File.WriteAllText(VaultPathMetadataPath(), _vaultPath, new UTF8Encoding(false));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusLabel.Text = T("Could not save settings.");
        }
    }

    private static void TryRemoveBootstrapFile()
    {
        try
        {
            File.Delete(Path.Combine(AppContext.BaseDirectory, "initial-language.ini"));
        }
        catch (IOException)
        {
        }
    }

    private enum UnsavedChoice
    {
        Cancel,
        Save,
        Discard
    }

    private sealed record UserSettings(string Language = "", string VaultPath = "",
        bool? IsCustomVault = null, int AutoSaveSeconds = 30, string Accent = "Blue",
        string NoteTheme = "Basic", string Appearance = "Default",
        int IdleLockMinutes = 0, bool LockOnMinimize = false, bool? LockOnSessionSwitch = true,
        bool? ClearClipboardOnLock = true, int EditorFontSize = 15,
        bool SearchProtectedNotes = false, bool? RestoreTabs = true);
    private sealed record TrashManifest(string OriginalPath, string StoredName, List<string>? Tags = null);
    private sealed record TrashEntry(string Directory, TrashManifest Manifest)
    {
        public override string ToString() => Manifest.OriginalPath.Replace(Path.DirectorySeparatorChar, '/');
    }
}
