using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.VisualTree;
using CodeWF.Avalonia.Markdown.Themes;
using SukiUI.Dialogs;
using SukiUI.Enums;

namespace Evidence;

public partial class MainWindow
{
    private void ApplyEditorFontSize(bool save)
    {
        SourceEditorBox.FontSize = _editorFontSize;
        if (_markdownEditor is not null)
            _markdownEditor.EditorFontSize = _editorFontSize;
        foreach (var input in MarkdownEditorHost.GetVisualDescendants().OfType<TextBox>())
        {
            if (!Equals(input.Tag, "evidence-editor-menu"))
                input.FontSize = _editorFontSize;
        }
        if (save)
            SaveSettings();
    }

    private Task ShowSettingsAsync()
    {
        var language = CreateSelector(_language, LocalizationService.AvailableLanguageCodes()
            .Select(code => (T("Language:" + code), code)).ToArray());
        var appearance = CreateSelector(_appearance,
            (T("Default"), "Default"), (T("Light theme"), "Light"),
            (T("Dark theme"), "Dark"));
        var editorFont = CreateSelector(_editorFontSize.ToString(),
            ("12", "12"), ("13", "13"), ("14", "14"), ("15", "15"),
            ("16", "16"), ("18", "18"), ("20", "20"));
        var autoSave = CreateSelector(_autoSaveSeconds.ToString(),
            (T("Off"), "0"), ("15s", "15"), ("30s", "30"), ("60s", "60"));
        var noteTheme = CreateSelector(_noteTheme,
            NoteThemeNames.Select(name => (name, name)).ToArray());
        var idleLock = CreateSelector(_idleLockMinutes.ToString(),
            (T("Off"), "0"), (T("5 minutes"), "5"), (T("10 minutes"), "10"),
            (T("30 minutes"), "30"));
        var minimize = new CheckBox { Content = T("Lock on minimize"), IsChecked = _lockOnMinimize };
        var session = new CheckBox { Content = T("Lock when the OS is locked"),
            IsChecked = _lockOnSessionSwitch };
        var clipboard = new CheckBox { Content = T("Clear clipboard on lock"),
            IsChecked = _clearClipboardOnLock };
        var restoreTabs = new CheckBox { Content = T("Restore tabs"), IsChecked = _restoreTabs };
        var searchProtected = new CheckBox { Content = T("Search protected notes"),
            IsChecked = _searchProtectedNotes };
        var lockNow = new Button { Content = T("Lock now"), Classes = { "Flat" } };
        lockNow.Click += (_, _) => _ = LockVaultAsync();
        var buildIndex = new Button { Content = T("Build protected-note index"), Classes = { "Flat" } };
        buildIndex.Click += (_, _) => _ = BuildProtectedIndexAsync();
        var backup = new Button { Content = T("Export vault to ZIP"), Classes = { "Flat" } };
        backup.Click += (_, _) => _ = BackupVaultAsync();
        var import = new Button { Content = T("Import notes"), Classes = { "Flat" } };
        import.Click += (_, _) => _ = ImportNotesAsync();
        var vaultPath = new TextBlock { Text = _vaultPath, Classes = { "secondary" },
            TextWrapping = Avalonia.Media.TextWrapping.Wrap };

        var tabs = new TabControl
        {
            ItemsSource = new[]
            {
                new TabItem { Header = T("General"), Content = Panel(
                    Field(T("Language"), language),
                    Field(T("Appearance"), appearance),
                    restoreTabs,
                    vaultPath) },
                new TabItem { Header = T("Editor"), Content = Panel(
                    Field(T("Auto-save"), autoSave),
                    Field(T("Font size"), editorFont),
                    Field(T("Note typography theme"), noteTheme)) },
                new TabItem { Header = T("Security"), Content = Panel(
                    Field(T("Auto-lock"), idleLock),
                    minimize, session, clipboard, lockNow, buildIndex) },
                new TabItem { Header = T("Storage"), Content = Panel(
                    searchProtected, backup, import, vaultPath) }
            }
        };
        var save = new Button { Content = T("Save"), Classes = { "primary" },
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        save.Click += (_, _) =>
        {
            _language = ValueOf(language) ?? _language;
            ApplyLanguage();
            var selectedAppearance = ValueOf(appearance) ?? "Default";
            ApplyAppearance(selectedAppearance);
            _editorFontSize = int.TryParse(ValueOf(editorFont), out var size) ? size : 15;
            ApplyEditorFontSize(save: false);
            _noteTheme = NoteThemeNames.Contains(ValueOf(noteTheme) ?? string.Empty)
                ? ValueOf(noteTheme)! : MarkdownTypographyThemes.Basic;
            ApplyNoteTheme(_noteTheme, save: false);
            _autoSaveSeconds = int.TryParse(ValueOf(autoSave), out var seconds) ? seconds : 30;
            AutoSaveSelector.SelectedIndex = _autoSaveSeconds switch
            {
                0 => 0, 15 => 1, 60 => 3, _ => 2
            };
            _idleLockMinutes = int.TryParse(ValueOf(idleLock), out var minutes) ? minutes : 0;
            _lockOnMinimize = minimize.IsChecked == true;
            _lockOnSessionSwitch = session.IsChecked == true;
            _clearClipboardOnLock = clipboard.IsChecked == true;
            _restoreTabs = restoreTabs.IsChecked == true;
            _searchProtectedNotes = searchProtected.IsChecked == true;
            _idleLock.Configure(_idleLockMinutes, _lockOnMinimize, _lockOnSessionSwitch);
            SaveSettings();
            Toast(T("Saved"), NotificationType.Success);
            _dialogManager.DismissDialog();
        };
        var content = new StackPanel
        {
            Spacing = 12, Width = 460,
            Children = { tabs, save }
        };
        _dialogManager.CreateDialog()
            .WithTitle(T("Settings"))
            .WithContent(content)
            .WithActionButton(T("Close"), _ => { }, true, ["Flat"])
            .TryShow();
        return Task.CompletedTask;
    }

        private async Task LockVaultAsync()
    {
        if (_dirty && !await SaveNoteAsync())
            return;
        SetCurrentNote(null);
        SetNotePassword(null);
        ClearUnlockedFolderPasswords();
        SecureAttachmentService.ClearCache();
        ClearProtectedSearchIndex();
        if (_clearClipboardOnLock)
        {
            try
            {
                var clipboard = Clipboard;
                if (clipboard is not null)
                    await clipboard.ClearAsync();
            }
            catch (Exception)
            {
                
            }
        }
        StatusLabel.Text = T("Vault locked");
    }

    private static StackPanel Panel(params Control[] children)
    {
        var panel = new StackPanel { Spacing = 10 };
        foreach (var child in children)
            panel.Children.Add(child);
        return panel;
    }

    private static StackPanel Field(string label, Control control) => new()
    {
        Spacing = 4,
        Children =
        {
            new TextBlock { Text = label, Classes = { "secondary" }, FontSize = 12 },
            control
        }
    };

    private static ComboBox CreateSelector(params (string Label, string Value)[] choices)
    {
        var selector = new ComboBox
        {
            ItemsSource = choices.Select(choice => new ComboBoxItem
            {
                Content = choice.Label, Tag = choice.Value
            }).ToArray()
        };
        return selector;
    }

    private static ComboBox CreateSelector(string selected, params (string Label, string Value)[] choices)
    {
        var selector = CreateSelector(choices);
        var index = Array.FindIndex(choices, choice =>
            string.Equals(choice.Value, selected, StringComparison.OrdinalIgnoreCase));
        selector.SelectedIndex = index >= 0 ? index : 0;
        return selector;
    }

    private static string? ValueOf(ComboBox selector) =>
        (selector.SelectedItem as ComboBoxItem)?.Tag?.ToString();
}
