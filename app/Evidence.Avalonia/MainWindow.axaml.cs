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

internal enum MediaAttachmentKind
{
    Any,
    Images,
    Video,
    Audio
}

public partial class MainWindow : SukiWindow
{
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowClose && _dirty)
        {
            e.Cancel = true;
            if (await PrepareToLeaveNoteAsync())
            {
                _allowClose = true;
                Close();
            }
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _lifetimeCancellation.Cancel();
        _ = _refreshWorker?.StopAsync();
        _searchTimer.Stop();
        _autoSaveTimer.Stop();
        _watcher?.Dispose();
        _watcher = null;
        _idleLock?.Dispose();
        SetNotePassword(null);
        ClearUnlockedFolderPasswords();
        
        SecureAttachmentService.ClearCache();
        _lifetimeCancellation.Dispose();
        base.OnClosed(e);
    }

    private async void OnFirstRunOpened(object? sender, EventArgs e)
    {
        Opened -= OnFirstRunOpened;
        if (!_needsInitialVaultSelection)
            return;
        _needsInitialVaultSelection = false;
        await OpenFolderAsync();
        if (_legacyMigrationPending)
            MigrateLegacyVault(_vaultPath);
    }

}
