using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Evidence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Evidence.Avalonia.Tests;

public sealed class SecurityAndMarkdownTests
{
    [Fact]
    public void EncryptionUsesArgon2FormatAndRoundTrips()
    {
        var encryption = new EncryptionService(new PasswordKdfService());
        using var password = new EncryptionService.SecurePassword("correct horse battery staple");
        var plaintext = Encoding.UTF8.GetBytes("private note");

        var envelope = encryption.Encrypt(plaintext, password);

        Assert.Equal("EVNOTE02", Encoding.ASCII.GetString(envelope, 0, 8));
        Assert.True(encryption.TryDecrypt(envelope, password, out var decrypted));
        Assert.Equal(plaintext, decrypted);
        CryptographicOperations.ZeroMemory(decrypted);
    }

    [Fact]
    public void EncryptionStillReadsLegacyPbkdf2Envelope()
    {
        var passwordBytes = Encoding.UTF8.GetBytes("legacy password");
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes("legacy note");
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        var key = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, 310_000,
            HashAlgorithmName.SHA256, 32);
        var envelope = new byte[52 + ciphertext.Length];
        try
        {
            using (var aes = new AesGcm(key, tag.Length))
                aes.Encrypt(nonce, plaintext, ciphertext, tag);
            Encoding.ASCII.GetBytes("EVNOTE01").CopyTo(envelope, 0);
            salt.CopyTo(envelope, 8);
            nonce.CopyTo(envelope, 24);
            tag.CopyTo(envelope, 36);
            ciphertext.CopyTo(envelope, 52);

            var encryption = new EncryptionService(new PasswordKdfService());
            using var password = new EncryptionService.SecurePassword("legacy password");
            Assert.True(encryption.TryDecrypt(envelope, password, out var decrypted));
            Assert.Equal(plaintext, decrypted);
            CryptographicOperations.ZeroMemory(decrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    [Fact]
    public void EncryptedNoteEnvelopeKeepsTitleTagsAndContent()
    {
        var encryption = new EncryptionService(new PasswordKdfService());
        using var password = new EncryptionService.SecurePassword("note password");
        var payload = EncryptedNotePayload.Create("Private title", "# Body\n\ntext",
            new[] { "alpha", "beta" });

        var envelope = encryption.EncryptNote(payload, password);

        Assert.Equal("EVNOTE03", Encoding.ASCII.GetString(envelope, 0, 8));
        
        Assert.False(encryption.TryDecrypt(envelope, password, out _));
        Assert.True(encryption.TryDecryptNote(envelope, password, out var decrypted));
        Assert.NotNull(decrypted);
        Assert.Equal("Private title", decrypted!.Title);
        Assert.Equal("# Body\n\ntext", decrypted.Content);
        Assert.Equal(new[] { "alpha", "beta" }, decrypted.Tags);

        using var wrong = new EncryptionService.SecurePassword("wrong password");
        Assert.False(encryption.TryDecryptNote(envelope, wrong, out _));
    }

    [Fact]
    public void CleanupFindsOnlyAttachmentsNoNoteMentions()
    {
        var paths = new[]
        {
            "attachments/used.png", "attachments/orphan.png", "attachments/Empty.mp4"
        };
        var texts = new[] { "Text with ![alt](<attachments/used.png>) inline." };

        var unused = AttachmentCleanupService.FindUnusedAttachments(paths, texts);

        Assert.Equal(new[] { "attachments/Empty.mp4", "attachments/orphan.png" }, unused);
    }

    [Fact]
    public void PdfAndDocxExportersWriteStandaloneFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var document = ExportDocument.FromMarkdown("Report",
                "# Heading\n\nSome **bold** text.\n\n- one\n- two\n\n| A | B |\n| - | - |\n| 1 | 2 |\n",
                root);
            var pdf = Path.Combine(root, "report.pdf");
            var docx = Path.Combine(root, "report.docx");

            PdfExporter.Write(document, pdf);
            DocxExporter.Write(document, docx);

            Assert.StartsWith("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(pdf), 0, 4));
            Assert.Equal("PK", Encoding.ASCII.GetString(File.ReadAllBytes(docx), 0, 2));
            using var archive = ZipFile.OpenRead(docx);
            Assert.Contains(archive.Entries, entry => entry.FullName == "word/document.xml");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LegacyFolderVerifierUpgradesAfterSuccessfulVerification()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var passwordBytes = Encoding.UTF8.GetBytes("folder password");
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, 310_000,
            HashAlgorithmName.SHA256, 32);
        try
        {
            var protectionFile = Path.Combine(root, ".evidence", "folders.json");
            Directory.CreateDirectory(Path.GetDirectoryName(protectionFile)!);
            File.WriteAllText(protectionFile, JsonSerializer.Serialize(
                new Dictionary<string, object>
                {
                    ["private"] = new { Salt = Convert.ToBase64String(salt), PasswordHash = Convert.ToBase64String(hash) }
                }));

            var kdf = new PasswordKdfService();
            var service = new FolderProtectionService(new VaultContext(root), kdf);
            using var password = new EncryptionService.SecurePassword("folder password");

            Assert.True(service.VerifyFolderPassword("private", password));
            using var metadata = JsonDocument.Parse(File.ReadAllText(protectionFile));
            Assert.Equal(PasswordKdfService.Argon2IdAlgorithm,
                metadata.RootElement.GetProperty("private").GetProperty("Algorithm").GetString());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(hash);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MarkdownAstExtractsWikiLinksButSkipsCode()
    {
        var markdown = new MarkdownService();
        const string source = """
            A link [[target|label]].

            Inline `[[inline-code]]` stays code.

            ```markdown
            [[fenced-code]]
            ```
            """;

        Assert.Equal(3, markdown.Parse(source).Count);
        Assert.Equal(new[] { "target" }, markdown.ExtractWikiLinks(source));
    }

    [Fact]
    public void VaultFactoryComposesServicesForSelectedRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var provider = new ServiceCollection()
                .AddSingleton<PasswordKdfService>()
                .BuildServiceProvider();
            var vault = new VaultServiceFactory(provider).Create(root);

            Assert.Equal(Path.GetFullPath(root), vault.Root);
            Assert.Empty(vault.GetItems(string.Empty, string.Empty));
            Assert.Equal("notes", vault.CreateFolder("notes"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SecureAttachmentEncryptsNameAndContents()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "diagram.png");
            var payload = Encoding.UTF8.GetBytes("PNG-BYTES-SECRET");
            File.WriteAllBytes(source, payload);
            SecureAttachmentService.Configure(new PasswordKdfService(),
                Path.Combine(root, ".evidence", "media-cache"));
            using var password = new EncryptionService.SecurePassword("attachment password");
            SecureAttachmentService.SetPasswordProvider(() => password);

            var stored = SecureAttachmentService.Write(source, Path.Combine(root, "attachments"), password);
            
            
            File.Delete(source);

            Assert.True(SecureAttachmentService.IsEncrypted(stored));
            Assert.StartsWith("enc-", Path.GetFileName(stored), StringComparison.Ordinal);
            Assert.DoesNotContain("diagram", Path.GetFileName(stored), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PNG-BYTES-SECRET", Encoding.UTF8.GetString(File.ReadAllBytes(stored)),
                StringComparison.Ordinal);

            Assert.True(SecureAttachmentService.TryRead(stored, password, out var name, out var contents));
            Assert.Equal("diagram.png", name);
            Assert.Equal(payload, contents);

            Assert.True(SecureAttachmentService.TryOpen(stored, out var openedName, out var opened));
            Assert.Equal("diagram.png", openedName);
            Assert.Equal(payload, opened);

            
            
            var cacheDirectory = Path.Combine(root, ".evidence", "media-cache");
            var cacheFile = Assert.Single(Directory.GetFiles(cacheDirectory));
            Assert.StartsWith("EVCACHE1", Encoding.ASCII.GetString(File.ReadAllBytes(cacheFile)),
                StringComparison.Ordinal);
            Assert.DoesNotContain("PNG-BYTES-SECRET",
                Encoding.UTF8.GetString(File.ReadAllBytes(cacheFile)), StringComparison.Ordinal);
            Assert.DoesNotContain(Directory.GetFiles(root, "*", SearchOption.AllDirectories),
                file => File.ReadAllBytes(file).AsSpan().IndexOf(payload) >= 0);

            SecureAttachmentService.ClearCache();
            Assert.Empty(Directory.GetFiles(cacheDirectory));
        }
        finally
        {
            SecureAttachmentService.SetPasswordProvider(null);
            SecureAttachmentService.ClearCache();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void StandaloneExportersWriteRtfEpubAndFb2()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var document = ExportDocument.FromMarkdown("Отчёт",
                "# Заголовок\n\nТекст с **жирным** и *курсивом*.\n\n- один\n- два\n", root);
            var rtf = Path.Combine(root, "report.rtf");
            var epub = Path.Combine(root, "report.epub");
            var fb2 = Path.Combine(root, "report.fb2");

            RtfExporter.Write(document, rtf);
            EpubExporter.Write(document, epub);
            Fb2Exporter.Write(document, fb2);

            Assert.StartsWith("{\\rtf1", File.ReadAllText(rtf), StringComparison.Ordinal);
            Assert.Equal("PK", Encoding.ASCII.GetString(File.ReadAllBytes(epub), 0, 2));
            using (var archive = ZipFile.OpenRead(epub))
            {
                Assert.Equal("mimetype", archive.Entries[0].FullName);
                Assert.Contains(archive.Entries, entry => entry.FullName == "OEBPS/content.opf");
                Assert.Contains(archive.Entries, entry => entry.FullName == "OEBPS/text/chapter.xhtml");
            }
            var book = File.ReadAllText(fb2);
            Assert.Contains("<FictionBook", book, StringComparison.Ordinal);
            Assert.Contains("Отчёт", book, StringComparison.Ordinal);
            Assert.Contains("epub", ExportService.StandaloneFormats);
            Assert.Contains("fb2", ExportService.StandaloneFormats);
            Assert.Contains("rtf", ExportService.StandaloneFormats);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void EmbeddedMediaEngineLoadsBundledLibrary() =>
        Assert.True(MediaEngine.IsAvailable, MediaEngine.Failure);

    [Fact]
    public async Task EmbeddedMediaEngineDecodesAudio()
    {
        Assert.True(MediaEngine.IsAvailable, MediaEngine.Failure);
        var path = Path.Combine(Path.GetTempPath(), "evidence-tone-" + Guid.NewGuid().ToString("N") + ".wav");
        WriteTone(path);
        try
        {
            using var player = MediaEngine.CreatePlayer();
            Assert.NotNull(player);
            using var media = new LibVLCSharp.Shared.Media(MediaEngine.Instance!, path,
                LibVLCSharp.Shared.FromType.FromPath);
            player!.Play(media);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && player.Length <= 0)
                await Task.Delay(100);

            Assert.True(player.Length > 0, "libVLC did not open the test audio file.");
            player.Stop();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void EmbeddedImageReferenceResolvesToAttachmentFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var attachment = Path.Combine(root, "photo.png");
        File.WriteAllBytes(attachment, [1, 2, 3]);
        try
        {
            Assert.True(MediaEmbed.TryMatchReference("![photo (1)](<photo.png>)", root, out var resolved));
            Assert.Equal(attachment, resolved);

            Assert.True(MediaEmbed.TryMatchReference("[clip](<photo.png>)", root, out var link));
            Assert.Equal(attachment, link);

            Assert.False(MediaEmbed.TryMatchReference("![missing](<none.png>)", root, out _));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AttachmentReferenceWithParenthesesResolvesToAttachmentFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var attachment = Path.Combine(root, "photo (1).png");
        File.WriteAllBytes(attachment, [1, 2, 3]);
        try
        {
            Assert.True(MediaEmbed.TryMatchReference("![photo](<photo (1).png>)", root, out var resolved));
            Assert.Equal(attachment, resolved);

            
            Assert.False(MediaEmbed.TryMatchReference("[clip](photo (1).png)", root, out _));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AttachmentReferenceWithLiteralPercentResolvesToActualFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var attachment = Path.Combine(root, "100% photo.png");
        File.WriteAllBytes(attachment, [1, 2, 3]);
        try
        {
            Assert.True(MediaEmbed.TryMatchReference("![100%](<100% photo.png>)", root, out var resolved));
            Assert.Equal(attachment, resolved);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MediaPlaybackStoreDropsOldestEntriesWhenFull()
    {
        var first = Path.Combine(Path.GetTempPath(), "evidence-playback-first-" + Guid.NewGuid().ToString("N"));
        var last = Path.Combine(Path.GetTempPath(), "evidence-playback-last-" + Guid.NewGuid().ToString("N"));
        try
        {
            MediaPlaybackStore.Save(first, new MediaPlaybackState(1, 2, false, 1, false));
            for (var index = 0; index < 129; index++)
            {
                MediaPlaybackStore.Save(Path.Combine(Path.GetTempPath(),
                    "evidence-playback-bulk-" + Guid.NewGuid().ToString("N")),
                    new MediaPlaybackState(index, 2, false, 1, false));
            }
            MediaPlaybackStore.Save(last, new MediaPlaybackState(3, 4, false, 1, false));

            Assert.False(MediaPlaybackStore.TryGet(first, out _));
            Assert.True(MediaPlaybackStore.TryGet(last, out var state));
            Assert.Equal(3, state.Position);
        }
        finally
        {
            MediaPlaybackStore.Forget(first);
            MediaPlaybackStore.Forget(last);
        }
    }

    [Fact]
    public void MediaPlaybackStateSurvivesPlayerRecreation()
    {
        var path = Path.Combine(Path.GetTempPath(), "evidence-playback-" + Guid.NewGuid().ToString("N") + ".mp4");
        var state = new MediaPlaybackState(42.5, 120, false, 0.35, true);
        try
        {
            MediaPlaybackStore.Save(path, state);

            
            
            Assert.True(MediaPlaybackStore.TryGet(path, out var restored));
            Assert.Equal(state, restored);

            MediaPlaybackStore.Save(path, state with { Position = 77, Playing = true });
            Assert.True(MediaPlaybackStore.TryGet(path, out var updated));
            Assert.Equal(77, updated.Position);
            Assert.True(updated.Playing);

            MediaPlaybackStore.Forget(path);
            Assert.False(MediaPlaybackStore.TryGet(path, out _));
        }
        finally
        {
            MediaPlaybackStore.Forget(path);
        }
    }

    [Fact]
    public void WriteGuardDetectsExternalModificationButIgnoresTimestampOnlyChanges()
    {
        var path = Path.Combine(Path.GetTempPath(), "evidence-guard-" + Guid.NewGuid().ToString("N") + ".md");
        try
        {
            File.WriteAllText(path, "локальная версия");
            var guard = new NoteWriteGuard();
            guard.Remember(path);
            Assert.Equal(ExternalChange.None, guard.Check(path));

            File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(2));
            Assert.Equal(ExternalChange.None, guard.Check(path));

            File.WriteAllText(path, "чужая версия");
            
            
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(3));
            Assert.Equal(ExternalChange.Modified, guard.Check(path));

            guard.Remember(path);
            Assert.Equal(ExternalChange.None, guard.Check(path));
            File.Delete(path);
            Assert.Equal(ExternalChange.Missing, guard.Check(path));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void NoteHistoryKeepsFiftyLatestVersionsAndRestoresThem()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var history = new NoteHistoryService(root);
            for (var index = 0; index < NoteHistoryService.MaxVersions + 5; index++)
            {
                history.Save("Заметки/План.md", Encoding.UTF8.GetBytes("версия " + index));
            }

            var versions = history.List("Заметки/План.md");
            Assert.Equal(NoteHistoryService.MaxVersions, versions.Count);
            var newest = versions[0];
            Assert.Equal("версия 54", Encoding.UTF8.GetString(history.Read("Заметки/План.md", newest)!));

            var directory = Path.Combine(root, ".evidence", "history", NoteHistoryService.IdFor("Заметки/План.md"));
            Assert.Equal(NoteHistoryService.MaxVersions, Directory.GetFiles(directory, "*.md").Length);
            Assert.Empty(history.List("Другая.md"));

            history.Move("Заметки/План.md", "Архив/План.md");
            Assert.Empty(history.List("Заметки/План.md"));
            Assert.Equal(NoteHistoryService.MaxVersions, history.List("Архив/План.md").Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

        private static void WriteTone(string path)
    {
        const int sampleRate = 8000;
        const int seconds = 1;
        var samples = sampleRate * seconds;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var dataSize = samples * 2;
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataSize);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8.ToArray());
        writer.Write(dataSize);
        for (var index = 0; index < samples; index++)
        {
            var value = (short)(Math.Sin(2 * Math.PI * 440 * index / sampleRate) * 8000);
            writer.Write(value);
        }
        writer.Flush();
        File.WriteAllBytes(path, stream.ToArray());
    }
}
