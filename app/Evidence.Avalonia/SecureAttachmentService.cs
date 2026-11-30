using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Evidence;

internal static class SecureAttachmentService
{
    internal const string Extension = ".evatt";

    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("EVATT001");
    
    private static readonly byte[] BoundMagic = Encoding.ASCII.GetBytes("EVATT002");
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 8 + SaltSize + NonceSize + TagSize;
    private const int NameLengthSize = 4;

    
    private static readonly byte[] CacheMagic = Encoding.ASCII.GetBytes("EVCACHE1");
    private const int CacheNonceSize = 12;
    private const int CacheTagSize = 16;
    private const int CacheHeaderSize = 8 + CacheNonceSize + CacheTagSize;

    private static readonly object Gate = new();
    private static byte[]? _sessionKey;

    private static PasswordKdfService? _kdf;
    private static string? _cacheDirectory;
    private static Func<EncryptionService.SecurePassword?>? _passwordProvider;

        public static void Configure(PasswordKdfService kdf, string cacheDirectory)
    {
        _kdf = kdf;
        _cacheDirectory = cacheDirectory;
    }

        public static void SetPasswordProvider(Func<EncryptionService.SecurePassword?>? provider) =>
        _passwordProvider = provider;

        private static byte[] SessionKey
    {
        get
        {
            lock (Gate)
                return _sessionKey ??= RandomNumberGenerator.GetBytes(32);
        }
    }

    public static bool IsEncrypted(string path) =>
        path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

        public static string BuildFileName() => "enc-" + Guid.NewGuid().ToString("N")[..12] + Extension;

        public static string Write(string sourcePath, string directory, EncryptionService.SecurePassword password)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (password.IsEmpty)
            throw new ArgumentException("The password cannot be empty.", nameof(password));
        var kdf = _kdf ?? throw new InvalidOperationException("Secure attachments are not configured.");
        Directory.CreateDirectory(directory);

