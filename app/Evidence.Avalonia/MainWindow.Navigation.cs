using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using SukiUI.Dialogs;

namespace Evidence;

public partial class MainWindow
{
    private readonly List<string> _openTabs = [];
    private readonly List<string> _backStack = [];
    private readonly List<string> _forwardStack = [];
    private readonly List<string> _recentPaths = [];
    private bool _navigating;
    private bool _navigationRestored;

    private string NavigationPath() =>
        Path.Combine(_vaultPath, ".evidence", "navigation.json");

        private void RestoreNavigation()
    {
        if (_navigationRestored)
            return;
        _navigationRestored = true;
        try
        {
            var path = NavigationPath();
            if (File.Exists(path))
            {
                var data = JsonSerializer.Deserialize<NavigationData>(File.ReadAllText(path));
                if (data is not null)
                {
                    if (_restoreTabs)
                        _openTabs.AddRange(data.Tabs.Where(tab => File.Exists(_vault.FullPath(tab))));
                    _recentPaths.AddRange(data.Recent.Where(item => File.Exists(_vault.FullPath(item))));
                    var active = data.Active;
                    if (_restoreTabs && active is not null && File.Exists(_vault.FullPath(active)))
                    {
                        Dispatcher.UIThread.Post(() => _ = LoadNoteAsync(active));
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        RebuildTabStrip();
        UpdateNavigationButtons();
    }

        private void RememberOpenedNote(string relativePath)
    {
        if (_navigating)
            return;
        if (_backStack.LastOrDefault() is not { } last ||
            !last.Equals(relativePath, StringComparison.OrdinalIgnoreCase))
        {
            _backStack.Add(relativePath);
            if (_backStack.Count > 100)
                _backStack.RemoveAt(0);
        }
        _forwardStack.Clear();
        if (!_openTabs.Any(tab => tab.Equals(relativePath, StringComparison.OrdinalIgnoreCase)))
            _openTabs.Add(relativePath);
        _recentPaths.RemoveAll(item => item.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
        _recentPaths.Insert(0, relativePath);
        if (_recentPaths.Count > 20)
            _recentPaths.RemoveRange(20, _recentPaths.Count - 20);
        RebuildTabStrip();
        UpdateNavigationButtons();
        SaveNavigation();
    }

        private void RenameNavigationPath(string oldPath, string newPath)
    {
        void Replace(List<string> paths)
        {
            for (var i = 0; i < paths.Count; i++)
                if (paths[i].Equals(oldPath, StringComparison.OrdinalIgnoreCase))
                    paths[i] = newPath;
        }

        Replace(_backStack);
        Replace(_forwardStack);
        Replace(_openTabs);
        Replace(_recentPaths);

        RebuildTabStrip();
        UpdateNavigationButtons();
        SaveNavigation();
    }

    private async Task GoBackAsync()
    {
        if (_backStack.Count <= 1)
            return;
        var current = _backStack[^1];
        _backStack.RemoveAt(_backStack.Count - 1);
        _forwardStack.Add(current);
        var target = _backStack[^1];
        _navigating = true;
        try
        {
            await LoadNoteAsync(target);
        }
        finally
        {
            _navigating = false;
            UpdateNavigationButtons();
        }
    }

    private async Task GoForwardAsync()
    {
        if (_forwardStack.Count == 0)
            return;
        var target = _forwardStack[^1];
        _forwardStack.RemoveAt(_forwardStack.Count - 1);
        _backStack.Add(target);
        _navigating = true;
        try
        {
            await LoadNoteAsync(target);
        }
        finally
        {
            _navigating = false;
            UpdateNavigationButtons();
        }
    }

    private async Task CycleTabAsync(int step)
    {
        if (_openTabs.Count == 0)
            return;
        var index = _openTabs.FindIndex(tab =>
            tab.Equals(_currentPath, StringComparison.OrdinalIgnoreCase));
        index = (index + step + _openTabs.Count) % _openTabs.Count;
        _navigating = true;
        try
        {
            await LoadNoteAsync(_openTabs[index]);
        }
        finally
        {
            _navigating = false;
        }
    }

    private void CloseTab(string relativePath)
    {
        var index = _openTabs.FindIndex(tab =>
            tab.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            return;
        _openTabs.RemoveAt(index);
        if (relativePath.Equals(_currentPath, StringComparison.OrdinalIgnoreCase) &&
            _openTabs.Count > 0)
        {
            var next = _openTabs[Math.Min(index, _openTabs.Count - 1)];
            _ = LoadNoteAsync(next);
        }
        RebuildTabStrip();
        SaveNavigation();
    }

    private void RebuildTabStrip()
    {
        TabStrip.Children.Clear();
        foreach (var tab in _openTabs.ToArray())
        {
            var title = _encryptedTitles.GetValueOrDefault(tab) ??
                        _protectedIndex.TitleFor(tab) ??
                        Path.GetFileNameWithoutExtension(tab);
            if (title.Length > 24)
                title = title[..24] + "…";
            var button = new Button
            {
                Content = title,
                Classes = { "Flat" },
                FontSize = 12,
                Padding = new Thickness(10, 4)
            };
            var isActive = tab.Equals(_currentPath, StringComparison.OrdinalIgnoreCase);
            if (isActive)
                button.Classes.Add("Accent");
            button.Click += (_, _) => _ = LoadNoteAsync(tab);
            var close = new Button
            {
                Content = "×", Classes = { "Flat" }, FontSize = 12,
                Padding = new Thickness(6, 4)
            };
            ToolTip.SetTip(close, T("Close tab"));
            close.Click += (_, _) => CloseTab(tab);
            var host = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 0,
                Children = { button, close }
            };
            TabStrip.Children.Add(host);
        }
    }

    private void UpdateNavigationButtons()
    {
        BackButton.IsEnabled = _backStack.Count > 1;
        ForwardButton.IsEnabled = _forwardStack.Count > 0;
    }

    private Task ShowRecentNotesAsync()
    {
        var list = new ListBox
        {
            MinHeight = 200,
            ItemsSource = _recentPaths.ToArray(),
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((path, _) =>
                new TextBlock
                {
                    Text = path ?? string.Empty, FontSize = 13, Padding = new Thickness(8, 6)
                })
        };
        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedItem is string path)
            {
                _dialogManager.DismissDialog();
                _ = LoadNoteAsync(path);
            }
        };
        var open = new Button { Content = T("Open note"), Classes = { "primary" } };
        open.Click += (_, _) =>
        {
            if (list.SelectedItem is not string path)
                return;
            _dialogManager.DismissDialog();
            _ = LoadNoteAsync(path);
        };
        var content = new StackPanel
        {
            Spacing = 12, Width = 440,
            Children = { list, open }
        };
        _dialogManager.CreateDialog()
            .WithTitle(T("Recent notes"))
            .WithContent(content)
            .WithActionButton(T("Close"), _ => { }, true, ["Flat"])
            .TryShow();
        return Task.CompletedTask;
    }

    private void SaveNavigation()
    {
        if (!_navigationRestored)
            return;
        try
        {
            var data = new NavigationData(_openTabs,
                _currentPath.Length > 0 ? _currentPath : null, _recentPaths);
            var directory = Path.GetDirectoryName(NavigationPath())!;
            Directory.CreateDirectory(directory);
            File.WriteAllText(NavigationPath(), JsonSerializer.Serialize(data));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record NavigationData(List<string> Tabs, string? Active, List<string> Recent);
}
