using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace CertOwl.Services;

/// <summary>Protects DNS credential secrets at rest (see <see cref="SecretCipher"/>).</summary>
public interface ISecretCipher
{
    /// <summary>Encrypts a plaintext secret into the versioned <c>v1.</c> storage form.</summary>
    /// <param name="plaintext">The secret to protect; null/empty passes through untouched.</param>
    /// <returns>The stored-form string.</returns>
    string Encrypt(string plaintext);

    /// <summary>Decrypts a <c>v1.</c> stored value back to the plaintext secret.</summary>
    /// <param name="stored">The stored-form string; null/empty passes through untouched.</param>
    /// <returns>The plaintext secret.</returns>
    string Decrypt(string stored);

    /// <summary>True when the value already carries the <c>v1.</c> encrypted form.</summary>
    /// <param name="stored">Candidate stored value.</param>
    /// <returns>Whether the value is encrypted.</returns>
    bool IsEncrypted(string? stored);
}

/// <summary>
/// Self-contained AES-256-GCM protection for cloud credential secrets stored in the database.
/// The 32-byte data key is assembled per record from three parts: a random 8-byte prefix and a
/// random 8-byte suffix that travel with the ciphertext inside the database, plus a fixed 16-byte
/// middle segment that exists only in the deployment configuration (<c>Security__CredentialKey</c>,
/// base64). Neither the database alone nor the configuration alone can decrypt a secret; an
/// attacker needs both stores at once. The algorithm and the storage layout are public
/// (Kerckhoffs): security rests solely on the secrecy of the middle segment, so the database file
/// leaking — or the open-source code leaking — does not by itself expose any credential.
/// The 12-byte IV is not secret; storing it with the ciphertext keeps every encryption of the
/// same secret distinct and avoids the nonce-reuse class of AES-GCM failures.
/// Storage form: <c>v1.&lt;base64 prefix8&gt;.&lt;base64 suffix8&gt;.&lt;base64 iv12&gt;.&lt;base64 ciphertext+gcm tag&gt;</c>.
/// </summary>
public sealed class SecretCipher : ISecretCipher
{
    private const string Prefix = "v1.";
    private const int MiddleKeyBytes = 16;
    private const int IvBytes = 12;
    private const int TagBytes = 16;

    private readonly byte[] _middleKey;

    /// <summary>Constructor; fails fast when the middle key segment is missing or malformed.</summary>
    /// <param name="configuration">Application configuration carrying <c>Security:CredentialKey</c>.</param>
    public SecretCipher(IConfiguration configuration)
    {
        var configured = configuration["Security:CredentialKey"];
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException(
                "Security__CredentialKey is not configured. It must hold the base64 of a random 16-byte " +
                "middle key segment; see DEPLOYMENT.md for generation and injection.");
        }

        byte[] middle;
        try
        {
            middle = Convert.FromBase64String(configured.Trim());
        }
        catch (FormatException e)
        {
            throw new InvalidOperationException("Security__CredentialKey is not valid base64.", e);
        }

        if (middle.Length != MiddleKeyBytes)
        {
            throw new InvalidOperationException(
                $"Security__CredentialKey must decode to {MiddleKeyBytes} bytes, got {middle.Length}.");
        }

        _middleKey = middle;
    }

    /// <inheritdoc />
    public string Encrypt(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return plaintext;
        }

        var prefix = RandomNumberGenerator.GetBytes(8);
        var suffix = RandomNumberGenerator.GetBytes(8);
        var iv = RandomNumberGenerator.GetBytes(IvBytes);
        var key = AssembleKey(prefix, suffix);

        var plain = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagBytes];
        using (var aes = new AesGcm(key))
        {
            aes.Encrypt(iv, plain, cipher, tag);
        }

        var payload = new byte[cipher.Length + tag.Length];
        Buffer.BlockCopy(cipher, 0, payload, 0, cipher.Length);
        Buffer.BlockCopy(tag, 0, payload, cipher.Length, tag.Length);

        return Prefix
            + Convert.ToBase64String(prefix) + "."
            + Convert.ToBase64String(suffix) + "."
            + Convert.ToBase64String(iv) + "."
            + Convert.ToBase64String(payload);
    }

    /// <inheritdoc />
    public string Decrypt(string stored)
    {
        if (string.IsNullOrEmpty(stored))
        {
            return stored;
        }

        if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Stored credential is not in the v1. encrypted form.");
        }

        var parts = stored.Split('.');
        if (parts.Length != 5)
        {
            throw new InvalidOperationException("Malformed encrypted credential: expected 5 dot-separated segments.");
        }

        byte[] prefix, suffix, iv, payload;
        try
        {
            prefix = Convert.FromBase64String(parts[1]);
            suffix = Convert.FromBase64String(parts[2]);
            iv = Convert.FromBase64String(parts[3]);
            payload = Convert.FromBase64String(parts[4]);
        }
        catch (FormatException e)
        {
            throw new InvalidOperationException("Malformed encrypted credential: a segment is not valid base64.", e);
        }

        if (prefix.Length != 8 || suffix.Length != 8 || iv.Length != IvBytes || payload.Length < TagBytes)
        {
            throw new InvalidOperationException("Malformed encrypted credential: unexpected segment sizes.");
        }

        var key = AssembleKey(prefix, suffix);
        var cipher = payload[..(payload.Length - TagBytes)];
        var tag = payload[(payload.Length - TagBytes)..];
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(key))
        {
            try
            {
                aes.Decrypt(iv, cipher, tag, plain);
            }
            catch (CryptographicException e)
            {
                throw new InvalidOperationException(
                    "Credential decryption failed: wrong key material or tampered data.", e);
            }
        }

        return Encoding.UTF8.GetString(plain);
    }

    /// <inheritdoc />
    public bool IsEncrypted(string? stored) =>
        !string.IsNullOrEmpty(stored) && stored!.StartsWith(Prefix, StringComparison.Ordinal);

    private byte[] AssembleKey(byte[] prefix, byte[] suffix)
    {
        var key = new byte[32];
        Buffer.BlockCopy(prefix, 0, key, 0, 8);
        Buffer.BlockCopy(_middleKey, 0, key, 8, MiddleKeyBytes);
        Buffer.BlockCopy(suffix, 0, key, 24, 8);
        return key;
    }
}
