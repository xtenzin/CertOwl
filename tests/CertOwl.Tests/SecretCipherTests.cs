using System;
using System.IO;
using System.Security.Cryptography;
using CertOwl.Core.Models;
using CertOwl.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CertOwl.Tests;

/// <summary>Unit tests for the self-contained AES-256-GCM credential cipher (SecretCipher).</summary>
public class SecretCipherTests
{
    private static string MiddleKeyB64 => Convert.ToBase64String(new byte[]
    {
        1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16
    });

    private static SecretCipher BuildCipher()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string>
            {
                ["Security:CredentialKey"] = MiddleKeyB64
            })
            .Build();
        return new SecretCipher(config);
    }

    private static SecretCipher BuildCipherWithKey(string keyB64)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string>
            {
                ["Security:CredentialKey"] = keyB64
            })
            .Build();
        return new SecretCipher(config);
    }

    [Fact]
    public void Roundtrip_PreservesPlaintext()
    {
        var cipher = BuildCipher();
        var plain = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";
        var stored = cipher.Encrypt(plain);
        Assert.StartsWith("v1.", stored);
        Assert.Equal(plain, cipher.Decrypt(stored));
        Assert.True(cipher.IsEncrypted(stored));
        Assert.False(cipher.IsEncrypted(plain));
    }

    [Fact]
    public void Roundtrip_HandlesUnicodeAndLongSecrets()
    {
        var cipher = BuildCipher();
        var plain = new string('密', 500);
        Assert.Equal(plain, cipher.Decrypt(cipher.Encrypt(plain)));
    }

    [Fact]
    public void Encrypt_IsNonDeterministic_TwoEncryptionsOfSameSecretDiffer()
    {
        var cipher = BuildCipher();
        var a = cipher.Encrypt("same-secret");
        var b = cipher.Encrypt("same-secret");
        Assert.NotEqual(a, b);
        Assert.Equal("same-secret", cipher.Decrypt(a));
        Assert.Equal("same-secret", cipher.Decrypt(b));
    }

    [Fact]
    public void Encrypt_EmptyAndNullPassThrough()
    {
        var cipher = BuildCipher();
        Assert.Equal(string.Empty, cipher.Encrypt(string.Empty));
        Assert.Equal(string.Empty, cipher.Decrypt(string.Empty));
        Assert.False(cipher.IsEncrypted(null));
    }

    [Fact]
    public void Decrypt_WithDifferentMiddleKey_Fails()
    {
        var cipher = BuildCipher();
        var stored = cipher.Encrypt("secret-value");
        var otherKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var other = BuildCipherWithKey(otherKey);
        Assert.Throws<InvalidOperationException>(() => other.Decrypt(stored));
    }

    [Fact]
    public void Decrypt_WithTamperedPayload_Fails()
    {
        var cipher = BuildCipher();
        var stored = cipher.Encrypt("secret-value");
        var parts = stored.Split('.');
        var payload = Convert.FromBase64String(parts[4]);
        payload[0] ^= 0xFF;
        parts[4] = Convert.ToBase64String(payload);
        var tampered = string.Join(".", parts);
        Assert.Throws<InvalidOperationException>(() => cipher.Decrypt(tampered));
    }

    [Fact]
    public void Decrypt_WithWrongSegmentSizes_Fails()
    {
        var cipher = BuildCipher();
        Assert.Throws<InvalidOperationException>(() => cipher.Decrypt("v1.YWJj.YWJj.YWJj.YWJj")); // all segments 3 bytes
        Assert.Throws<InvalidOperationException>(() => cipher.Decrypt("v1.YWJj.YWJj")); // too few segments
        Assert.Throws<InvalidOperationException>(() => cipher.Decrypt("v1.!!!.YWJj.YWJj.YWJj")); // bad base64
    }

    [Fact]
    public void Decrypt_WithLegacyPlaintext_Fails()
    {
        var cipher = BuildCipher();
        Assert.Throws<InvalidOperationException>(() => cipher.Decrypt("plaintext-secret"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-base64!!")]
    [InlineData("YWJjZA==")] // 4 bytes
    public void Constructor_WithBadOrMissingKey_Fails(string key)
    {
        Assert.Throws<InvalidOperationException>(() => BuildCipherWithKey(key));
    }
}
