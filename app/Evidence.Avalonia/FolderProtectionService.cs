using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Evidence;

internal sealed class FolderProtectionService
{
    private readonly string _path;
    private readonly PasswordKdfService _passwordKdf;
    private readonly Dictionary<string, FolderProtection> _protections;

    public FolderProtectionService(VaultContext context, PasswordKdfService passwordKdf)
    {
        _path = Path.Combine(context.Root, ".evidence", "folders.json");
        _passwordKdf = passwordKdf;
        _protections = Load();
    }

    public string? FindProtectedFolder(string relativePath)
    {
        var path = relativePath.Replace('\\', '/').Trim('/');
        return _protections.Keys
            .Where(folder => path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
                             path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(folder => folder.Length)
            .FirstOrDefault();
    }

    public void SetFolderPassword(string relativePath, EncryptionService.SecurePassword password)
    {
        var folder = relativePath.Replace('\\', '/').Trim('/');
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = _passwordKdf.DeriveArgon2Id(password.Bytes, salt, 32);
        try
        {
            _protections[folder] = new FolderProtection(Convert.ToBase64String(salt),
                Convert.ToBase64String(hash), PasswordKdfService.Argon2IdAlgorithm,
                PasswordKdfService.Argon2MemorySizeKiB, PasswordKdfService.Argon2Iterations,
                PasswordKdfService.Argon2DegreeOfParallelism);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(hash);
        }
        Save();
    }

    public bool VerifyFolderPassword(string relativePath, EncryptionService.SecurePassword password)
    {
        var folder = relativePath.Replace('\\', '/').Trim('/');
        if (!_protections.TryGetValue(folder, out var protection) || password.IsEmpty)
            return false;
        try
        {
            var salt = Convert.FromBase64String(protection.Salt);
            var expected = Convert.FromBase64String(protection.PasswordHash);
            if (expected.Length is < 16 or > 64)
                return false;
            var isLegacy = protection.Algorithm is null;
            var actual = protection.Algorithm is null
                ? _passwordKdf.DeriveLegacyFolderVerifier(password.Bytes, salt, expected.Length)
                : protection.Algorithm == PasswordKdfService.Argon2IdAlgorithm
                    ? _passwordKdf.DeriveArgon2Id(password.Bytes, salt, expected.Length,
                        protection.MemorySizeKiB ?? PasswordKdfService.Argon2MemorySizeKiB,
                        protection.Iterations ?? PasswordKdfService.Argon2Iterations,
                        protection.DegreeOfParallelism ?? PasswordKdfService.Argon2DegreeOfParallelism)
                    : [];
            try
            {
                var verified = actual.Length == expected.Length &&
                               CryptographicOperations.FixedTimeEquals(actual, expected);
                if (verified && isLegacy)
                    SetFolderPassword(folder, password);
                return verified;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(actual);
            }
        }
        catch (FormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private Dictionary<string, FolderProtection> Load()
    {
        if (!File.Exists(_path))
            return new Dictionary<string, FolderProtection>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, FolderProtection>>(
                File.ReadAllText(_path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return loaded is null
                ? new Dictionary<string, FolderProtection>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, FolderProtection>(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, FolderProtection>(StringComparer.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return new Dictionary<string, FolderProtection>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void Save() =>
        VaultFileService.WriteAtomic(_path, JsonSerializer.SerializeToUtf8Bytes(_protections,
            new JsonSerializerOptions { WriteIndented = true }));

    private sealed record FolderProtection(string Salt, string PasswordHash, string? Algorithm = null,
        int? MemorySizeKiB = null, int? Iterations = null, int? DegreeOfParallelism = null);
}
