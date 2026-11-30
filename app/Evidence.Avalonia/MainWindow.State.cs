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
    private const string NoteDragPrefix = "evidence-note:";
    private readonly ObservableCollection<NoteItem> _notes = [];
    private readonly Dictionary<string, List<string>> _links = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _titles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EncryptionService.SecurePassword> _unlockedFolders =
        new(StringComparer.OrdinalIgnoreCase);
    
    
    private readonly Dictionary<string, string> _encryptedTitles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _encryptedTags =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly GraphModel _graphModel = new();
    private readonly string _legacyVaultPath;
    private readonly VaultServiceFactory _vaultServiceFactory;
    private readonly EncryptionService _encryptionService;
    private readonly IMarkdownService _markdownService;
    private readonly ExportService _exportService;
    private readonly MarkdownLiveEditorView _markdownEditor;
    private readonly SukiDialogManager _dialogManager = new();
    private readonly SukiToastManager _toastManager = new();
    private static readonly string[] NoteThemeNames =
    [
        MarkdownTypographyThemes.Basic,
        MarkdownTypographyThemes.Simple,
        MarkdownTypographyThemes.TenderGreen,
        MarkdownTypographyThemes.GeekBlack,
        MarkdownTypographyThemes.WeChatFormat
    ];
    private string _noteTheme = MarkdownTypographyThemes.Basic;
    private string _appearance = "Default";
    private string _vaultPath = string.Empty;
    private bool _customVaultPath;
    private bool _needsInitialVaultSelection;
    private bool _legacyMigrationPending;
    private string _currentPath = string.Empty;
    private string _language = "en";
    private EncryptionService.SecurePassword? _notePassword;
    private VaultService _vault = null!;
    private NoteHistoryService _history = null!;
    private NoteWriteGuard _writeGuard = null!;
    private IdleLockService _idleLock = null!;
    private ProtectedSearchIndex _protectedIndex = null!;
    private SearchIndex _searchIndex = null!;
    private FileSystemWatcher? _watcher;
    private BackgroundRefreshWorker? _refreshWorker;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer _autoSaveTimer = new();
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private Avalonia.Point? _noteDragStart;
    private string? _noteDragPath;
    private PointerPressedEventArgs? _noteDragPressedEvent;
    private bool _noteDragStarted;
    
    
    
    
    
    private readonly DispatcherTimer _noteTitleRenameTimer =
        new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string? _noteTitleRenamePath;
    private bool _noteTitleRenameArmed;
    private bool _noteTitlePressed;
    
    
    private readonly HashSet<TextBox> _wiredEditorInputs = new();
    private readonly HashSet<Control> _wiredTableViews = new();
    private int _autoSaveSeconds = 30;
    private int _idleLockMinutes;
    private bool _lockOnMinimize;
    private bool _lockOnSessionSwitch = true;
    private bool _clearClipboardOnLock = true;
    private int _editorFontSize = 15;
    private bool _searchProtectedNotes;
    private bool _restoreTabs = true;
    private LocalizationService _localization = new("en");
    private int _lastEditorSearchOffset;
    private bool _autoSaving;
    private bool _typingGlowPosted;
    private (int Block, int Start, int End)? _pendingFormatSelection;
    private string _noteAlignment = "left";
    private readonly Dictionary<string, string> _noteLayouts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MediaSizeEntry> _mediaSizes =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _readOnly;
    
    
    private string _readOnlyText = string.Empty;
    private bool _splitView;
    private bool _syncingSourceEditor;
    
    
    private string? _lastProcessedMarkdown;
    private bool _syncingScroll;
    private bool _scrollSyncAttached;
    private ScrollViewer? _sourceScroll;
    private ScrollViewer? _previewScroll;
    private readonly DispatcherTimer _saveStateTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool _updatingTagsFilter;
    private bool _loadingNote;
    
    
    
    private Point? _editorContextPoint;
    private bool _refreshingNotes;
    private bool _dirty;
    private bool _creatingNoteFromEditor;
    private bool _allowClose;
    private bool _searchIndexBuildFailed;
    private SearchIndex? _searchIndexBuildingFor;
    private readonly Dictionary<string, (DateTime LastWriteUtc, long Length)> _linkFileVersions =
        new(StringComparer.OrdinalIgnoreCase);
    
    private readonly EditorMutationFacade _editorMutations = EditorMutationFacade.Instance;
    private bool _editorStructureWarningShown;
}
