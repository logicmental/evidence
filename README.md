[Русский](README.ru.md) | English

# evidence

**evidence** is a desktop Markdown note application for creating, organizing, embedding media, and protecting notes with a password. Notes live locally in a folder you choose as plain `.md` files; no server or cloud account is required. The UI is built with Avalonia (.NET 10) and styled with SukiUI. Media plays through an embedded libVLC engine, so neither the system WebView nor browser codecs are involved.

## Features

### Editor

- Live Markdown: the block you edit shows its source, while the other blocks render formatted right away — no separate preview mode.
- Split view (WYSIWYG / source): a toolbar button opens a second column with the note's full Markdown. Edits in either column appear in the other immediately, and the two panes scroll together.
- Formatting bar: bold, italic, strikethrough, highlight, inline code, fenced code blocks, link, H1/H2, lists, `- [ ]` task lists, footnotes, tables, quote, left/center/right alignment, undo, and redo. The bar is centered in the editor header and scrolls horizontally when the window is narrow.
- Syntax highlighting is enabled globally for fenced code in both the WYSIWYG blocks and previews: `csharp`, `python`, `javascript`, `typescript`, `bash`, `json`, `xml`, `css`, and `sql`.
- Structural editing works on the live WYSIWYG blocks: Backspace at the start of an empty quote or task removes the block; Backspace at the start of a non-empty quote or list clears its marker without losing the text; Enter at the start of a quote or task inserts a paragraph before it; Enter at the end of a code block starts a normal paragraph after it; Enter inside a quote continues the quote with a hard line break.
- A two-line quote keeps its line breaks: the second line stays on its own line instead of being joined to the first one with a space.
- Clicking a task checkbox toggles the task directly. Clicking the empty area below the last block (for example after an audio card) puts the caret in a new paragraph, so typing can continue.
- The Task button toggles the current paragraph or list item between a plain block and a `- [ ]` task without switching to Markdown. The editor context menu can delete the current block, and a table's context menu includes **Delete table**.
- Spaces in the focused WYSIWYG block are drawn with a thin underline. This is only a visual marker: the note still contains ordinary space characters.
- Clicking a note title in the list or in the editor opens the rename field. For an encrypted note only the title inside the envelope changes — the opaque file name and its AAD stay the same.
- Five typography themes for note text (Basic, Simple, Tender Green, Geek Black, WeChat), a font-size setting, and a light/dark switch for the whole application.
- A note is created automatically as soon as you start typing, so there is no separate "create file" step.
- Autosave: off, or every 15, 30, or 60 seconds. The indicator next to the note title switches from "Unsaved" to a green "Saved automatically", and the timer is not restarted on every keystroke, so continuous typing still gets saved.
- Text starts at the top-left corner and spans the editor width; an accent frame softly pulses on every edit.

### Media inside the text

- Pictures (PNG/JPEG/GIF/SVG) are inserted at the cursor and drawn inside the note as real images: a rounded card with a border, a height limit, a resize grip, and a click-to-open preview.
- Animated GIFs play inside the application: SkiaSharp decodes the frames and a built-in timer advances them. No system WebView is involved, and the animation does not freeze on the first frame.
- Video (`.mp4`, `.m4v`, `.mov`, `.webm`) is embedded into the note as a real clip: a header with the file name and a close cross, a play/pause button, a draggable seek bar, the time, and a mute toggle. The embedded libVLC decodes the frames and an Avalonia control draws them inside the window — no HTML player and no WebView. The mouse wheel over the player scrolls the note instead of the clip, and the grip in the bottom-right corner resizes the embed.
- Audio files (`.mp3`, `.m4a`, `.wav`, `.ogg`, `.flac`) are inserted on their own line and become a compact player card: file name, "Audio" kind, play/pause button, draggable progress bar, and time. Sound comes from the same embedded libVLC.
- Playback position, volume, and mute state are kept outside the player, so editing neighbouring blocks, re-rendering the note, or reopening it does not restart the clip. Audio stays paused after loading and never starts on its own.
- There are several ways to insert media: the Image, Video, and Audio buttons in the editor toolbar, "Attach file", and dragging files into the editor. The file is copied into the vault and the note gets a relative, URL-escaped link, so notes stay portable: `![alt](<attachments/file.png>)` and `[name](<attachments/file.mp4>)`.
- Deletion: pictures, audio cards, and the player each carry a cross that removes the embed from the note in one click, while the file itself stays in `attachments`.
- Removing the file from disk: "Remove unused attachments" in the "More" menu finds files in `attachments` that no note references, lists them, and deletes them after confirmation. Anything whose file name appears in at least one note is kept. A single attachment can also be deleted directly: select it in the note list and press "Delete attachment" — the file leaves `attachments` without going to the trash.
- Attachments of password-protected notes and folders are stored encrypted (see "Security").

