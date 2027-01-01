using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Catalogs;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Iso20022.Tests;

public sealed class Iso20022FailurePathTests
{
    private const string SentinelSecret = "SECRET-WIRE-999-88-7777";

    private static byte[] BuildValidEnvelope()
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Iso20022EnvelopeWriter(buffer))
        {
            writer.WriteEnvelopeStart();
            writer.WriteAppHdr(new Iso20022MessageHeader
            {
                NamespaceUri = Iso20022Constants.Head001V03Namespace,
                BizMsgIdr = "MSG-FP-001",
                MsgDefIdr = "pain.001.001.11",
                BizSvc = "swift.cbprplus.02",
                RawCreationDateTime = "2026-05-01T10:00:00Z",
                FromBic = "BANKDEFFXXX",
                ToBic = "BANKGB2LXXX",
                ElementId = "bah-fp-1",
            });
            writer.WriteDocumentStart("urn:iso:std:iso:20022:tech:xsd:pain.001.001.11", "doc-fp-1");
            writer.WriteStartElement("CstmrCdtTrfInitn");
            writer.WriteStartElement("PmtInf");
            writer.WriteStartElement("CdtTrfTxInf");
            writer.WriteSimpleElement("EndToEndId", "E2E-FP-1");
            writer.WriteAmountElement("InstdAmt", "10.00", "EUR");
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteDocumentEnd();
            writer.WriteEnvelopeEnd();
        }
        return buffer.WrittenSpan.ToArray();
    }

    [Test]
    public void WriteAppHdr_InvalidLateFields_EmitZeroBytesBeforeThrowing()
    {
        // Invalid ToBic (FIN-X rejects '#')
        {
            var dest = new ArrayBufferWriter<byte>();
            using var writer = new Iso20022EnvelopeWriter(dest, Iso20022CharacterSet.FinX);
            ShouldlyTestExtensions.ShouldThrowExact<Iso20022ValidationException>(() =>
                writer.WriteAppHdr(new Iso20022MessageHeader
                {
                    NamespaceUri = Iso20022Constants.Head001V03Namespace,
                    BizMsgIdr = "MSG-1",
                    MsgDefIdr = "pain.001.001.11",
                    FromBic = "BANKDEFFXXX",
                    ToBic = "BAD#BIC",
                }));
            dest.WrittenCount.ShouldBe(0);
        }

        // Invalid BizSvc (FIN-X rejects '#')
        {
            var dest = new ArrayBufferWriter<byte>();
            using var writer = new Iso20022EnvelopeWriter(dest, Iso20022CharacterSet.FinX);
            ShouldlyTestExtensions.ShouldThrowExact<Iso20022ValidationException>(() =>
                writer.WriteAppHdr(new Iso20022MessageHeader
                {
                    NamespaceUri = Iso20022Constants.Head001V03Namespace,
                    BizMsgIdr = "MSG-1",
                    MsgDefIdr = "pain.001.001.11",
                    BizSvc = "bad#svc",
                }));
            dest.WrittenCount.ShouldBe(0);
        }

        // Invalid RawCreationDateTime (missing timezone)
        {
            var dest = new ArrayBufferWriter<byte>();
            using var writer = new Iso20022EnvelopeWriter(dest);
            ShouldlyTestExtensions.ShouldThrowExact<Iso20022ValidationException>(() =>
                writer.WriteAppHdr(new Iso20022MessageHeader
                {
                    NamespaceUri = Iso20022Constants.Head001V03Namespace,
                    BizMsgIdr = "MSG-1",
                    MsgDefIdr = "pain.001.001.11",
                    FromBic = "BANKDEFFXXX",
                    ToBic = "BANKGB2LXXX",
                    RawCreationDateTime = "2026-05-01T10:00:00",
                }));
            dest.WrittenCount.ShouldBe(0);
        }
    }

    [Test]
    public async Task ValidateEnvelope_OnTransactionCallbackExceptions_PropagateAcrossSpanStreamAndAsync()
    {
        byte[] envelope = BuildValidEnvelope();

        // Span overload: InvalidOperationException and FormatException must not be swallowed into MalformedEnvelope.
        InvalidOperationException spanOp = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            Iso20022EnvelopeReader.ValidateEnvelope(envelope, onTransaction: _ => throw new InvalidOperationException("cb-op")));
        spanOp.Message.ShouldBe("cb-op");

        FormatException spanFmt = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            Iso20022EnvelopeReader.ValidateEnvelope(envelope, onTransaction: _ => throw new FormatException("cb-fmt")));
        spanFmt.Message.ShouldBe("cb-fmt");

        // Sync Stream overload.
        using (var ms = new MemoryStream(envelope, writable: false))
        {
            InvalidOperationException streamOp = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                Iso20022EnvelopeReader.ValidateEnvelope(ms, onTransaction: _ => throw new InvalidOperationException("cb-stream")));
            streamOp.Message.ShouldBe("cb-stream");
        }

        // Async Stream overload.
        await using (var ms = new MemoryStream(envelope, writable: false))
        {
            FormatException asyncFmt = await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(async () =>
                await Iso20022EnvelopeReader.ValidateEnvelopeAsync(ms, onTransaction: _ => throw new FormatException("cb-async")));
            asyncFmt.Message.ShouldBe("cb-async");
        }
    }

    [Test]
    public void CatalogSchemaCompiler_NullOptions_DefaultsPrivacySafeAndOmitsUntrustedScheme()
    {
        const string badUri = "customscheme://secret.internal.example/pain.001.xsd";
        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                XmlCatalog.Empty,
                _ => null,
                badUri,
                catalogOptions: null));

        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
        ex.CatalogUri.ShouldBeNull();
        ex.Message.ShouldNotContain("customscheme", Shouldly.Case.Insensitive);
        ex.Message.ShouldNotContain("secret.internal.example", Shouldly.Case.Insensitive);
    }

    [Test]
    public void EnvelopeReader_ScrubsUnexpectedSiblingAndMalformedReaderExceptionMessages()
    {
        // Unexpected sibling element name must not leak into diagnostics.
        string validXml = Encoding.UTF8.GetString(BuildValidEnvelope());
        string withSibling = validXml.Replace("</BusinessMessage>", $"<{SentinelSecret}/></BusinessMessage>", StringComparison.Ordinal);
        Iso20022EnvelopeValidationResult siblingRes = Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(withSibling));
        siblingRes.IsValid.ShouldBeFalse();
        foreach (Iso20022ValidationDiagnostic diag in siblingRes.Diagnostics)
            diag.Message.ShouldNotContain(SentinelSecret);

        // Malformed XML must not leak raw wire tag names via ex.Message.
        byte[] malformed = Encoding.UTF8.GetBytes($"<BusinessMessage><{SentinelSecret}>unclosed</BusinessMessage>");
        Iso20022EnvelopeValidationResult malformedRes = Iso20022EnvelopeReader.ValidateEnvelope(malformed);
        malformedRes.IsValid.ShouldBeFalse();
        malformedRes.Diagnostics.ShouldContain(d => d.ErrorCode == Iso20022ErrorCode.MalformedEnvelope);
        foreach (Iso20022ValidationDiagnostic diag in malformedRes.Diagnostics)
            diag.Message.ShouldNotContain(SentinelSecret);
    }

    [Test]
    public async Task Iso20022Signing_VerifyEnvelopeAsync_ValidatesThroughZeroingPooledCanonicalEnvelope()
    {
        byte[] unsignedEnvelope = BuildValidEnvelope();
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=iso20022-fp-test.invalid", ecdsa, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

        var creds = XmlSigningCredentials.FromCertificate(cert);
        var trust = new PinnedCertificateTrustPolicy([cert]);

        byte[] signed = await Iso20022Signer.SignEnvelopeAsync(
            unsignedEnvelope,
            creds,
            new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.EcdsaSha256ExcC14nV1 });
        using Iso20022VerifiedEnvelope verified = await Iso20022Verifier.VerifyEnvelopeAsync(
            signed,
            trust,
            new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.EcdsaSha256ExcC14nV1 });
        verified.Header.BizMsgIdr.ShouldBe("MSG-FP-001");
        verified.DocumentMetadata.MessageDefinitionId.ShouldBe("pain.001.001.11");
    }
}
