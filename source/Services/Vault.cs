using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OSRSLauncher.Services;

/// <summary>On-disk vault envelope. Everything secret is inside Payload.</summary>
public sealed class VaultEnvelope
{
    public int Version { get; set; } = 1;
    public string Kdf { get; set; } = "PBKDF2-SHA512";
    public int Iterations { get; set; }
    public string Salt { get; set; } = "";

    /// <summary>The random data key, sealed with the password-derived key (nonce | ciphertext | tag).</summary>
    public string WrappedKey { get; set; } = "";

    /// <summary>The AppData JSON, sealed with the data key (nonce | ciphertext | tag).</summary>
    public string Payload { get; set; } = "";
}

[JsonSerializable(typeof(VaultEnvelope))]
internal partial class VaultJsonContext : JsonSerializerContext;

public sealed class WrongPasswordException() : Exception("Wrong password.");

/// <summary>
/// Master-password vault, fully on device:
///   password --PBKDF2-SHA512--> key-encryption key (KEK)
///   KEK --AES-256-GCM--> wraps a random 256-bit data key (DEK)
///   DEK --AES-256-GCM--> encrypts all accounts and settings
/// The whole file is then also DPAPI-protected, so it is useless off this Windows user account.
/// Changing the password only re-wraps the DEK.
/// </summary>
public sealed class Vault
{
    private const int CurrentIterations = 210_000; // OWASP recommendation for PBKDF2-HMAC-SHA512
    private const int SaltSize = 16;
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private static readonly byte[] KeyAad = Encoding.UTF8.GetBytes("OSRSLauncher.vault.v1.key");
    private static readonly byte[] PayloadAad = Encoding.UTF8.GetBytes("OSRSLauncher.vault.v1.payload");

    public static string VaultFile => Path.Combine(AppStore.DataDirectory, "vault.dat");
    public static bool Exists => File.Exists(VaultFile);

    private VaultEnvelope _envelope;
    private byte[]? _dataKey;

    public AppData Data { get; private set; }
    public bool IsLocked => _dataKey == null;

    private Vault(VaultEnvelope envelope, byte[] dataKey, AppData data)
    {
        _envelope = envelope;
        _dataKey = dataKey;
        Data = data;
    }

    /// <summary>Creates a new vault with the given password and initial contents, and writes it to disk.</summary>
    public static Vault Create(string password, AppData initial)
    {
        var dataKey = RandomNumberGenerator.GetBytes(KeySize);
        var vault = new Vault(WrapKey(password, dataKey), dataKey, initial);
        vault.Save();
        return vault;
    }

    /// <summary>Opens the vault on disk. Throws <see cref="WrongPasswordException"/> if the password is wrong.</summary>
    public static Vault Unlock(string password)
    {
        var envelope = ReadEnvelope();
        var dataKey = UnwrapKey(password, envelope);
        try
        {
            var json = Open(dataKey, Convert.FromBase64String(envelope.Payload), PayloadAad);
            var data = JsonSerializer.Deserialize(json, AppDataJsonContext.Default.AppData) ?? new AppData();
            CryptographicOperations.ZeroMemory(json);
            return new Vault(envelope, dataKey, data);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(dataKey);
            throw;
        }
    }

    public void Save()
    {
        var key = _dataKey ?? throw new InvalidOperationException("Vault is locked.");
        var json = JsonSerializer.SerializeToUtf8Bytes(Data, AppDataJsonContext.Default.AppData);
        _envelope.Payload = Convert.ToBase64String(Seal(key, json, PayloadAad));
        CryptographicOperations.ZeroMemory(json);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(_envelope, VaultJsonContext.Default.VaultEnvelope);
        Directory.CreateDirectory(AppStore.DataDirectory);
        var temp = VaultFile + ".tmp";
        File.WriteAllBytes(temp, Dpapi.Protect(bytes));
        File.Move(temp, VaultFile, overwrite: true);
    }

    public bool VerifyPassword(string password)
    {
        try
        {
            CryptographicOperations.ZeroMemory(UnwrapKey(password, _envelope));
            return true;
        }
        catch (WrongPasswordException) { return false; }
    }

    /// <summary>Re-wraps the data key under a new password (new salt, current iteration count).</summary>
    public void ChangePassword(string newPassword)
    {
        var key = _dataKey ?? throw new InvalidOperationException("Vault is locked.");
        var wrapped = WrapKey(newPassword, key);
        wrapped.Payload = _envelope.Payload;
        _envelope = wrapped;
        Save();
    }

    /// <summary>Wipes the data key and drops the decrypted contents.</summary>
    public void Lock()
    {
        if (_dataKey != null) CryptographicOperations.ZeroMemory(_dataKey);
        _dataKey = null;
        Data = new AppData();
    }

    /// <summary>Deletes the vault file. Used when the password is forgotten.</summary>
    public static void Delete()
    {
        if (File.Exists(VaultFile)) File.Delete(VaultFile);
    }

    // ---- Crypto helpers -------------------------------------------------------------------

    private static VaultEnvelope WrapKey(string password, byte[] dataKey)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var kek = DeriveKey(password, salt, CurrentIterations);
        try
        {
            return new VaultEnvelope
            {
                Iterations = CurrentIterations,
                Salt = Convert.ToBase64String(salt),
                WrappedKey = Convert.ToBase64String(Seal(kek, dataKey, KeyAad)),
            };
        }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    private static byte[] UnwrapKey(string password, VaultEnvelope envelope)
    {
        if (envelope.Kdf != "PBKDF2-SHA512")
            throw new InvalidDataException($"Unsupported key derivation '{envelope.Kdf}'.");
        var kek = DeriveKey(password, Convert.FromBase64String(envelope.Salt), envelope.Iterations);
        try
        {
            return Open(kek, Convert.FromBase64String(envelope.WrappedKey), KeyAad);
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new WrongPasswordException();
        }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    private static byte[] DeriveKey(string password, byte[] salt, int iterations)
    {
        var pwBytes = Encoding.UTF8.GetBytes(password);
        try { return Rfc2898DeriveBytes.Pbkdf2(pwBytes, salt, iterations, HashAlgorithmName.SHA512, KeySize); }
        finally { CryptographicOperations.ZeroMemory(pwBytes); }
    }

    /// <summary>AES-256-GCM. Output: nonce | ciphertext | tag.</summary>
    private static byte[] Seal(byte[] key, byte[] plaintext, byte[] aad)
    {
        var output = new byte[NonceSize + plaintext.Length + TagSize];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, output.AsSpan(NonceSize, plaintext.Length),
            output.AsSpan(NonceSize + plaintext.Length, TagSize), aad);
        return output;
    }

    private static byte[] Open(byte[] key, byte[] sealedData, byte[] aad)
    {
        if (sealedData.Length < NonceSize + TagSize) throw new InvalidDataException("Vault data is truncated.");
        var plaintext = new byte[sealedData.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(sealedData.AsSpan(0, NonceSize), sealedData.AsSpan(NonceSize, plaintext.Length),
            sealedData.AsSpan(NonceSize + plaintext.Length, TagSize), plaintext, aad);
        return plaintext;
    }

    private static VaultEnvelope ReadEnvelope()
    {
        byte[] raw;
        try
        {
            raw = Dpapi.Unprotect(File.ReadAllBytes(VaultFile));
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidDataException(
                "This vault can't be opened by the current Windows user (it was created by another user or on another PC).", ex);
        }
        return JsonSerializer.Deserialize(raw, VaultJsonContext.Default.VaultEnvelope)
               ?? throw new InvalidDataException("Vault file is empty.");
    }
}