### Organization and search

- Categories (folders at the vault root) and nested subfolders, tags, and filtering by folder or tag.
- Note templates with `{{title}}` and `{{date}}` substitutions.
- Search across notes and supported text attachments through a SQLite index; the `.evidence` service folder is never indexed.
- In-note search with Ctrl+F: highlight, an "N/M" match counter, and cyclic "Find next".
- Note links with `[[note title]]` and a separate link graph window.
- Trash with restore for deleted notes.
- Browser-like tabs: opening a note adds a tab, `Ctrl+Tab` cycles tabs, `Alt+←`/`Alt+→` navigate back and forward, and the "Recent notes" list plus tab restoration on startup are supported.
- The language selector sits in the window chrome. Interface strings live in `Resources/Strings*.resx`: a new language is added by dropping in `Strings.<code>.resx` without touching code, and the selector, display name, and application locale are discovered automatically.

### Security

- Encryption of individual notes and password protection for folders.
- New encrypted notes (`.evnote`) use AES-256-GCM with keys derived by Argon2id (64 MiB, 3 iterations, parallelism 2).
- Existing PBKDF2-format notes remain readable and are converted when saved.
- An encrypted note is sealed as a whole: text, title, tags, and metadata live inside an `EVNOTE04` envelope (`EVNOTE05` holds text only), and the file name becomes a random `enc-<12 hex>.evnote`, so it does not reveal the topic. New envelopes are bound to their file name via AAD and cannot be opened under a different name; legacy `EVNOTE01/02/03` remain readable. Titles and tags of encrypted notes never reach `metadata.json`.
- Notes created in a protected folder get the same opaque file names and keep their tags inside the envelope too.
- Attachment files of protected notes and protected folders are encrypted as well. An attachment is stored in `attachments` as `enc-<12 hex>.evatt`, and the `EVATT002` envelope (AES-256-GCM, key derived from the same password with Argon2id, AAD bound to the file name) holds the original file name and its bytes. Legacy `EVATT001` files are read without AAD. Neither readable content nor the original extension stays on disk.
- Protected attachments are never written to disk in decrypted form. Preview, playback, and export read bytes in memory; the optional `.evidence/media-cache` entries are encrypted with a transient session key and are deleted on lock, password change, and exit.
- Attachments of ordinary notes stay ordinary files that any editor can open.
- Locking (`Ctrl+L` or the "Lock now" button in settings) discards passwords, the decrypted-attachment cache, the clipboard, and the protected-note search index. Auto-lock after 5/10/30 minutes of inactivity, on minimize, and on OS lock is configured separately.
- Protected-note search uses a separate encrypted index (`.evidence/protected-index.bin`): its key lives only in memory and the file is deleted on lock. A title is remembered after the first password entry and no longer needs a prompt.
- Version history: a snapshot is written to `.evidence/history/<id>/<timestamp>.md` before every save; the latest 50 versions are kept and can be browsed and restored. Encrypted notes store envelope bytes, not plaintext, in snapshots.
- Protection against external edits: mtime and hash are checked before writing; if a file changed outside the app, you can reload, overwrite, or save a copy alongside it.

### Export

