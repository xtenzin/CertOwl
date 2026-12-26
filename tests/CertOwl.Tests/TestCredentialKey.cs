using System;
using CertOwl.Services;
using Microsoft.Extensions.Configuration;

namespace CertOwl.Tests;

/// <summary>
/// Shared test credential key material. <see cref="Base64"/> decodes to the fixed 16 bytes
/// 0x00..0x0F — obviously test-only, never a real secret. Production keys come from the
/// Security__CredentialKey environment variable and are generated per deployment.
/// </summary>
public static class TestCredentialKey
{
    /// <summary>Base64 of the fixed 16-byte test middle key segment.</summary>
    public const string Base64 = "AAECAwQFBgcICQoLDA0ODw==";

    /// <summary>A <see cref="SecretCipher"/> bound to <see cref="Base64"/>, shared by all tests.</summary>
    public static SecretCipher Cipher { get; } = new(Build());

    private static IConfiguration Build() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string>
            {
                ["Security:CredentialKey"] = Base64
            })
            .Build();
}
