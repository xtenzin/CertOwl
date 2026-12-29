using CertOwl.CertsIssuers.LetsEncrypt;

namespace CertOwl.CertsIssuers.LetsEncrypt.Tests;

/// <summary>ACME DNS-01 helpers (moved out of the orchestration layer, R21): the protocol details live inside the issuer library.</summary>
public class AcmeDns01Tests
{
    [Fact]
    public void GetTxtValue_KnownVector()
    {
        Assert.Equal("ungWv48Bz-pBQUDeXa4iI7ADYaOWF3qctBD_YfIAFa0", AcmeDns01.GetTxtValue("abc"));
    }

    [Fact]
    public void GetTxtRecordName_StripsWildcardPrefix()
    {
        Assert.Equal("_acme-challenge.example.com", AcmeDns01.GetTxtRecordName("*.example.com"));
        Assert.Equal("_acme-challenge.example.com", AcmeDns01.GetTxtRecordName("example.com"));
    }
}