- Export to Markdown, plain text, HTML, XML, and CSV built into the application.
- PDF and Word (`.docx`) are produced by the application itself: PDF is drawn with SkiaSharp and DOCX is a hand-built OOXML package.
- RTF, Word 97 (`.doc`), EPUB 3, and FictionBook (`.fb2`) are written in the application too: RTF uses direct RTF commands (the `.doc` file contains RTF, which Word opens without conversion), EPUB is a ZIP with `mimetype`, `container.xml`, an OPF package, navigation, and XHTML chapters, and FB2 is XML with sections and base64 images.
- "Copy text with Markdown markup" in the editor context menu puts the note's source text with all its markup on the clipboard; the neighbouring "Copy text without Markdown markup" and regular Ctrl+C copy plain text without `*`, `#`, or other markup.
- Attachment previews open in an embedded window: images and GIFs are drawn by Avalonia, video and audio play through libVLC. Neither a WebView nor browser codecs are required.

## Requirements

| Use case | Requirements |
|---|---|
| Run from source | .NET 10 SDK. The application uses Avalonia and targets desktop platforms supported by Avalonia and libVLC. |
| Build with CMake | CMake 3.21 or newer and the .NET 10 SDK. CMake invokes the Avalonia application build. |
| Build the Windows installer | Windows x64, .NET 10 SDK, Inno Setup 6. Pandoc and LibreOffice are not needed. |
| Install a released Windows package | Windows x64. The package is self-contained: .NET and the media engine are already inside. |

The libVLC media engine ships with the application (the `VideoLAN.LibVLC.Windows` package): a Windows build contains a `libvlc/win-x64` folder of about 108 MB, so the installer is considerably larger than before. Neither WebView2 nor system codecs are required for video, audio, or GIF.

## Quick start

Install the .NET 10 SDK, then run the application from the source directory:

```sh
git clone https://github.com/logicmental/evidence.git
cd evidence
dotnet restore app/Evidence.Avalonia/Evidence.csproj
dotnet run --project app/Evidence.Avalonia/Evidence.csproj
```

Build the application and run its tests:

```sh
dotnet build app/Evidence.Avalonia/Evidence.csproj
dotnet test app/Evidence.Avalonia.Tests/Evidence.Avalonia.Tests.csproj
```

Alternatively, build through CMake:

```sh
cmake -S . -B build
cmake --build build
```

## Installation

