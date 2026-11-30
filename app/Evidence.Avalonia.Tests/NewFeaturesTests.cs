using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Evidence;
using Xunit;

namespace Evidence.Avalonia.Tests;

public sealed class NewFeaturesTests
{
    [Fact]
    public void LocalizationUsesResourcesAndFallsBackToKey()
    {
        var english = new LocalizationService("en");
        var russian = new LocalizationService("ru");
        Assert.Equal("Save", english.GetString("Save"));
        Assert.Equal("Сохранить", russian.GetString("Save"));
        Assert.Equal("Unknown line", russian.GetString("Unknown line"));
        Assert.Contains("ru", LocalizationService.AvailableLanguageCodes());
        Assert.Equal("ru-RU", LocalizationService.LocaleFor("ru"));
        Assert.Equal("de-DE", LocalizationService.LocaleFor("de"));
    }

    [Fact]
    public void ProtectedIndexIsEncryptedAndClearedOnLock()
    {
        var root = TemporaryDirectory();
        try
        {
            var index = new ProtectedSearchIndex(root);
            index.Add("note.md", "secret", "private text", ["tag"]);
            Assert.False(index.IsUnlocked);
            index.Unlock();
            Assert.True(index.IsUnlocked);
            index.Add("note.md", "secret", "private text", ["tag"]);
            Assert.Single(index.Search("private"));
            Assert.Equal("secret", index.TitleFor("note.md"));
            index.Save();
            var file = Path.Combine(root, ".evidence", "protected-index.bin");
            Assert.True(File.Exists(file));
            Assert.DoesNotContain("private text", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
            index.Clear();
            Assert.False(index.IsUnlocked);
            Assert.False(File.Exists(file));
            Assert.Empty(index.Search("private"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void StaleProtectedIndexDoesNotBlockNewKey()
    {
        var root = TemporaryDirectory();
        try
        {
            var path = Path.Combine(root, ".evidence", "protected-index.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "not a valid envelope");
            var index = new ProtectedSearchIndex(root);
            index.Unlock();
            Assert.True(index.IsUnlocked);
            index.Add("note.md", "title", "text", []);
            Assert.Single(index.Search("text"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void VaultBackupCanKeepOrDecryptEnvelopes()
    {
        var root = TemporaryDirectory();
        var output = TemporaryDirectory();
        try
        {
            var encryption = new EncryptionService(new PasswordKdfService());
            using var password = new EncryptionService.SecurePassword("backup password");
            var payload = EncryptedNotePayload.Create("Secret", "Body", ["work"]);
            var noteName = "enc-abcdef123456.evnote";
            var notePath = Path.Combine(root, noteName);
            VaultFileService.WriteAtomic(notePath,
                encryption.EncryptNote(payload, password, noteName));

            var archivePath = Path.Combine(output, "raw.zip");
            var backup = new VaultBackupService(encryption);
            var count = backup.Create(root, archivePath, false, _ => password);
            Assert.Equal(1, count);
            using (var archive = ZipFile.OpenRead(archivePath))
            {
                var entry = Assert.Single(archive.Entries);
                Assert.Equal(noteName, entry.Name);
                using var reader = new StreamReader(entry.Open());
                Assert.StartsWith("EVNOTE04", reader.ReadToEnd());
            }

            var decryptedPath = Path.Combine(output, "plain.zip");
            backup.Create(root, decryptedPath, true, _ => password);
            using (var archive = ZipFile.OpenRead(decryptedPath))
            {
                var entry = Assert.Single(archive.Entries);
                Assert.Equal("enc-abcdef123456.md", entry.Name);
                using var reader = new StreamReader(entry.Open());
                var text = reader.ReadToEnd();
                Assert.Contains("Secret", text);
                Assert.Contains("Body", text);
            }
        }
        finally
        {
            Directory.Delete(root, true);
            Directory.Delete(output, true);
        }
    }

    [Fact]
    public void ImportConvertsMarkdownObsidianHtmlDocxAndEnex()
    {
        var source = TemporaryDirectory();
        var vault = TemporaryDirectory();
        try
        {
            File.WriteAllText(Path.Combine(source, "wiki.md"),
                "---\ntitle: Imported\n---\n[[Target|Другой]] ![[picture.png]]");
            File.WriteAllBytes(Path.Combine(source, "picture.png"), [1, 2, 3]);
            File.WriteAllText(Path.Combine(source, "page.html"),
                "<html><head><title>HTML note</title></head><body><p>Hello <b>world</b></p></body></html>");
            CreateDocx(Path.Combine(source, "word.docx"), "Word note", "Text from Word");
            File.WriteAllText(Path.Combine(source, "notes.enex"), """
                <?xml version="1.0"?>
                <en-export xmlns="http://xml.evernote.com/pub/enex2.xsd">
                  <note><title>Evernote note</title><content><![CDATA[<div>From Evernote</div>]]></content></note>
                </en-export>
                """);

            var result = new NoteImportService().Import(source, vault);
            Assert.Equal(4, result.Notes);
            Assert.Empty(result.Errors);
            var notes = Directory.GetFiles(vault, "*.md").Select(File.ReadAllText).ToArray();
            Assert.Contains(notes, text => text.Contains("Imported") && text.Contains("Другой"));
            Assert.Contains(notes, text => text.Contains("Hello **world**"));
            Assert.Contains(notes, text => text.Contains("Text from Word"));
            Assert.Contains(notes, text => text.Contains("From Evernote"));
            Assert.True(Directory.GetFiles(Path.Combine(vault, "attachments"), "picture.png").Length > 0);
        }
        finally
        {
            Directory.Delete(source, true);
            Directory.Delete(vault, true);
        }
    }

    [Fact]
    public void MarkdownServiceRendersTasksTablesAndFootnotes()
    {
        var service = new MarkdownService();
        var html = service.RenderHtml("""
            - [x] done

            | A | B |
            | --- | --- |
            | 1 | 2 |

            Text[^1]

            [^1]: Footnote
            """);
        Assert.Contains("checkbox", html);
        Assert.Contains("<table", html);
        Assert.Contains("footnote", html);
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "evidence-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CreateDocx(string path, string title, string paragraph)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var document = archive.CreateEntry("word/document.xml");
        using (var writer = new StreamWriter(document.Open()))
            writer.Write($"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>{paragraph}</w:t></w:r></w:p></w:body></w:document>");
        var core = archive.CreateEntry("docProps/core.xml");
        using (var writer = new StreamWriter(core.Open()))
            writer.Write($"<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\"><dc:title xmlns:dc=\"http://purl.org/dc/elements/1.1/\">{title}</dc:title></cp:coreProperties>");
    }
}