        var contents = File.ReadAllBytes(sourcePath);
        try
        {
            var name = Encoding.UTF8.GetBytes(Path.GetFileName(sourcePath));
            var payload = new byte[NameLengthSize + name.Length + contents.Length];
            BitConverter.TryWriteBytes(payload.AsSpan(0, NameLengthSize), name.Length);
            name.CopyTo(payload, NameLengthSize);
            contents.CopyTo(payload, NameLengthSize + name.Length);
            var destination = Path.Combine(directory, BuildFileName());
            var aad = Encoding.UTF8.GetBytes(Path.GetFileName(destination));
            var envelope = Seal(payload, password, kdf, BoundMagic, aad);
            VaultFileService.WriteAtomic(destination, envelope);
            return destination;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(contents);
        }
    }

        public static bool TryRead(string path, EncryptionService.SecurePassword password,
        out string name, out byte[] contents)
    {
        name = string.Empty;
        contents = [];
        var kdf = _kdf;
        if (kdf is null || password.IsEmpty)
            return false;
        try
        {
            var envelope = File.ReadAllBytes(path);
            if (envelope.Length < HeaderSize + NameLengthSize)
                return false;
            var bound = envelope.AsSpan(0, BoundMagic.Length).SequenceEqual(BoundMagic);
            if (!bound && !envelope.AsSpan(0, Magic.Length).SequenceEqual(Magic))
                return false;
            byte[]? aad = bound ? Encoding.UTF8.GetBytes(Path.GetFileName(path)) : null;
            var salt = envelope.AsSpan(8, SaltSize);
            var nonce = envelope.AsSpan(8 + SaltSize, NonceSize);
            var tag = envelope.AsSpan(8 + SaltSize + NonceSize, TagSize);
            var ciphertext = envelope.AsSpan(HeaderSize);
            var plaintext = new byte[ciphertext.Length];
            using var key = new KeyMaterial(kdf.DeriveEncryptionKey(password.Bytes, salt, legacyPbkdf2: false));
            try
            {
                using var aes = new AesGcm(key.Bytes, TagSize);
                aes.Decrypt(nonce.ToArray(), ciphertext.ToArray(), tag.ToArray(), plaintext, aad);
            }
            catch (CryptographicException)
            {
                CryptographicOperations.ZeroMemory(plaintext);
                return false;
            }

            var nameLength = BitConverter.ToInt32(plaintext, 0);
            if (nameLength <= 0 || nameLength > plaintext.Length - NameLengthSize)
            {
                CryptographicOperations.ZeroMemory(plaintext);
                return false;
            }
            name = Encoding.UTF8.GetString(plaintext, NameLengthSize, nameLength);
            var length = plaintext.Length - NameLengthSize - nameLength;
            contents = new byte[length];
            Array.Copy(plaintext, NameLengthSize + nameLength, contents, 0, length);
            CryptographicOperations.ZeroMemory(plaintext);
            return name.Length > 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static string CachePathFor(string path) => Path.Combine(
        _cacheDirectory ?? string.Empty, Path.GetFileNameWithoutExtension(path) + ".evcache");

        private static byte[] SealForCache(string name, byte[] contents)
    {
        var fileName = Encoding.UTF8.GetBytes(name);
        var payload = new byte[NameLengthSize + fileName.Length + contents.Length];
        BitConverter.TryWriteBytes(payload.AsSpan(0, NameLengthSize), fileName.Length);
        fileName.CopyTo(payload, NameLengthSize);
        contents.CopyTo(payload, NameLengthSize + fileName.Length);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(CacheNonceSize);
            var ciphertext = new byte[payload.Length];
            var tag = new byte[CacheTagSize];
            using (var aes = new AesGcm(SessionKey, CacheTagSize))
                aes.Encrypt(nonce, payload, ciphertext, tag);
            var envelope = new byte[CacheHeaderSize + ciphertext.Length];
            CacheMagic.CopyTo(envelope, 0);
            nonce.CopyTo(envelope, 8);
            tag.CopyTo(envelope, 8 + CacheNonceSize);
            ciphertext.CopyTo(envelope, CacheHeaderSize);
            return envelope;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }
    }

        private static bool TryOpenCache(string cachePath, out string name, out byte[] contents)
    {
        name = string.Empty;
        contents = [];
        try
        {
            var envelope = File.ReadAllBytes(cachePath);
            if (envelope.Length < CacheHeaderSize + NameLengthSize ||
                !envelope.AsSpan(0, CacheMagic.Length).SequenceEqual(CacheMagic))
                return false;
            var nonce = envelope.AsSpan(8, CacheNonceSize).ToArray();
            var tag = envelope.AsSpan(8 + CacheNonceSize, CacheTagSize).ToArray();
            var ciphertext = envelope.AsSpan(CacheHeaderSize);
            var plaintext = new byte[ciphertext.Length];
            try
            {
                using var aes = new AesGcm(SessionKey, CacheTagSize);
                aes.Decrypt(nonce, ciphertext, tag, plaintext);
            }
            catch (CryptographicException)
            {
                CryptographicOperations.ZeroMemory(plaintext);
                return false;
            }
            try
            {
                var nameLength = BitConverter.ToInt32(plaintext, 0);
                if (nameLength <= 0 || nameLength > plaintext.Length - NameLengthSize)
                    return false;
                name = Encoding.UTF8.GetString(plaintext, NameLengthSize, nameLength);
                var length = plaintext.Length - NameLengthSize - nameLength;
                contents = new byte[length];
                Array.Copy(plaintext, NameLengthSize + nameLength, contents, 0, length);
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

        public static bool TryOpen(string path, out string name, out byte[] contents)
    {
        name = string.Empty;
        contents = [];
        if (!IsEncrypted(path))
        {
            try
            {
                name = Path.GetFileName(path);
                contents = File.ReadAllBytes(path);
                return File.Exists(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
        var cache = _cacheDirectory;
        if (cache is not null)
        {
            var cachePath = CachePathFor(path);
            if (File.Exists(cachePath) && TryOpenCache(cachePath, out name, out contents))
                return true;
        }
        var password = _passwordProvider?.Invoke();
        if (password is null || password.IsEmpty || !TryRead(path, password, out name, out contents))
            return false;
        
        
        if (cache is not null)
        {
            try
            {
                Directory.CreateDirectory(cache);
                VaultFileService.WriteAtomic(CachePathFor(path), SealForCache(name, contents));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                               ArgumentException or NotSupportedException)
            {
            }
        }
        return true;
    }

        public static Stream? OpenStream(string path) =>
        TryOpen(path, out _, out var contents) ? new MemoryStream(contents, writable: false) : null;

        public static void ClearCache()
    {
        var cache = _cacheDirectory;
        if (cache is not null && Directory.Exists(cache))
        {
            try
            {
                foreach (var leftover in Directory.EnumerateFiles(cache))
                    File.Delete(leftover);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
        lock (Gate)
        {
            if (_sessionKey is not null)
                CryptographicOperations.ZeroMemory(_sessionKey);
            _sessionKey = null;
        }
    }

    private static byte[] Seal(ReadOnlySpan<byte> payload, EncryptionService.SecurePassword password,
        PasswordKdfService kdf, byte[] magic, byte[]? aad)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[payload.Length];
        var tag = new byte[TagSize];
        using var key = new KeyMaterial(kdf.DeriveEncryptionKey(password.Bytes, salt, legacyPbkdf2: false));
        using (var aes = new AesGcm(key.Bytes, TagSize))
            aes.Encrypt(nonce, payload.ToArray(), ciphertext, tag, aad);

        var envelope = new byte[HeaderSize + ciphertext.Length];
        magic.CopyTo(envelope, 0);
        salt.CopyTo(envelope, 8);
        nonce.CopyTo(envelope, 8 + SaltSize);
        tag.CopyTo(envelope, 8 + SaltSize + NonceSize);
        ciphertext.CopyTo(envelope, HeaderSize);
        return envelope;
    }

        private sealed class KeyMaterial : IDisposable
    {
        public KeyMaterial(byte[] bytes) => Bytes = bytes;

        public byte[] Bytes { get; }

        public void Dispose() => CryptographicOperations.ZeroMemory(Bytes);
    }
}
