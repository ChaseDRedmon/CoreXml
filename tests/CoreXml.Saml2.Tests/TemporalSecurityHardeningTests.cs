using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Saml2;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Saml2.Tests;

public sealed class TemporalSecurityHardeningTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("23:59:59")]
    [TestCase("14:00:00Z")]
    [TestCase("2026-12-25")]
    [TestCase("12/25/2026 1:00 PM")]
    [TestCase("2026-06-15T12:00:00")]
    [TestCase("2026-06-15T12:00:00+00:00")]
    [TestCase("2026-06-15T12:00:00+02:00")]
    [TestCase("2026-06-15T12:00:00z")]
    [TestCase("2026-06-15T12:00:00.Z")]
    [TestCase("2026-06-15T24:01:00Z")]
    [TestCase("2026-06-15T24:00:01Z")]
    [TestCase("2026-06-15T24:00:00.00000001Z")]
    [TestCase("2026-06-15T12:60:00Z")]
    [TestCase("2026-06-15T12:34:60Z")]
    [TestCase("2025-02-29T12:00:00Z")]
    [TestCase("9999-12-31T24:00:00Z")]
    [TestCase("9999-12-31T24:00:00.000Z")]
    public void Saml2_StrictUtcTimestamp_RejectsMalformedOrNonUtcInstants(string badInstant)
    {
        Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolSerializer.ParseInstant(badInstant));
        ex.FailureKind.ShouldBe(Saml2FailureKind.InvalidInput);
        ex.FailureCode.ShouldBe("CXML_SAML2_INVALID_TIMESTAMP");
    }

    [Test]
    public void Saml2_OptionalTimestamp_RejectsExplicitEmptyString_AndAcceptsNull()
    {
        Saml2ProtocolSerializer.ParseOptionalInstant(null).ShouldBeNull();

        Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolSerializer.ParseOptionalInstant(""));
        ex.FailureKind.ShouldBe(Saml2FailureKind.InvalidInput);
        ex.FailureCode.ShouldBe("CXML_SAML2_INVALID_TIMESTAMP");

        string assertionXml = $"""
            <saml:Assertion xmlns:saml="{Saml2Constants.AssertionNamespace}" ID="_empty_noa" Version="2.0" IssueInstant="2026-06-15T12:00:00Z">
              <saml:Issuer>https://idp.example.invalid</saml:Issuer>
              <saml:Conditions NotBefore="2026-06-15T11:59:00Z" NotOnOrAfter=""/>
            </saml:Assertion>
            """;
        Saml2Exception parseEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2ProtocolSerializer.ReadAssertion(Encoding.UTF8.GetBytes(assertionXml)));
        parseEx.FailureCode.ShouldBe("CXML_SAML2_INVALID_TIMESTAMP");

        string metadataXml = $"""
            <md:EntityDescriptor xmlns:md="{Saml2Constants.MetadataNamespace}" entityID="https://idp.example.invalid" validUntil="">
              <md:IDPSSODescriptor protocolSupportEnumeration="{Saml2Constants.ProtocolNamespace}">
                <md:SingleSignOnService Binding="{Saml2Constants.HttpPostBinding}" Location="https://idp.example.invalid/sso"/>
              </md:IDPSSODescriptor>
            </md:EntityDescriptor>
            """;
        Saml2Exception metaEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2MetadataReader.ReadEntityDescriptor(Encoding.UTF8.GetBytes(metadataXml)));
        metaEx.FailureCode.ShouldBe("CXML_SAML2_INVALID_TIMESTAMP");
    }

    [Test]
    public void Saml2_StrictUtcTimestamp_AcceptsValidMidnight24AndXmlWhitespaceAndFractions()
    {
        Saml2ProtocolSerializer.ParseInstant(" \t2026-06-15T24:00:00Z\r\n").ShouldBe(new DateTimeOffset(2026, 6, 16, 0, 0, 0, TimeSpan.Zero));
        Saml2ProtocolSerializer.ParseInstant("2026-06-15T24:00:00.000Z").ShouldBe(new DateTimeOffset(2026, 6, 16, 0, 0, 0, TimeSpan.Zero));
        Saml2ProtocolSerializer.ParseInstant("2026-06-15T12:00:00.123456789Z").ShouldBe(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero).AddTicks(1234567));
        Saml2ProtocolSerializer.ParseInstant("9999-12-31T23:59:59.9999999Z").ShouldBe(DateTimeOffset.MaxValue);
    }

    [Test]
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
        Saml2Exception eqEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(signedEqCond, trust, opts));
        eqEx.FailureKind.ShouldBe(Saml2FailureKind.ValidityWindowFailed);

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
        Saml2Exception eqScEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(signedEqSc, trust, opts));
        eqScEx.FailureKind.ShouldBe(Saml2FailureKind.ValidityWindowFailed);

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
        Saml2Exception sessEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(signedExpSess, trust, opts));
        sessEx.FailureKind.ShouldBe(Saml2FailureKind.ValidityWindowFailed);
        sessEx.FailureCode.ShouldBe("CXML_SAML2_SESSION_EXPIRED");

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
        Saml2Exception maxEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(signedMax, trust, maxClockOpts));
        maxEx.FailureCode.ShouldBe("CXML_SAML2_SESSION_EXPIRED");

        var minClockOpts = new Saml2VerificationOptions { TimeProvider = new FixedTimeProvider(DateTimeOffset.MinValue), ClockSkew = TimeSpan.FromHours(1) };
        Saml2MetadataReader.ValidateValidity(BaseTime, new FixedTimeProvider(DateTimeOffset.MinValue), TimeSpan.FromHours(1));
        Saml2Exception minNotYetEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2ProtocolVerifier.VerifyAssertion(
            Saml2ProtocolVerifier.SignAssertion(Saml2ProtocolSerializer.WriteAssertion(new Saml2Assertion(
                "_min_nyv", BaseTime, new Saml2Issuer("https://idp.example.invalid"),
                Conditions: new Saml2Conditions(BaseTime, BaseTime.AddMinutes(5)))), XmlSigningCredentials.FromCertificate(cert)),
            trust,
            minClockOpts));
        minNotYetEx.FailureCode.ShouldBe("CXML_SAML2_ASSERTION_NOT_YET_VALID");
    }
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("PT.5S")]
    [TestCase("PT5.S")]
    [TestCase("PT1.2.3S")]
    [TestCase("P999999999Y")]
    [TestCase("P999999999M")]
    [TestCase("P")]
    [TestCase("PT")]
    [TestCase("P1DT")]
    public void Saml2_Metadata_CacheDuration_RejectsMalformedEmptyAndOverflow(string badDuration)
    {
        Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2MetadataReader.ParseOptionalDuration(badDuration));
        ex.FailureKind.ShouldBe(Saml2FailureKind.InvalidInput);
        ex.FailureCode.ShouldBe("CXML_SAML2_INVALID_DURATION");
    }

    [Test]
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
        text.ShouldContain("cacheDuration=\"PT0.0005S\"",Shouldly.Case.Sensitive);

        Saml2EntityDescriptor roundTripped = Saml2MetadataReader.ReadEntityDescriptor(xml);
        roundTripped.CacheDuration.ShouldBe(subSecond);

        var negEntity = entity with { CacheDuration = TimeSpan.FromMilliseconds(-1) };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => Saml2MetadataWriter.WriteEntityDescriptor(negEntity));
    }
}
