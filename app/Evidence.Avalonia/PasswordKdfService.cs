using System;
using System.Security.Cryptography;
using Konscious.Security.Cryptography;

namespace Evidence;

internal sealed class PasswordKdfService
{
    internal const string Argon2IdAlgorithm = "argon2id";
    internal const int Argon2MemorySizeKiB = 65_536;
    internal const int Argon2Iterations = 3;
    internal const int Argon2DegreeOfParallelism = 2;
    private const int LegacyPbkdf2Iterations = 310_000;

    public PasswordKdfService()
    {
    }

    public byte[] DeriveEncryptionKey(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt,
        bool legacyPbkdf2)
    {
        if (legacyPbkdf2)
            return Rfc2898DeriveBytes.Pbkdf2(password, salt, LegacyPbkdf2Iterations,
                HashAlgorithmName.SHA256, 32);

        return DeriveArgon2Id(password, salt, 32, Argon2MemorySizeKiB,
            Argon2Iterations, Argon2DegreeOfParallelism);
    }

    public byte[] DeriveArgon2Id(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt,
        int outputLength, int memorySizeKiB = Argon2MemorySizeKiB,
        int iterations = Argon2Iterations, int degreeOfParallelism = Argon2DegreeOfParallelism)
    {
        if (outputLength <= 0)
            throw new ArgumentOutOfRangeException(nameof(outputLength));
        if (memorySizeKiB is < 8_192 or > 262_144)
            throw new ArgumentOutOfRangeException(nameof(memorySizeKiB));
        if (iterations is < 1 or > 10)
            throw new ArgumentOutOfRangeException(nameof(iterations));
        if (degreeOfParallelism is < 1 or > 8)
            throw new ArgumentOutOfRangeException(nameof(degreeOfParallelism));
        if (salt.Length < 16)
            throw new ArgumentException("The salt must contain at least 16 bytes.", nameof(salt));

        var passwordCopy = password.ToArray();
        try
        {
            using var argon2 = new Argon2id(passwordCopy)
            {
                Salt = salt.ToArray(),
                MemorySize = memorySizeKiB,
                Iterations = iterations,
                DegreeOfParallelism = degreeOfParallelism
            };
            return argon2.GetBytes(outputLength);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordCopy);
        }
    }

    public byte[] DeriveLegacyFolderVerifier(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt,
        int outputLength) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, LegacyPbkdf2Iterations,
            HashAlgorithmName.SHA256, outputLength);
}
