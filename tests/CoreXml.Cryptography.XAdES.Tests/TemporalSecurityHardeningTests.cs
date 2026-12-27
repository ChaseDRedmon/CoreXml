using System.Text;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.XAdES.Tests;

public sealed class TemporalSecurityHardeningTests
{
    [TestCase("")]
    [TestCase("23:59:59")]
    [TestCase("14:00:00Z")]
    [TestCase("2026-06-15T12:00:00")]
    [TestCase("2026-06-15T12:00:00z")]
    [TestCase("2026-06-15T24:01:00Z")]
    [TestCase("2026-06-15T12:60:00Z")]
    [TestCase("2025-02-29T12:00:00Z")]
    [TestCase("2026-06-15T12:00:00+14:01")]
    [TestCase("2026-06-15T12:00:00+00:60")]
    [TestCase("2026-06-15T12:00:00Z<x/>")]
    public async Task Xades_MalformedOrChildElementSigningTime_FailsClosed(string badSigningTime)
    {
        using var pki = new SyntheticPki();
        var creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var trust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        byte[] payload = "<Doc xmlns=\"urn:example:xades\">hello</Doc>"u8.ToArray();

        byte[] signed = await XadesSigner.SignAsync(payload, creds, new XadesSigningOptions
        {
            Packaging = XadesPackaging.Enveloped,
            SigningTimeUtc = pki.BaseTimeUtc,
        });

        string xml = Encoding.UTF8.GetString(signed);
        int openStart = xml.IndexOf("<xades:SigningTime>", StringComparison.Ordinal);
        (openStart >= 0).ShouldBeTrue();
        int contentStart = openStart + "<xades:SigningTime>".Length;
        int closeStart = xml.IndexOf("</xades:SigningTime>", contentStart, StringComparison.Ordinal);
        (closeStart >= contentStart).ShouldBeTrue();
        string mutated = xml[..contentStart] + badSigningTime + xml[closeStart..];

        // Re-sign the mutated SignedProperties digest? Wait: SigningTime check runs BEFORE SignedProperties digest check!
        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(mutated), trust));
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        ex.FailureCode.ShouldBe("CXML_XADES_INVALID_SIGNING_TIME");
    }
}
