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
    public MainWindow() : this(App.Services.GetRequiredService<VaultServiceFactory>(),
        App.Services.GetRequiredService<EncryptionService>(), App.Services.GetRequiredService<IMarkdownService>(),
        App.Services.GetRequiredService<ExportService>())
    {
    }

    internal MainWindow(VaultServiceFactory vaultServiceFactory, EncryptionService encryptionService,
        IMarkdownService markdownService, ExportService exportService)
    {
        InitializeComponent();
        DialogHost.Manager = _dialogManager;
        ToastHost.Manager = _toastManager;
        _vaultServiceFactory = vaultServiceFactory;
        _encryptionService = encryptionService;
        _markdownService = markdownService;
        _exportService = exportService;
        NotesList.ItemsSource = _notes;
        _markdownEditor = new MarkdownLiveEditorView(new MarkdownEditorOptions
        {
            EnableAutoPair = true,
            FontSize = 15
        })
        {
            EditorFontSize = 15,
            DocumentMaxWidth = double.PositiveInfinity,
            DocumentBlockSpacing = 4,
            HeaderText = null,
            ChipText = null,
            ImageBasePath = _vaultPath,
            EditorBackgroundKey = "SurfaceBrush",
            EditorForegroundKey = "TextPrimaryBrush",
            DocumentPadding = new Thickness(18, 16, 18, 28),
            TypographyTheme = MarkdownTypographyThemes.Basic,
            
            
            SyntaxOptions = new MarkdownSyntaxOptions(AutoLinks: true) { SoftBreaks = true }
        };
        
        
        
        _markdownEditor.Focusable = false;
        MarkdownEditorHost.Focusable = false;
        MarkdownEditorHost.Child = _markdownEditor;
        
        MediaEmbed.Register(ShowMediaPreviewAsync, RemoveMediaReferenceAsync,
            () => T("Remove from note"), GetMediaSize, SaveMediaSize, MoveMediaReferenceAsync);
        _markdownEditor.MarkdownChanged += OnEditorMarkdownChanged;
        
        
        MarkdownEditorHost.AddHandler(PointerPressedEvent, OnEditorHostPointerPressed,
            RoutingStrategies.Bubble, handledEventsToo: true);
        
        
        EditorSelectionPopupFix.Apply(_markdownEditor);

        var settings = LoadSettings();
        var languages = LocalizationService.AvailableLanguageCodes();
        _language = ReadBootstrapLanguage() ?? settings.Language ?? string.Empty;
        if (!languages.Contains(_language, StringComparer.OrdinalIgnoreCase))
            _language = DetectLanguage();
        if (!languages.Contains(_language, StringComparer.OrdinalIgnoreCase))
            _language = "en";
        _localization = new LocalizationService(_language);
        var applicationVault = Path.Combine(AppContext.BaseDirectory, "Notes");
        _legacyVaultPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "evidence");
        var hasSavedVault = !string.IsNullOrWhiteSpace(settings.VaultPath);
        _needsInitialVaultSelection = !hasSavedVault;
        _legacyMigrationPending = !hasSavedVault;
        var savedVaultIsCurrentDefault = hasSavedVault && PathsEqual(settings.VaultPath, applicationVault);
        var savedVaultIsPreviousDefault = hasSavedVault && !savedVaultIsCurrentDefault &&
                                          IsApplicationAdjacentVault(settings.VaultPath);
        var inferredCustomVault = hasSavedVault && !savedVaultIsCurrentDefault && !savedVaultIsPreviousDefault;
        _customVaultPath = hasSavedVault && (settings.IsCustomVault ?? inferredCustomVault);
        _vaultPath = _customVaultPath ? settings.VaultPath : applicationVault;
        Directory.CreateDirectory(_vaultPath);
        var migrationFailed = false;
        if (hasSavedVault && !_customVaultPath && !savedVaultIsCurrentDefault)
            migrationFailed = !TryMigrateVault(settings.VaultPath, applicationVault);
        _vault = _vaultServiceFactory.Create(_vaultPath);
        _history = new NoteHistoryService(_vaultPath);
        _writeGuard = new NoteWriteGuard();
        _protectedIndex = new ProtectedSearchIndex(_vaultPath);
        ConfigureSecureAttachments();
        _searchIndex = CreateSearchIndex(_vaultPath);
        LoadNoteLayouts();
        LoadMediaSizes();

        LanguageSelector.ItemsSource = languages.Select(code => new ComboBoxItem
        {
            Content = _localization.GetString("Language:" + code), Tag = code
        }).ToArray();
        LanguageSelector.SelectedIndex = Array.FindIndex(languages.ToArray(),
            code => code.Equals(_language, StringComparison.OrdinalIgnoreCase));
        
        
        SourceEditorBox.ContextMenu = BuildEditorContextMenu();
        
        
        MarkdownEditorHost.ContextMenu = BuildEditorContextMenu();
        MarkdownEditorHost.LayoutUpdated += (_, _) =>
        {
            foreach (var input in MarkdownEditorHost.GetVisualDescendants().OfType<TextBox>())
            {
                if (!_wiredEditorInputs.Add(input))
                    continue;
                if (!Equals(input.Tag, "evidence-editor-menu"))
                {
                    input.ContextMenu = BuildEditorContextMenu();
                    input.Tag = "evidence-editor-menu";
                }
                
                
                
                input.AddHandler(KeyDownEvent, OnEditorTextBoxKeyDown,
                    RoutingStrategies.Tunnel, handledEventsToo: true);
                EditorSpaceMarkers.Attach(input);
            }
            
            
            foreach (var view in MarkdownEditorHost.GetVisualDescendants().OfType<Control>()
                         .Where(control => control.GetType().Name == "MarkdownTableView"))
            {
                if (!_wiredTableViews.Add(view))
                    continue;
                var menu = view.ContextMenu ?? new ContextMenu();
                var deleteTable = new MenuItem
                {
                    Header = T("Delete table"),
                    IsEnabled = _editorMutations.IsAvailable
                };
                deleteTable.Click += (_, _) =>
                {
                    var model = _editorMutations.GetTableModel(view);
                    if (model is null || !_editorMutations.TryGetModels(_markdownEditor, out var models))
                        return;
                    var index = models.FindIndex(item => ReferenceEquals(item, model));
                    if (index >= 0)
                        DeleteEditorBlock(index);
                };
                menu.Items.Add(deleteTable);
                view.ContextMenu = menu;
            }
        };
        _autoSaveSeconds = settings.AutoSaveSeconds is 0 or 15 or 30 or 60
            ? settings.AutoSaveSeconds : 30;
        AutoSaveSelector.SelectedIndex = _autoSaveSeconds switch { 0 => 0, 15 => 1, 60 => 3, _ => 2 };
        _idleLockMinutes = settings.IdleLockMinutes is 0 or 5 or 10 or 30
            ? settings.IdleLockMinutes : 0;
        _lockOnMinimize = settings.LockOnMinimize;
        _lockOnSessionSwitch = settings.LockOnSessionSwitch ?? true;
        _clearClipboardOnLock = settings.ClearClipboardOnLock ?? true;
        _editorFontSize = settings.EditorFontSize is >= 11 and <= 28 ? settings.EditorFontSize : 15;
        _searchProtectedNotes = settings.SearchProtectedNotes;
        _restoreTabs = settings.RestoreTabs ?? true;
        ThemeToggleButton.Click += (_, _) => ToggleAppearance();
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) => ToggleMaximize();
        CloseButton.Click += (_, _) => Close();
        PropertyChanged += (_, args) =>
        {
            if (args.Property != WindowStateProperty)
                return;
            UpdateCaptionButtons();
            if (WindowState == WindowState.Minimized)
                _idleLock?.NotifyMinimized();
        };
        UpdateCaptionButtons();
        NoteThemeSelector.ItemsSource = NoteThemeNames;
        NoteThemeSelector.SelectionChanged += OnNoteThemeChanged;
        _noteTheme = NoteThemeNames.Contains(settings.NoteTheme) ? settings.NoteTheme
            : MarkdownTypographyThemes.Basic;
        NoteThemeSelector.SelectedItem = _noteTheme;
        ApplyNoteTheme(_noteTheme, save: false);
        ApplyEditorFontSize(save: false);
        ApplyAppearance(settings.Appearance, save: false);
        ApplyLanguage();
        _idleLock = new IdleLockService(() =>
            Dispatcher.UIThread.Post(() => _ = LockVaultAsync()));
        _idleLock.Configure(_idleLockMinutes, _lockOnMinimize, _lockOnSessionSwitch);
        AddHandler(KeyDownEvent, (_, _) => _idleLock.NotifyActivity(), RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => _idleLock.NotifyActivity(), RoutingStrategies.Tunnel);
        VaultPathLabel.Text = _vaultPath;

        AllNotesNav.Click += (_, _) =>
        {
            SearchBox.Text = string.Empty;
            FolderFilter.SelectedIndex = 0;
            TagsFilter.SelectedIndex = 0;
            RefreshNotes();
        };
        TemplatesNav.Click += async (_, _) => await ManageTemplatesAsync();
        TrashNav.Click += async (_, _) => await OpenTrashAsync();
        GraphNav.Click += async (_, _) => await ShowGraphAsync();
        FolderAddButton.Click += async (_, _) => await CreateFolderAsync();
        MoreButton.Click += (_, _) =>
        {
            TagsOverlay.IsVisible = false;
            MoreOverlay.IsVisible = !MoreOverlay.IsVisible;
        };
        MoreDismissButton.Click += (_, _) => MoreOverlay.IsVisible = false;
        TagsButton.Click += (_, _) =>
        {
            MoreOverlay.IsVisible = false;
            TagsOverlay.IsVisible = !TagsOverlay.IsVisible;
            if (TagsOverlay.IsVisible)
                TagsInput.Focus();
        };
        TagsDismissButton.Click += (_, _) => TagsOverlay.IsVisible = false;
        MoreOverlay.AddHandler(Button.ClickEvent,
            (_, _) => MoreOverlay.IsVisible = false, RoutingStrategies.Bubble);
        OpenNoteButton.Click += async (_, _) => await OpenSelectedNoteAsync();
        NotesList.DoubleTapped += async (_, _) =>
        {
            CancelNoteTitleRename();
            if (NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault() is { IsAttachment: true } attachment)
                await LoadNoteAsync(attachment.RelativePath);
        };
        SearchBox.TextChanged += (_, _) =>
        {
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        FolderFilter.SelectionChanged += (_, _) =>
        {
            RefreshNotes();
            UpdateFolderProtectionAction();
        };
        TagsInput.LostFocus += async (_, _) => await SaveCurrentTagsAsync();
        NewNoteButton.Click += async (_, _) => await CreateNoteAsync();
        NewFolderButton.Click += async (_, _) => await CreateFolderAsync();
        NewSubfolderButton.Click += async (_, _) => await CreateSubfolderAsync();
        SaveButton.Click += async (_, _) => await SaveNoteAsync();
        ReadOnlyButton.Click += (_, _) => SetReadOnly(!_readOnly);
        OpenFolderButton.Click += async (_, _) => await OpenFolderAsync();
        TrashButton.Click += async (_, _) => await OpenTrashAsync();
        RenameButton.Click += async (_, _) => await RenameNoteAsync();
        DeleteButton.Click += async (_, _) => await MoveNoteToTrashAsync();
        AttachButton.Click += async (_, _) => await AttachFileAsync();
        CleanupAttachmentsButton.Click += async (_, _) => await CleanupUnusedAttachmentsAsync();
        TemplatesButton.Click += async (_, _) => await ManageTemplatesAsync();
        EncryptButton.Click += async (_, _) => await EncryptOrUnlockAsync();
        RemovePasswordButton.Click += async (_, _) => await RemoveNotePasswordAsync();
        ProtectFolderButton.Click += async (_, _) => await ProtectFolderAsync();
        LinkButton.Click += async (_, _) => await InsertNoteLinkAsync();
        GraphButton.Click += async (_, _) => await ShowGraphAsync();
        ExportButton.Click += async (_, _) => await ExportAsync();
        HistoryButton.Click += async (_, _) => await ShowNoteHistoryAsync();
        RecentNotesButton.Click += async (_, _) => await ShowRecentNotesAsync();
        SettingsButton.Click += async (_, _) => await ShowSettingsAsync();
        BackButton.Click += async (_, _) => await GoBackAsync();
        ForwardButton.Click += async (_, _) => await GoForwardAsync();
        UndoButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.Undo);
        RedoButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.Redo);
        BoldButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.Bold);
        ItalicButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.Italic);
        CodeButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.InlineCode);
        LinkFormatButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.Link);
        Heading1Button.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.Heading1);
        Heading2Button.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.Heading2);
        ListButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.UnorderedList);
        QuoteButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.Quote);
        StrikeButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.Strikethrough);
        HighlightButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.Highlight);
        TaskButton.AddHandler(PointerPressedEvent, OnFormatButtonPressed, RoutingStrategies.Tunnel);
        TaskButton.Click += (_, _) => OnTaskButtonClickedAsync();
        CodeFenceButton.Click += (_, _) => _ = ExecuteFormatAsync(MarkdownEditorAction.CodeFence);
        FootnoteButton.Click += (_, _) => InsertIntoEditor("[^1]: ");
        TableButton.Click += async (_, _) => await InsertTableAsync();
        foreach (var formatButton in new[]
                 {
                     BoldButton, ItalicButton, CodeButton, LinkFormatButton, Heading1Button, Heading2Button,
                     ListButton, QuoteButton, StrikeButton, HighlightButton
                 })
            formatButton.AddHandler(PointerPressedEvent, OnFormatButtonPressed, RoutingStrategies.Tunnel);
        ImageButton.Click += async (_, _) => await AttachFileAsync(MediaAttachmentKind.Images);
        VideoButton.Click += async (_, _) => await AttachFileAsync(MediaAttachmentKind.Video);
        AudioButton.Click += async (_, _) => await AttachFileAsync(MediaAttachmentKind.Audio);
        SplitViewButton.Click += (_, _) => SetSplitView(!_splitView);
        SourceEditorBox.TextChanged += OnSourceEditorTextChanged;
        EditorPanesGrid.LayoutUpdated += OnSplitLayoutUpdated;
        AlignLeftButton.Click += (_, _) => SetNoteAlignment("left");
        AlignCenterButton.Click += (_, _) => SetNoteAlignment("center");
        AlignRightButton.Click += (_, _) => SetNoteAlignment("right");
        EditorFindNextButton.Click += async (_, _) => await FindNextInEditorAsync();
        EditorFindCloseButton.Click += (_, _) => CloseEditorSearch();
        EditorSearchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                await FindNextInEditorAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CloseEditorSearch();
                e.Handled = true;
            }
        };
        EditorSearchBox.TextChanged += (_, _) => _lastEditorSearchOffset = 0;
        AutoSaveSelector.SelectionChanged += OnAutoSaveSelectionChanged;
        TagsFilter.SelectionChanged += (_, _) =>
        {
            if (!_updatingTagsFilter)
                RefreshNotes();
        };
        GitHubLinkButton.Click += (_, _) => OpenExternalLink("https://github.com/logicmental");
        KeyDown += OnMainWindowKeyDown;
        
        
        AddHandler(KeyDownEvent, OnEditorCommandKeyDown, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(EditorHost, true);
        EditorHost.AddHandler(DragDrop.DragOverEvent, OnEditorDragOver);
        EditorHost.AddHandler(DragDrop.DropEvent, OnEditorDropFiles);
        EditorHost.AddHandler(TextInputEvent, OnEditorTextInput, RoutingStrategies.Tunnel);
        LanguageSelector.SelectionChanged += OnLanguageChanged;
        NotesList.SelectionChanged += async (_, _) =>
        {
            UpdateDeleteAction();
            UpdateNotesContextMenu();
            
            
            if (_noteTitleRenameArmed || _refreshingNotes)
                return;
            if (NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault()
                is { IsAttachment: false } note && note.RelativePath != _currentPath)
            {
                await OpenSelectedNoteAsync();
            }
        };
        NotesList.PointerPressed += OnNotesListPointerPressed;
        NotesList.PointerMoved += OnNotesListPointerMoved;
        NotesList.PointerReleased += (_, _) => ResetNoteDrag();
        DragDrop.SetAllowDrop(FolderFilter, true);
        FolderFilter.AddHandler(DragDrop.DragOverEvent, OnFolderDragOver);
        FolderFilter.AddHandler(DragDrop.DropEvent, OnFolderDrop);
        ContextNewNoteItem.Click += async (_, _) => await CreateNoteAsync();
        ContextNewCategoryItem.Click += async (_, _) => await CreateFolderAsync();
        ContextNewSubfolderItem.Click += async (_, _) => await CreateSubfolderAsync();
        ContextOpenItem.Click += async (_, _) => await OpenSelectedNoteAsync();
        ContextRenameItem.Click += async (_, _) =>
        {
            var selected = NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault();
            if (selected is null)
                await RenameNoteAsync();
            else if (await OpenSelectedNoteForContextActionAsync())
                await RenameNoteAsync();
        };
        ContextDeleteItem.Click += async (_, _) =>
        {
            var selected = NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault();
            if (selected?.IsAttachment == true)
                await MoveNoteToTrashAsync();
            else if (selected is null && _currentPath.Length > 0)
                await MoveNoteToTrashAsync();
            else if (await OpenSelectedNoteForContextActionAsync())
                await MoveNoteToTrashAsync();
        };
        ContextSaveItem.Click += async (_, _) => await SaveNoteAsync();
        ContextCopyMarkdownItem.Click += async (_, _) => await CopyNoteAsMarkdownAsync();
        ContextCopyPlainTextItem.Click += async (_, _) => await CopyNoteAsPlainTextAsync();
        ContextAttachItem.Click += async (_, _) =>
        {
            var selected = NotesList.SelectedItems?.OfType<NoteItem>().FirstOrDefault();
            if (selected?.IsAttachment == true)
                return;
            if (selected is null || await OpenSelectedNoteForContextActionAsync())
                await AttachFileAsync();
        };
        ContextTemplatesItem.Click += async (_, _) => await ManageTemplatesAsync();
        ContextTrashItem.Click += async (_, _) => await OpenTrashAsync();
        _refreshWorker = new BackgroundRefreshWorker(
            () => Dispatcher.UIThread.InvokeAsync(RefreshNotesAsync),
            TimeSpan.FromMilliseconds(350),
            _lifetimeCancellation.Token);
        _refreshWorker.Start();
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); RefreshNotes(); };
        _noteTitleRenameTimer.Tick += async (_, _) =>
        {
            var path = _noteTitleRenamePath;
            _noteTitleRenameTimer.Stop();
            _noteTitleRenamePath = null;
            _noteTitleRenameArmed = false;
            if (path is not null)
            {
                await RenameNoteAsync(path);
            }
        };
        _autoSaveTimer.Tick += async (_, _) =>
        {
            
            
            if (!_dirty || _autoSaveSeconds <= 0)
            {
                _autoSaveTimer.Stop();
                return;
            }
            _autoSaving = true;
            try
            {
                await SaveNoteAsync();
            }
            finally
            {
                _autoSaving = false;
            }
        };
        _saveStateTimer.Tick += (_, _) =>
        {
            _saveStateTimer.Stop();
            if (!_dirty)
                DirtyIndicator.IsVisible = false;
        };
        Opened += OnFirstRunOpened;

        SetCurrentNote(null);
        RefreshFolderFilter();
        RefreshTagsFilter();
        RefreshNotes();
        RestoreNavigation();
        SetupWatcher();
        if (migrationFailed)
            StatusLabel.Text = T("Could not copy notes from the previous default folder.");
        SaveSettings();
        TryRemoveBootstrapFile();
    }

        private void ConfigureSecureAttachments()
    {
        SecureAttachmentService.Configure(new PasswordKdfService(),
            Path.Combine(_vaultPath, ".evidence", "media-cache"));
        SecureAttachmentService.SetPasswordProvider(CurrentAttachmentPassword);
    }

    private EncryptionService.SecurePassword? CurrentAttachmentPassword()
    {
        if (_notePassword is not null)
            return _notePassword;
        if (_currentPath.Length == 0)
            return null;
        var folder = _vault.FindProtectedFolder(_currentPath);
        return folder is not null && _unlockedFolders.TryGetValue(folder, out var password)
            ? password
            : null;
    }

}
