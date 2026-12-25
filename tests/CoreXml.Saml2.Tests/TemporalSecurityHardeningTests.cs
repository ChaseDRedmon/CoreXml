using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Saml2;
using Xunit;

namespace CoreXml.Saml2.Tests;

public sealed class TemporalSecurityHardeningTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("23:59:59")]
    [InlineData("14:00:00Z")]
    [InlineData("2026-12-25")]
    [InlineData("12/25/2026 1:00 PM")]
    [InlineData("2026-06-15T12:00:00")]
    [InlineData("2026-06-15T12:00:00+00:00")]
    [InlineData("2026-06-15T12:00:00+02:00")]
    [InlineData("2026-06-15T12:00:00z")]
    [InlineData("2026-06-15T12:00:00.Z")]
    [InlineData("2026-06-15T24:01:00Z")]
    [InlineData("2026-06-15T24:00:01Z")]
    [InlineData("2026-06-15T24:00:00.00000001Z")]
    [InlineData("2026-06-15T12:60:00Z")]
    [InlineData("2026-06-15T12:34:60Z")]
    [InlineData("2025-02-29T12:00:00Z")]
    [InlineData("9999-12-31T24:00:00Z")]
    [InlineData("9999-12-31T24:00:00.000Z")]
    public void Saml2_StrictUtcTimestamp_RejectsMalformedOrNonUtcInstants(string badInstant)
    {
        Saml2Exception ex = Assert.Throws<Saml2Exception>(() => Saml2ProtocolSerializer.ParseInstant(badInstant));
        Assert.Equal(Saml2FailureKind.InvalidInput, ex.FailureKind);
        Assert.Equal("CXML_SAML2_INVALID_TIMESTAMP", ex.FailureCode);
    }

    [Fact]
    public void Saml2_OptionalTimestamp_RejectsExplicitEmptyString_AndAcceptsNull()
    {
        Assert.Null(Saml2ProtocolSerializer.ParseOptionalInstant(null));

        Saml2Exception ex = Assert.Throws<Saml2Exception>(() => Saml2ProtocolSerializer.ParseOptionalInstant(""));
        Assert.Equal(Saml2FailureKind.InvalidInput, ex.FailureKind);
        Assert.Equal("CXML_SAML2_INVALID_TIMESTAMP", ex.FailureCode);

        string assertionXml = $"""
            <saml:Assertion xmlns:saml="{Saml2Constants.AssertionNamespace}" ID="_empty_noa" Version="2.0" IssueInstant="2026-06-15T12:00:00Z">
              <saml:Issuer>https://idp.example.invalid</saml:Issuer>
              <saml:Conditions NotBefore="2026-06-15T11:59:00Z" NotOnOrAfter=""/>
            </saml:Assertion>
            """;
        Saml2Exception parseEx = Assert.Throws<Saml2Exception>(() =>
            Saml2ProtocolSerializer.ReadAssertion(Encoding.UTF8.GetBytes(assertionXml)));
        Assert.Equal("CXML_SAML2_INVALID_TIMESTAMP", parseEx.FailureCode);

        string metadataXml = $"""
            <md:EntityDescriptor xmlns:md="{Saml2Constants.MetadataNamespace}" entityID="https://idp.example.invalid" validUntil="">
              <md:IDPSSODescriptor protocolSupportEnumeration="{Saml2Constants.ProtocolNamespace}">
                <md:SingleSignOnService Binding="{Saml2Constants.HttpPostBinding}" Location="https://idp.example.invalid/sso"/>
              </md:IDPSSODescriptor>
            </md:EntityDescriptor>
            """;
        Saml2Exception metaEx = Assert.Throws<Saml2Exception>(() =>
            Saml2MetadataReader.ReadEntityDescriptor(Encoding.UTF8.GetBytes(metadataXml)));
        Assert.Equal("CXML_SAML2_INVALID_TIMESTAMP", metaEx.FailureCode);
    }

    [Fact]
    public void Saml2_StrictUtcTimestamp_AcceptsValidMidnight24AndXmlWhitespaceAndFractions()
    {
        Assert.Equal(new DateTimeOffset(2026, 6, 16, 0, 0, 0, TimeSpan.Zero), Saml2ProtocolSerializer.ParseInstant(" \t2026-06-15T24:00:00Z\r\n"));
        Assert.Equal(new DateTimeOffset(2026, 6, 16, 0, 0, 0, TimeSpan.Zero), Saml2ProtocolSerializer.ParseInstant("2026-06-15T24:00:00.000Z"));
        Assert.Equal(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero).AddTicks(1234567), Saml2ProtocolSerializer.ParseInstant("2026-06-15T12:00:00.123456789Z"));
        Assert.Equal(DateTimeOffset.MaxValue, Saml2ProtocolSerializer.ParseInstant("9999-12-31T23:59:59.9999999Z"));
    }

    [Fact]
    public void Saml2_SignedAssertion_RejectsEqualOrInvertedWindows_AndExpiredSessionNotOnOrAfter()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var opts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(BaseTime), ClockSkew = TimeSpan.FromMinutes(1) };

        // Conditions NotBefore == NotOnOrAfter
        var eqCond = new Saml2Assertion(
            "_eq_cond", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
            Conditions: new Saml2Conditions(BaseTime, BaseTime));
        byte[] signedEqCond = Saml2ProtocolVerifier.SignAssertion(Saml2ProtocolSerializer.WriteAssertion(eqCond), XmlSigningCredentials.FromCertificate(cert));
        Saml2Exception eqEx = Assert.Throws<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(signedEqCond, trust, opts));
        Assert.Equal(Saml2FailureKind.ValidityWindowFailed, eqEx.FailureKind);

        // SubjectConfirmationData NotBefore == NotOnOrAfter
        var eqSc = new Saml2Assertion(
            "_eq_sc", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
            Subject: new Saml2Subject(
                new Saml2NameId("alice@example.invalid"),
                [new Saml2SubjectConfirmation(
                    Saml2Constants.SubjectConfirmationMethodBearer,
                    new Saml2SubjectConfirmationData(NotBefore: BaseTime, NotOnOrAfter: BaseTime))]),
            Conditions: new Saml2Conditions(BaseTime.AddMinutes(-1), BaseTime.AddMinutes(5)));
        byte[] signedEqSc = Saml2ProtocolVerifier.SignAssertion(Saml2ProtocolSerializer.WriteAssertion(eqSc), XmlSigningCredentials.FromCertificate(cert));
        Saml2Exception eqScEx = Assert.Throws<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(signedEqSc, trust, opts));
        Assert.Equal(Saml2FailureKind.ValidityWindowFailed, eqScEx.FailureKind);

        // Expired AuthnStatement/@SessionNotOnOrAfter (past skew)
        var expiredSession = new Saml2Assertion(
            "_exp_sess", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
            Conditions: new Saml2Conditions(BaseTime.AddMinutes(-10), BaseTime.AddMinutes(10)),
            AuthnStatements:
            [
                new Saml2AuthnStatement(
                    BaseTime.AddMinutes(-10),
                    new Saml2AuthnContext(Saml2Constants.AuthnContextPasswordProtectedTransport),
                    "_sess_1",
                    SessionNotOnOrAfter: BaseTime.AddMinutes(-2)),
            ]);
        byte[] signedExpSess = Saml2ProtocolVerifier.SignAssertion(Saml2ProtocolSerializer.WriteAssertion(expiredSession), XmlSigningCredentials.FromCertificate(cert));
        Saml2Exception sessEx = Assert.Throws<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(signedExpSess, trust, opts));
        Assert.Equal(Saml2FailureKind.ValidityWindowFailed, sessEx.FailureKind);
        Assert.Equal("CXML_SAML2_SESSION_EXPIRED", sessEx.FailureCode);

        // Extreme clocks/skews must not throw ArgumentOutOfRangeException
        var maxClockOpts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(DateTimeOffset.MaxValue), ClockSkew = TimeSpan.FromHours(1) };
        var validMax = new Saml2Assertion(
            "_max_ok", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
            Conditions: new Saml2Conditions(DateTimeOffset.MinValue, DateTimeOffset.MaxValue),
            AuthnStatements:
            [
                new Saml2AuthnStatement(
                    BaseTime,
                    new Saml2AuthnContext(Saml2Constants.AuthnContextPasswordProtectedTransport),
                    "_sess_max",
                    SessionNotOnOrAfter: DateTimeOffset.MaxValue),
            ]);
        byte[] signedMax = Saml2ProtocolVerifier.SignAssertion(Saml2ProtocolSerializer.WriteAssertion(validMax), XmlSigningCredentials.FromCertificate(cert));
        Saml2Exception maxEx = Assert.Throws<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(signedMax, trust, maxClockOpts));
        Assert.Equal("CXML_SAML2_SESSION_EXPIRED", maxEx.FailureCode);

        var minClockOpts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(DateTimeOffset.MinValue), ClockSkew = TimeSpan.FromHours(1) };
        Saml2MetadataReader.ValidateValidity(BaseTime, new FixedTimeProvider(DateTimeOffset.MinValue), TimeSpan.FromHours(1));
        Saml2Exception minNotYetEx = Assert.Throws<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(
            Saml2ProtocolVerifier.SignAssertion(Saml2ProtocolSerializer.WriteAssertion(new Saml2Assertion(
                "_min_nyv", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
                Conditions: new Saml2Conditions(BaseTime, BaseTime.AddMinutes(5)))), XmlSigningCredentials.FromCertificate(cert)),
            trust,
            minClockOpts));
        Assert.Equal("CXML_SAML2_ASSERTION_NOT_YET_VALID", minNotYetEx.FailureCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("PT.5S")]
    [InlineData("PT5.S")]
    [InlineData("PT1.2.3S")]
    [InlineData("P999999999Y")]
    [InlineData("P999999999M")]
    [InlineData("P")]
    [InlineData("PT")]
    [InlineData("P1DT")]
    public void Saml2_Metadata_CacheDuration_RejectsMalformedEmptyAndOverflow(string badDuration)
    {
        Saml2Exception ex = Assert.Throws<Saml2Exception>(() => Saml2MetadataReader.ParseOptionalDuration(badDuration));
        Assert.Equal(Saml2FailureKind.InvalidInput, ex.FailureKind);
        Assert.Equal("CXML_SAML2_INVALID_DURATION", ex.FailureCode);
    }

    [Fact]
    public void Saml2_Metadata_CacheDuration_SubSecondRoundTrips_AndRejectsNegative()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert(notBefore: BaseTime.AddDays(-1), notAfter: BaseTime.AddDays(30));
        TimeSpan subSecond = TimeSpan.FromTicks(5000); // 0.5 ms -> PT0.0005S
        var entity = new Saml2EntityDescriptor(
            "https://idp.example.invalid/m",
            "_dur_ok",
            BaseTime.AddDays(1),
            CacheDuration: subSecond,
            IdpSsoDescriptor: new Saml2IdpSsoDescriptor(
                [Saml2Constants.ProtocolNamespace],
                [new Saml2KeyDescriptor(Saml2KeyUse.Signing, [cert.RawDataMemory])],
                [new Saml2Endpoint(Saml2Constants.HttpPostBinding, "https://idp.example.invalid/sso")]));

        byte[] xml = Saml2MetadataWriter.WriteEntityDescriptor(entity);
        string text = Encoding.UTF8.GetString(xml);
        Assert.Contains("cacheDuration=\"PT0.0005S\"", text, StringComparison.Ordinal);

        Saml2EntityDescriptor roundTripped = Saml2MetadataReader.ReadEntityDescriptor(xml);
        Assert.Equal(subSecond, roundTripped.CacheDuration);

        var negEntity = entity with { CacheDuration = TimeSpan.FromMilliseconds(-1) };
        Assert.Throws<ArgumentOutOfRangeException>(() => Saml2MetadataWriter.WriteEntityDescriptor(negEntity));
    }
}
