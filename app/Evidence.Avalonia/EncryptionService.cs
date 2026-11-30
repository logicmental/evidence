using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Evidence;

internal sealed class EncryptionService
{
    private readonly PasswordKdfService _passwordKdf;
    private static readonly byte[] CurrentMagic = Encoding.ASCII.GetBytes("EVNOTE02");
    private static readonly byte[] LegacyMagic = Encoding.ASCII.GetBytes("EVNOTE01");
    
    private static readonly byte[] NoteMagic = Encoding.ASCII.GetBytes("EVNOTE03");
    
    private static readonly byte[] BoundNoteMagic = Encoding.ASCII.GetBytes("EVNOTE04");
    private static readonly byte[] BoundTextMagic = Encoding.ASCII.GetBytes("EVNOTE05");
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 8 + SaltSize + NonceSize + TagSize;

    public EncryptionService(PasswordKdfService passwordKdf) => _passwordKdf = passwordKdf;

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, SecurePassword password) =>
        EncryptEnvelope(plaintext, password, CurrentMagic);

        public byte[] Encrypt(ReadOnlySpan<byte> plaintext, SecurePassword password, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        return EncryptEnvelope(plaintext, password, BoundTextMagic, Aad(fileName));
    }

        public byte[] EncryptNote(EncryptedNotePayload payload, SecurePassword password,
        string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload);
        try
        {
            return fileName is null
                ? EncryptEnvelope(json, password, NoteMagic)
                : EncryptEnvelope(json, password, BoundNoteMagic, Aad(fileName));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }
    }

    private static byte[] Aad(string fileName) =>
        Encoding.UTF8.GetBytes(fileName.Replace('\\', '/'));

    private byte[] EncryptEnvelope(ReadOnlySpan<byte> plaintext, SecurePassword password,
        byte[] magic, byte[]? aad = null)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (password.IsEmpty)
            throw new ArgumentException("The password cannot be empty.", nameof(password));
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        using var key = new LockedSecret(_passwordKdf.DeriveEncryptionKey(password.Bytes, salt,
            legacyPbkdf2: false));
        using var aes = new AesGcm(key.Bytes, TagSize);
        aes.Encrypt(nonce, plaintext.ToArray(), ciphertext, tag, aad);

        var envelope = new byte[HeaderSize + ciphertext.Length];
        magic.CopyTo(envelope, 0);
        salt.CopyTo(envelope, 8);
        nonce.CopyTo(envelope, 8 + SaltSize);
        tag.CopyTo(envelope, 8 + SaltSize + NonceSize);
        ciphertext.CopyTo(envelope, HeaderSize);
        return envelope;
    }

    public bool TryDecrypt(ReadOnlySpan<byte> envelope, SecurePassword password,
        out byte[] plaintext, string? fileName = null)
    {
        plaintext = [];
        
        if (HasMagic(envelope, NoteMagic) || HasMagic(envelope, BoundNoteMagic))
            return false;
        if (HasMagic(envelope, BoundTextMagic))
            return fileName is not null &&
                   TryDecryptEnvelope(envelope, password, BoundTextMagic, Aad(fileName), out plaintext);
        return TryDecryptEnvelope(envelope, password, CurrentMagic, null, out plaintext);
    }

        public bool TryDecryptNote(ReadOnlySpan<byte> envelope, SecurePassword password,
        out EncryptedNotePayload? payload, string? fileName = null)
    {
        payload = null;
        var bound = HasMagic(envelope, BoundNoteMagic);
        if (bound && fileName is null)
            return false;
        var magic = bound ? BoundNoteMagic : NoteMagic;
        var aad = bound ? Aad(fileName!) : null;
        if (!TryDecryptEnvelope(envelope, password, magic, aad, out var json))
            return false;
        try
        {
            payload = System.Text.Json.JsonSerializer.Deserialize<EncryptedNotePayload>(json,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return payload is not null;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }
    }

    private static bool HasMagic(ReadOnlySpan<byte> envelope, byte[] magic) =>
        envelope.Length >= magic.Length && envelope[..magic.Length].SequenceEqual(magic);

    private bool TryDecryptEnvelope(ReadOnlySpan<byte> envelope, SecurePassword password,
        byte[] magic, byte[]? aad, out byte[] plaintext)
    {
        plaintext = [];
        ArgumentNullException.ThrowIfNull(password);
        var legacyPbkdf2 = envelope.Length >= LegacyMagic.Length &&
                           envelope[..LegacyMagic.Length].SequenceEqual(LegacyMagic);
        if (password.IsEmpty || envelope.Length < HeaderSize ||
            !legacyPbkdf2 && !envelope[..magic.Length].SequenceEqual(magic))
            return false;

        var salt = envelope.Slice(8, SaltSize);
        var nonce = envelope.Slice(8 + SaltSize, NonceSize);
        var tag = envelope.Slice(8 + SaltSize + NonceSize, TagSize);
        var ciphertext = envelope[HeaderSize..];
        using var key = new LockedSecret(_passwordKdf.DeriveEncryptionKey(password.Bytes, salt,
            legacyPbkdf2));
        var decrypted = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key.Bytes, TagSize);
            aes.Decrypt(nonce.ToArray(), ciphertext.ToArray(), tag.ToArray(), decrypted, aad);
            plaintext = decrypted;
            return true;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(decrypted);
            return false;
        }
    }

    internal sealed class SecurePassword : IDisposable
    {
        private LockedSecret? _secret;

        public SecurePassword(string value)
        {
            ArgumentNullException.ThrowIfNull(value);
            var bytes = Encoding.UTF8.GetBytes(value);
            _secret = bytes.Length == 0 ? null : new LockedSecret(bytes);
            if (bytes.Length == 0)
                CryptographicOperations.ZeroMemory(bytes);
        }

        private SecurePassword(ReadOnlySpan<byte> value)
        {
            var bytes = value.ToArray();
            _secret = bytes.Length == 0 ? null : new LockedSecret(bytes);
            if (bytes.Length == 0)
                CryptographicOperations.ZeroMemory(bytes);
        }

        public bool IsEmpty => Bytes.IsEmpty;

        internal ReadOnlySpan<byte> Bytes =>
            _secret is { } secret ? secret.Bytes : ReadOnlySpan<byte>.Empty;

        public SecurePassword Clone() => new(Bytes);

        public bool Matches(SecurePassword other)
        {
            ArgumentNullException.ThrowIfNull(other);
            return Bytes.Length == other.Bytes.Length &&
                   CryptographicOperations.FixedTimeEquals(Bytes, other.Bytes);
        }

        public void Dispose()
        {
            _secret?.Dispose();
            _secret = null;
        }
    }

    private sealed class LockedSecret : IDisposable
    {
        private readonly GCHandle _pin;
        private readonly IntPtr _address;
        private bool _locked;

        public LockedSecret(byte[] bytes)
        {
            Bytes = bytes;
            _pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            _address = _pin.AddrOfPinnedObject();
            _locked = OperatingSystem.IsWindows()
                ? VirtualLock(_address, (nuint)bytes.Length)
                : MLock(_address, (nuint)bytes.Length) == 0;
            if (!_locked)
            {
                var error = Marshal.GetLastPInvokeError();
                _pin.Free();
                CryptographicOperations.ZeroMemory(bytes);
                throw new CryptographicException($"Could not lock sensitive memory (error {error}).");
            }
        }

        public byte[] Bytes { get; }

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(Bytes);
            if (_locked)
            {
                if (OperatingSystem.IsWindows())
                    VirtualUnlock(_address, (nuint)Bytes.Length);
                else
                    MUnlock(_address, (nuint)Bytes.Length);
                _locked = false;
            }
            if (_pin.IsAllocated)
                _pin.Free();
        }

        [DllImport("libc", EntryPoint = "mlock", SetLastError = true)]
        private static extern int MLock(IntPtr address, nuint length);

        [DllImport("libc", EntryPoint = "munlock", SetLastError = true)]
        private static extern int MUnlock(IntPtr address, nuint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool VirtualLock(IntPtr address, nuint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool VirtualUnlock(IntPtr address, nuint length);
    }
}
