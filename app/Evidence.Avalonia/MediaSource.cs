using System;
using System.IO;
using System.Security.Cryptography;
using LibVLCSharp.Shared;

namespace Evidence;

internal sealed class MediaSource : IDisposable
{
    private readonly byte[]? _contents;

    private MediaSource(string name, string? filePath, Stream? stream, byte[]? contents)
    {
        Name = name;
        FilePath = filePath;
        Stream = stream;
        _contents = contents;
        Input = stream is null ? null : new StreamMediaInput(stream);
    }

        public string Name { get; }

        public string? FilePath { get; }

        public Stream? Stream { get; }

        public MediaInput? Input { get; }

    public static MediaSource? Open(string path)
    {
        if (!SecureAttachmentService.IsEncrypted(path))
            return File.Exists(path) ? new MediaSource(Path.GetFileName(path), path, null, null) : null;
        return SecureAttachmentService.TryOpen(path, out var name, out var contents)
            ? new MediaSource(name, null, new MemoryStream(contents, writable: false), contents)
            : null;
    }

        public Media CreateMedia() => FilePath is not null
        ? new Media(MediaEngine.Instance!, FilePath, FromType.FromPath)
        : new Media(MediaEngine.Instance!, Input!);

    public void Dispose()
    {
        Input?.Dispose();
        Stream?.Dispose();
        if (_contents is not null)
            CryptographicOperations.ZeroMemory(_contents);
    }
}