Download the Windows x64 installer from [GitHub Releases](https://github.com/logicmental/evidence/releases). **Installers for different application versions are available in Releases**: choose a release and download `evidence-setup-<version>-windows-x64.exe`.

Run the installer and choose the installation folder and interface language. You can optionally create a desktop shortcut and launch the app when setup finishes. Uninstalling the application does not remove the notes vault.

Installers are published for versioned Git tags. To build an installer locally, open PowerShell in the repository root and run:

```powershell
.\installer\build.ps1 -Version 0.1.0
```

The package is created in `dist`. Building it requires the .NET 10 SDK and Inno Setup 6; Pandoc and LibreOffice are not needed, and the unused libVLC builds for x86 and ARM64 are removed from the package.

## Architecture

The application is a single Avalonia window with a DI container at the composition root; the logic lives in services that operate on the selected vault folder.

| Component | Responsibility |
|---|---|
| `App.axaml`, `App.axaml.cs` | SukiUI theme, UI styles (buttons, toolbar, inline media, resize grips), DI composition, global code-highlighting registration. |
| `MainWindow.axaml` | Window layout: chrome bar with language selector, library, note list, formatting toolbar, source/WYSIWYG editor panes, search bar, footer, and popovers. |
| `MainWindow.axaml.cs` | Window lifecycle only: DI resolution, view initialization, and Avalonia closing/closed events. Event handlers and business logic live elsewhere. |
| `MainWindow.*.cs` | Responsibility-specific UI controllers (partial classes): note loading/saving, autosave, search, folders, tags, encryption, export, attachments, media editing, layout, and the link graph. File I/O, encryption, and SQLite calls stay in services. |
| `MainWindow.Markdown.cs` | Empty compatibility stub left after the document outline was removed from the sidebar. |
| `MainWindow.Settings.cs` | Settings dialog with General / Editor / Security / Storage tabs. |
| `MediaEmbed.cs` | Inline media: image factory, animated GIF, players, resize/remove overlays, and the media block renderer for the Markdown engine. |
| `MediaEngine.cs` | Embedded libVLC: loads the native libraries from the package and creates players. |
| `MediaViews.cs` | `VideoPlayerView` (libVLC frames drawn into a `WriteableBitmap`) and `GifAnimationView` (GIF frames through SkiaSharp). |
| `MediaPreview.cs` | Attachment preview window without a WebView: image, GIF, video, audio. |
| `MediaPlaybackStore.cs` | Playback position, volume, and mute state per media file, surviving block re-renders and note switches. |
| `EditorSpaceMarkers.cs` | Adorner that underlines spaces in the focused WYSIWYG block without changing the note text. |
| `Editor/EditorMutationFacade.cs` | Anti-corruption layer for the non-public block API of CodeWF: cached reflection metadata, block mutations, table model lookup, and a version guard that disables structural editing with a warning on an unsupported engine. |
| `Editor/EditorBlockRules.cs`, `Editor/EditorSelectionPopupFix.cs` | UI-independent block rules covered by unit tests; replacement for the CodeWF selection popup that crashes under SukiUI 7.0.1. |
| `LocalizationService.cs` | Resx-based localization: discovers available languages from satellite assemblies and supplies UI strings and locale. |
| `UiEffects.cs` | Attached shadow property used to animate buttons. |
| `VaultService`, `VaultContext`, `VaultFileService`, `VaultSearchService`, `VaultMetadataService`, `VaultTemplateService`, `VaultServiceFactory` | Vault work: note files, search, tags and metadata, templates, trash, safe atomic writes. |
| `VaultBackupService` | One-step vault backup; `.evnote`/`.evatt` envelopes are decrypted only with passwords already in memory, otherwise copied as-is. |
| `MarkdownService` | Markdig: parse Markdown into an AST, render HTML and plain text, extract internal links. |
| `NoteImportService` | Import from Markdown folders, Obsidian/Logseq, Evernote `.enex`, HTML, text and DOCX, with attachments copied into the vault. |
| `SearchIndex` | Vault search index in SQLite (`.evidence/search-index.sqlite3`); the service folder is excluded. Schema creation, synchronization and search run off the UI thread; async search is used by the note list. |
| `ProtectedSearchIndex` | Encrypted index for protected notes: the key lives only in memory and the file is deleted on lock. |
| `BackgroundRefreshWorker.cs` | Background consumer for file-watcher events: requests arrive through `System.Threading.Channels.Channel`, are coalesced after a 350 ms debounce, and trigger one list/index refresh on the UI thread. |
| `IdleLockService` | Auto-lock after inactivity, on minimize and on OS lock. |
| `NoteWriteGuard`, `NoteHistoryService` | External-change protection and note snapshots, both with async file hashing/writes used by save and restore. |
| `EncryptionService`, `PasswordKdfService`, `FolderProtectionService`, `EncryptedNotePayload` | AES-256-GCM, Argon2id, folder passwords, the `EVNOTE04`/`EVNOTE05` envelopes, and legacy file support. |
| `SecureAttachmentService` | Encrypts attachments of protected notes and folders: the `EVATT002` envelope, opaque file names, and a session-key-encrypted cache. Decrypted bytes stay in memory only. |
| `MediaSource.cs` | In-memory attachment source for renderers and libVLC (`StreamMediaInput`); owns the decrypted bytes and zeroes them on disposal. |
| `MediaLinkHelper.cs` | Escapes and normalizes attachment links so spaces, brackets and Cyrillic names survive editor block rebuilds. |
| `ExportService`, `ExportDocument`, `PdfExporter`, `DocxExporter`, `RtfExporter`, `EpubExporter`, `Fb2Exporter` | Export: MD/TXT/HTML/XML/CSV directly, PDF (SkiaSharp), DOCX (OOXML), and RTF/DOC/EPUB/FB2 in-house, with no external converters. |
| `AttachmentCleanupService` | Finds attachments that no note references any more. |
| `GraphModel` | Layout of the note link graph. |
| `installer/` | Windows installer shell and packaging script. |
| `app/Evidence.Avalonia.Tests/` | Regression tests for encryption, attachments, export, Markdown, WYSIWYG editor blocks, and async I/O/background refresh. |

### Editor and media embedding

Text is edited with `CodeWF.Avalonia.Markdown` (`MarkdownLiveEditorView`). It is a single column by default; the split-view button adds a second column with the Markdown source, two-way text synchronisation, and synced scrolling. It rebuilds the document from blocks and by default shows attachments as an `[image] name` placeholder, so media plug into two public extension points:

- `MarkdownViewer.RegisterImageControlFactory` — builds a real image element in the text flow for an image link (a GIF gets a `GifAnimationView`);
- `MarkdownViewer.RegisterBlockRenderer` — replaces a paragraph that consists of a media link: video becomes an embedded libVLC player, audio becomes a compact card driven by the same engine.

Registration happens once when the window is created (`MediaEmbed.Register`). The package does not expose public block insertion or deletion, and reparsing Markdown would lose empty paragraphs and empty quotes. These operations are isolated in `Editor/EditorMutationFacade.cs`: all reflection metadata is cached there, and structural editing is disabled with a visible warning if the Markdown engine version differs from the tested `12.2.48`.

### Dependencies

Avalonia 12.1.4, SukiUI 7.0.1, CodeWF.Avalonia.Markdown 12.2.48, Markdown.Avalonia 12.0.2, Markdig 1.5.1, Microsoft.Data.Sqlite 10, Konscious.Security.Cryptography.Argon2, SkiaSharp 3.119.4 (PDF, GIF, SVG), UglyToad.PdfPig 1.7.0-custom-5, LibVLCSharp 3.9.4 with native VideoLAN.LibVLC.Windows 3.0.24 (video and audio).

## Storage and security

By default, notes are stored in a `Notes` folder next to the application. On first launch you can choose a different location; the choice is saved in user settings (`%APPDATA%/evidence/settings.json`) for future launches.

```
Notes/
  Welcome.md
  Roadmap.md
  Projects/
    Launch plan.md
  attachments/            media copied out of notes
    enc-1a2b3c4d5e6f.evatt  an attachment of a protected note or folder
  .evidence/
    metadata.json         tags and note bookkeeping
    folders.json          folder password protection
    note-layouts.json     per-note paragraph alignment
    search-index.sqlite3  search index
    protected-index.bin   encrypted index of protected notes
    media-cache/          session-key-encrypted attachment cache (no plaintext)
    history/              saved note versions
    templates/            note templates (.md)
    trash/                trash
```

Notes are ordinary UTF-8 `.md` files and can be read or edited with any editor. Encrypted notes use the `.evnote` extension and an `enc-<12 hex>.evnote` name: the real title lives inside the envelope. The `.evidence` service folder is excluded from the note list, search, and export.

An encrypted note keeps its text, title, tags, and metadata inside the envelope; its tags never reach `metadata.json` and its file name is made opaque. Attachments of protected notes and folders are stored as `enc-<12 hex>.evatt`: the content is sealed with AES-256-GCM and the original file name is hidden inside the envelope. Preview and export use decrypted bytes in memory; any cache file under `.evidence/media-cache` is encrypted with an in-memory session key. Attachments of ordinary notes are not encrypted.

## Limitations

- An image that cannot be decoded (for example some SVG files) is shown as a fallback card that still opens on click.
- While a media block is being edited, it shows the Markdown source instead of the image or player.
- GIF frames are decoded on demand into a bounded ring (48 frames) and downscaled to a 40 MB pixel budget, so a very large animation cannot allocate hundreds of bitmaps at once.
- The embedded libVLC decodes video frames and hands them to the Avalonia control in memory; very high resolutions may drop frames, but neither a WebView nor system codecs are needed.
- Audio volume follows the operating system mixer: the card itself has play/pause, seek, and time, while the mute toggle is available on the video player.
- An encrypted attachment opens only while its note or folder is unlocked; until the password is entered, a card is shown instead of the content.
- "Remove unused attachments" refuses to run while the vault contains encrypted notes it cannot open right now (no password), because their references cannot be checked and files could be deleted by mistake. Notes and folders unlocked in this session are checked like any other.
- The text of encrypted attachments is never added to the search index — it stays sealed.
- The cross removes only the note reference; the file stays in `attachments` so you can insert it again. Use "Remove unused attachments" or "Delete attachment" in the note list to clean up.

## Author and license

Author: [Patrick](https://github.com/logicmental). The project is distributed under the [MIT License](LICENSE).
