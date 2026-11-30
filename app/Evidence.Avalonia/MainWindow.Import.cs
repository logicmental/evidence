using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.Notifications;
using Avalonia.Platform.Storage;
using SukiUI.Enums;

namespace Evidence;

public partial class MainWindow
{
        private async Task ImportNotesAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = T("Choose a folder with notes"),
            AllowMultiple = false
        });
        string? source = folders.Count > 0 ? folders[0].Path.LocalPath : null;
        if (source is null)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = T("Import notes"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Markdown (*.md;*.markdown)")
                    {
                        Patterns = ["*.md", "*.markdown"]
                    },
                    new FilePickerFileType("Evernote (*.enex)") { Patterns = ["*.enex"] },
                    new FilePickerFileType("HTML (*.html;*.htm)")
                    {
                        Patterns = ["*.html", "*.htm"]
                    },
                    new FilePickerFileType("Text (*.txt)") { Patterns = ["*.txt"] },
                    new FilePickerFileType("Word (*.docx)") { Patterns = ["*.docx"] }
                ]
            });
            source = files.Count > 0 ? files[0].Path.LocalPath : null;
        }
        if (source is null)
            return;
        OperationProgress.IsVisible = true;
        try
        {
            var result = await Task.Run(() => new NoteImportService().Import(source, _vaultPath));
            _vault.InvalidateFileCache();
            RefreshNotes();
            var message = T("Imported %1 notes, %2 attachments")
                .Replace("%1", result.Notes.ToString())
                .Replace("%2", result.Attachments.ToString());
            StatusLabel.Text = message;
            Toast(message, result.Errors.Count == 0 ? NotificationType.Success : NotificationType.Warning);
            foreach (var error in result.Errors.Take(3))
                StatusLabel.Text += " " + error;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusLabel.Text = exception.Message;
            Toast(StatusLabel.Text, NotificationType.Error);
        }
        finally
        {
            OperationProgress.IsVisible = false;
        }
    }
}
