using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using CoreXml.Serialization;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

[XmlRoot("MutablePayload", Namespace = "urn:example:streaming")]
public sealed class MutableCounterDto
{
    private int _reads;

    [XmlElement("Sequence")]
    public int Sequence
    {
        get => Interlocked.Increment(ref _reads);
        set { }
    }

    [XmlElement("Text")]
    public string Text { get; set; } = "Zoë & 李";

    internal int ReadCount => Volatile.Read(ref _reads);
}

[XmlRoot("PlainInvoice")]
public sealed class PlainInvoiceDto
{
    [XmlElement("Reference")]
    public string Reference { get; set; } = string.Empty;

    [XmlElement("Total")]
    public decimal Total { get; set; }
}

[XmlSerializable(typeof(MutableCounterDto))]
[XmlSerializable(typeof(PlainInvoiceDto))]
public sealed partial class StreamingPayloadXmlContext : XmlSerializerContext
{
}

public sealed class StreamingAndMultiLayoutSignatureTests : IDisposable
{
    private readonly RSA _rsa;
    private readonly X509Certificate2 _cert;
    private readonly PinnedCertificateTrustPolicy _trustPolicy;
    private readonly XmlSigningCredentials _credentials;

    public StreamingAndMultiLayoutSignatureTests()
    {
        _rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=streaming.stx.invalid", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        _cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        _trustPolicy = new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true);
        _credentials = XmlSigningCredentials.FromCertificate(_cert);
    }

    public void Dispose()
    {
        _cert.Dispose();
        _rsa.Dispose();
    }

    [Test]
    public async Task EnvelopingXmlObject_ReflectionAndSourceGen_RoundTripsAndRejectsTampering()
    {
        var dto = new SignedOrderDto { Id = "ord-77", Customer = "Zoë & 李", Amount = 42.50m, Notes = "enveloping" };

        byte[] signedGen = XmlStreamingSignature.SerializeAndSignEnvelopingXml(dto, "obj-order", _credentials, StreamingSignOrderContext.Default);
        byte[] signedRefl = XmlStreamingSignature.SerializeAndSignEnvelopingXml(dto, "obj-order", _credentials);

        foreach (byte[] signed in new[] { signedGen, signedRefl })
        {
            using VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyEnvelopingAsync(
                signed,
                "obj-order",
                XmlEnvelopingObjectKind.CanonicalizedXml,
                _trustPolicy);

            bundle.References.ShouldHaveSingleItem();
            VerifiedXmlReference objRef = bundle.GetReference("#obj-order");
            objRef.Kind.ShouldBe(XmlReferenceKind.EnvelopingXmlObject);
            objRef.XmlSelection.ShouldNotBeNull();
            objRef.BinarySelection.ShouldBeNull();
            Encoding.UTF8.GetString(objRef.XmlSelection!.ToUtf8Bytes()).ShouldContain("Zoë &amp; 李",Shouldly.Case.Sensitive);

            // Tampered object fails closed
            byte[] tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(signed).Replace("enveloping", "TAMPERED", StringComparison.Ordinal));
            XmlSecurityException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await XmlStreamingSignature.VerifyEnvelopingAsync(tampered, "obj-order", XmlEnvelopingObjectKind.CanonicalizedXml, _trustPolicy));
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

            // Wrong expected object ID fails closed
            XmlSecurityException wrongId = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await XmlStreamingSignature.VerifyEnvelopingAsync(signed, "obj-other", XmlEnvelopingObjectKind.CanonicalizedXml, _trustPolicy));
            wrongId.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        }
    }

    [Test]
    public async Task EnvelopingBase64Object_ShortReadsAndNonSeekableOutput_HashesDecodedOctets()
    {
        byte[] binary = new byte[1024];
        for (int i = 0; i < binary.Length; i++)
            binary[i] = (byte)(i & 0xFF);

        using var shortSource = new ShortReadNonSeekableStream(binary, chunkSize: 3);
        using var nonSeekDest = new WriteOnlyNonSeekableStream();

        await XmlStreamingSignature.SignEnvelopingBase64Async(shortSource, nonSeekDest, "obj-bin", _credentials);
        byte[] signed = nonSeekDest.ToArray();

        using VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyEnvelopingAsync(
            signed,
            "obj-bin",
            XmlEnvelopingObjectKind.Base64Binary,
            _trustPolicy);

        VerifiedXmlReference binRef = bundle.GetReference("#obj-bin");
        binRef.Kind.ShouldBe(XmlReferenceKind.EnvelopingBase64Object);
        binRef.DigestBytes.ToArray().ShouldBe(SHA256.HashData(binary));
        binRef.BinarySelection.ShouldNotBeNull();
        binRef.BinarySelection!.ToArray().ShouldBe(binary);

        // Passing XML kind against Base64 signature fails closed with ProfileMismatch (transform check)
        XmlSecurityException mismatch = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyEnvelopingAsync(signed, "obj-bin", XmlEnvelopingObjectKind.CanonicalizedXml, _trustPolicy));
        mismatch.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
    }

    [Test]
    public async Task DetachedMixedResources_BinaryBase64AndFragmentedXml_VerifiesExactSemanticsAndRejectsViolations()
    {
        byte[] rawBinary = new byte[4096];
        RandomNumberGenerator.Fill(rawBinary);

        byte[] rawForBase64 = Encoding.UTF8.GetBytes("Binary payload encoded as Base64 with line breaks!");
        string b64WithWhitespace = Convert.ToBase64String(rawForBase64);
        b64WithWhitespace = b64WithWhitespace.Insert(12, "\r\n  ").Insert(30, "\n\t");
        byte[] b64Utf8 = Encoding.UTF8.GetBytes(b64WithWhitespace);

        byte[] detachedXml = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<!-- ignored comment -->" +
            "<Report xmlns=\"urn:example:rep\" xmlns:unused=\"urn:u\"><Title>Zoë &amp; 李</Title><Empty/></Report>");

        // Sign using streaming binary stream (7-byte short reads), PipeReader Base64 (3-byte chunks), and 5-byte fragmented ReadOnlySequence XML.
        using var signBinStream = new ShortReadNonSeekableStream(rawBinary, chunkSize: 7);
        var b64SignPipe = CreateChunkedPipe(b64Utf8, chunkSize: 3);
        ReadOnlySequence<byte> signXmlSeq = BuildChunkedSequence(detachedXml, chunkSize: 5);

        XmlDetachedResource[] signResources =
        [
            XmlDetachedResource.FromBinary("urn:stx:bin-1", signBinStream),
            XmlDetachedResource.FromBase64("urn:stx:b64-2", b64SignPipe.Reader),
            XmlDetachedResource.FromXml("urn:stx:xml-3", signXmlSeq),
        ];

        byte[] detachedSig = await XmlStreamingSignature.SignDetachedAsync(signResources, _credentials);

        // Verify with fresh streaming sources
        using var verBinStream = new ShortReadNonSeekableStream(rawBinary, chunkSize: 11);
        var b64VerPipe = CreateChunkedPipe(b64Utf8, chunkSize: 5);
        ReadOnlySequence<byte> verXmlSeq = BuildChunkedSequence(detachedXml, chunkSize: 2);

        XmlDetachedResource[] verifyResources =
        [
            XmlDetachedResource.FromBinary("urn:stx:bin-1", verBinStream),
            XmlDetachedResource.FromBase64("urn:stx:b64-2", b64VerPipe.Reader),
            XmlDetachedResource.FromXml("urn:stx:xml-3", verXmlSeq),
        ];

        using (VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyDetachedAsync(detachedSig, verifyResources, _trustPolicy))
        {
            bundle.References.Count.ShouldBe(3);

            VerifiedXmlReference r1 = bundle.GetReference("urn:stx:bin-1");
            r1.Kind.ShouldBe(XmlReferenceKind.DetachedBinary);
            r1.ConsumedBytes.ShouldBe(rawBinary.Length);
            r1.DigestBytes.ToArray().ShouldBe(SHA256.HashData(rawBinary));

            VerifiedXmlReference r2 = bundle.GetReference("urn:stx:b64-2");
            r2.Kind.ShouldBe(XmlReferenceKind.DetachedBase64);
            r2.DigestBytes.ToArray().ShouldBe(SHA256.HashData(rawForBase64)); // Decoded octets hashed!

            VerifiedXmlReference r3 = bundle.GetReference("urn:stx:xml-3");
            r3.Kind.ShouldBe(XmlReferenceKind.DetachedXml);
            r3.DigestBytes.ToArray().ShouldBe(Utf8Canonicalizer.ComputeDigest(detachedXml, XmlDigestAlgorithm.Sha256));
        }

        // Reusing a consumed non-seekable detached resource fails closed!
        XmlSecurityException reused = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyDetachedAsync(detachedSig, verifyResources, _trustPolicy));
        reused.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);

        // Absent target fails closed (only 2 of 3 bound)
        XmlSecurityException absent = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyDetachedAsync(
                detachedSig,
                [XmlDetachedResource.FromBinary("urn:stx:bin-1", rawBinary), XmlDetachedResource.FromBase64("urn:stx:b64-2", b64Utf8)],
                _trustPolicy));
        absent.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // Substituted / extra URI (e.g. file:///etc/passwd) fails closed without touching filesystem
        byte[] substitutedSig = Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(detachedSig).Replace("urn:stx:bin-1", "file:///etc/passwd", StringComparison.Ordinal));
        XmlSecurityException substEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyDetachedAsync(
                substitutedSig,
                [
                    XmlDetachedResource.FromBinary("urn:stx:bin-1", rawBinary),
                    XmlDetachedResource.FromBase64("urn:stx:b64-2", b64Utf8),
                    XmlDetachedResource.FromXml("urn:stx:xml-3", detachedXml),
                ],
                _trustPolicy));
        substEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // MIME Content-ID ('cid:') scheme is reserved for a separate attachment profile
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlDetachedResource.FromBinary("cid:part1@example.org", rawBinary));
        byte[] cidSig = Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(detachedSig).Replace("urn:stx:bin-1", "cid:part1@example.org", StringComparison.Ordinal));
        XmlSecurityException cidEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyDetachedAsync(
                cidSig,
                [
                    XmlDetachedResource.FromBinary("urn:stx:bin-1", rawBinary),
                    XmlDetachedResource.FromBase64("urn:stx:b64-2", b64Utf8),
                    XmlDetachedResource.FromXml("urn:stx:xml-3", detachedXml),
                ],
                _trustPolicy));
        cidEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // Late digest failure on Reference #3 (Reference #1 and #2 valid, #3 modified) holds back entire bundle!
        byte[] modifiedXml = Encoding.UTF8.GetBytes("<Report xmlns=\"urn:example:rep\"><Title>TAMPERED</Title><Empty/></Report>");
        XmlSecurityException lateFail = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyDetachedAsync(
                detachedSig,
                [
                    XmlDetachedResource.FromBinary("urn:stx:bin-1", rawBinary),
                    XmlDetachedResource.FromBase64("urn:stx:b64-2", b64Utf8),
                    XmlDetachedResource.FromXml("urn:stx:xml-3", modifiedXml),
                ],
                _trustPolicy));
        lateFail.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
    }

    [Test]
    public async Task MultiReferenceSoapStyle_ThreeExactTargets_VerifiesAllAndHoldsBackOnLateFailure()
    {
        const string soap =
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" " +
            "xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\" " +
            "xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\" " +
            "xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header>" +
            "<a:Action wsu:Id=\"act-1\">urn:example:op</a:Action>" +
            "<wsse:Security wsu:Id=\"sec-1\">" +
            "<wsu:Timestamp wsu:Id=\"ts-1\"><wsu:Created>2026-04-01T12:00:00Z</wsu:Created></wsu:Timestamp>" +
            "</wsse:Security>" +
            "<a:UnsignedHeader>UNTRUSTED_HEADER</a:UnsignedHeader>" +
            "</s:Header>" +
            "<s:Body wsu:Id=\"body-1\"><Payload xmlns=\"urn:example:p\">clinical-data</Payload></s:Body>" +
            "</s:Envelope>";

        var env = new XmlExpandedName("Envelope", "http://www.w3.org/2003/05/soap-envelope");
        var hdr = new XmlExpandedName("Header", "http://www.w3.org/2003/05/soap-envelope");
        var secName = new XmlExpandedName("Security", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd");

        var secParent = XmlTargetSelector.ForIdentifiedElement(secName, XmlIdAttributeRule.WsuId, [env, hdr]);
        var tsTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Timestamp", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"), XmlIdAttributeRule.WsuId, [env, hdr, secName]);
        var actTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Action", "http://www.w3.org/2005/08/addressing"), XmlIdAttributeRule.WsuId, [env, hdr]);
        var bodyTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", "http://www.w3.org/2003/05/soap-envelope"), XmlIdAttributeRule.WsuId, [env]);

        var wsuMultiProfile = new XmlSignatureProfile(
            "stx-wsse-multiref/v1",
            [XmlSignatureAlgorithm.RsaSha256],
            [XmlDigestAlgorithm.Sha256],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [],
            XmlIdAttributeRule.WsuId,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false);

        byte[] signed = await XmlStreamingSignature.SignMultiReferenceAsync(
            Encoding.UTF8.GetBytes(soap),
            [tsTarget, actTarget, bodyTarget],
            secParent,
            _credentials,
            detachedResources: null,
            new XmlSigningOptions { Profile = wsuMultiProfile });

        XmlExpectedReference[] expected =
        [
            XmlExpectedReference.ForIdentifiedElement(tsTarget),
            XmlExpectedReference.ForIdentifiedElement(actTarget),
            XmlExpectedReference.ForIdentifiedElement(bodyTarget),
        ];

        var verifyOpts = new XmlVerificationOptions { Profile = wsuMultiProfile };

        using (VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(signed, expected, secParent, _trustPolicy, verifyOpts))
        {
            bundle.References.Count.ShouldBe(3);
            Encoding.UTF8.GetString(bundle.GetReference("#body-1").XmlSelection!.ToUtf8Bytes()).ShouldContain("clinical-data",Shouldly.Case.Sensitive);
            Encoding.UTF8.GetString(bundle.GetReference("#body-1").XmlSelection!.ToUtf8Bytes()).ShouldNotContain("UNTRUSTED_HEADER",Shouldly.Case.Sensitive);
        }

        // Tamper 3rd target (#body-1) -> late digest failure holds back entire bundle
        byte[] tamperedBody = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(signed).Replace("clinical-data", "TAMPERED", StringComparison.Ordinal));
        XmlSecurityException bodyEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(tamperedBody, expected, secParent, _trustPolicy, verifyOpts));
        bodyEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

        // Expecting only 2 targets when signature has 3 -> extra target fails closed
        XmlSecurityException extraEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(signed, [expected[0], expected[1]], secParent, _trustPolicy, verifyOpts));
        extraEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
    }

    [Test]
    public async Task StreamingPipe_SlowConsumerBackpressure_MutableDtoSinglePass_CancellationAndTruncatedEof()
    {
        // 1. Prove SerializeAndSignEnvelopedAsync serializes a mutable DTO EXACTLY ONCE (both source-gen and reflection)!
        var genDto = new MutableCounterDto();
        var genPipe = new Pipe();
        await XmlStreamingSignature.SerializeAndSignEnvelopedAsync(genDto, genPipe.Writer, XmlTargetSelector.WholeDocument, _credentials, StreamingPayloadXmlContext.Default);
        await genPipe.Writer.CompleteAsync();
        genDto.ReadCount.ShouldBe(1);

        using (VerifiedXmlSelection verGen = await XmlStreamingSignature.VerifyEnvelopedAsync(genPipe.Reader, XmlTargetSelector.WholeDocument, _trustPolicy))
        {
            string xml = Encoding.UTF8.GetString(verGen.ToUtf8Bytes());
            xml.ShouldContain(">1</Sequence>",Shouldly.Case.Sensitive);
            xml.ShouldContain("Zoë &amp; 李",Shouldly.Case.Sensitive);
        }

        var reflDto = new MutableCounterDto();
        var reflPipe = new Pipe();
        await XmlStreamingSignature.SerializeAndSignEnvelopedAsync(reflDto, reflPipe.Writer, XmlTargetSelector.WholeDocument, _credentials);
        await reflPipe.Writer.CompleteAsync();
        reflDto.ReadCount.ShouldBe(1);

        // 2. Slow consumer backpressure test (pauseWriterThreshold=1024, payload=64 KiB)
        var sb = new StringBuilder(68 * 1024);
        sb.Append("<Batch xmlns=\"urn:example:batch\">");
        for (int i = 0; i < 600; i++)
            sb.Append("<Item>Zoë &amp; 李 — payload entry 0123456789abcdefghijklmnopqrstuvwxyz</Item>");
        sb.Append("</Batch>");
        byte[] largeXml = Encoding.UTF8.GetBytes(sb.ToString());

        Pipe inputPipe = CreateChunkedPipe(largeXml, chunkSize: 1023);
        var outputPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1024, resumeWriterThreshold: 512));

        Task producer = Task.Run(async () =>
        {
            await XmlStreamingSignature.SignEnvelopedAsync(inputPipe.Reader, outputPipe.Writer, XmlTargetSelector.WholeDocument, _credentials);
            await outputPipe.Writer.CompleteAsync();
        });

        // Slow consumer drains outputPipe in tiny chunks concurrently while producer flushes with backpressure
        var collected = new MemoryStream();
        while (true)
        {
            ReadResult rr = await outputPipe.Reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in rr.Buffer)
                collected.Write(seg.Span);
            outputPipe.Reader.AdvanceTo(rr.Buffer.End);
            if (rr.IsCompleted)
                break;
            await Task.Delay(1);
        }
        await producer;
        await outputPipe.Reader.CompleteAsync();

        // Verify the backpressure-streamed output via PipeReader
        Pipe verifyPipe = CreateChunkedPipe(collected.ToArray(), chunkSize: 17); // splits UTF-8 multi-byte chars!
        using (VerifiedXmlSelection verified = await XmlStreamingSignature.VerifyEnvelopedAsync(verifyPipe.Reader, XmlTargetSelector.WholeDocument, _trustPolicy))
        {
            verified.TargetName.Name.ShouldBe("Batch");
        }

        // 3. Cancellation stops cleanly
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await XmlStreamingSignature.VerifyEnvelopedAsync(new MemoryStream(largeXml), XmlTargetSelector.WholeDocument, _trustPolicy, cancellationToken: cts.Token));

        // 4. Truncated EOF fails closed and writes 0 bytes to non-seekable destination
        byte[] truncated = Encoding.UTF8.GetBytes("<Root><Child>unclosed");
        using var truncSrc = new ShortReadNonSeekableStream(truncated, 3);
        using var truncDst = new WriteOnlyNonSeekableStream();
        XmlSecurityException eofEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.SignEnvelopedAsync(truncSrc, truncDst, XmlTargetSelector.WholeDocument, _credentials));
        eofEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        truncDst.ToArray().ShouldBeEmpty();

        // 5. Unbounded input rejected by MaxInputBytes on PipeReader
        Pipe oversizePipe = CreateChunkedPipe(largeXml, chunkSize: 4096);
        var smallLimits = new XmlVerificationOptions { Limits = new XmlSecurityLimits { MaxInputBytes = 4096 } };
        XmlSecurityException limitEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyEnvelopedAsync(oversizePipe.Reader, XmlTargetSelector.WholeDocument, _trustPolicy, smallLimits));
        limitEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
    }

    [EnvelopingSignXmlInteropFact]
    public void IndependentSignXmlOracle_VerifiesEnvelopingXmlObjectSignature()
    {
        string python = SignXmlInteropTests.TryProbeSignXmlPython(out _)
            ?? throw new FileNotFoundException("Python SignXML runtime not found.");

        byte[] payload = Encoding.UTF8.GetBytes("<ClinicalNote xmlns=\"urn:example:note\"><Author>Zoë &amp; 李</Author><Empty/></ClinicalNote>");
        byte[] envelopingSig = XmlStreamingSignature.SignEnvelopingXml(payload, "obj-clinical", _credentials);

        const string script = """
import base64, sys
from lxml import etree
from signxml import XMLVerifier

raw = base64.b64decode(sys.stdin.readline().strip())
cert_pem = base64.b64decode(sys.stdin.readline().strip())

root = etree.fromstring(raw)
result = XMLVerifier().verify(root, x509_cert=cert_pem, id_attribute="Id")
assert result.signed_xml.get("Id") == "obj-clinical"
sys.stdout.write("OK")
""";
        string stdin = string.Join('\n',
            Convert.ToBase64String(envelopingSig),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(_cert.ExportCertificatePem()))) + "\n";

        var psi = new ProcessStartInfo
        {
            FileName = python,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(script);
        using Process proc = Process.Start(psi)!;
        proc.StandardInput.Write(stdin);
        proc.StandardInput.Close();
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30_000);
        (proc.ExitCode == 0 && string.Equals(stdout.Trim(), "OK", StringComparison.Ordinal)).ShouldBeTrue($"SignXML enveloping verify failed: {stderr}");
    }

    [EnvelopingSignXmlInteropFact]
    public async Task IndependentSignXmlOracle_BidirectionalEnvelopingAndDetachedAndMultiRefInterop()
    {
        string python = SignXmlInteropTests.TryProbeSignXmlPython(out _)
            ?? throw new FileNotFoundException("Python SignXML runtime not found.");

        string certPem = _cert.ExportCertificatePem();
        string keyPem = _rsa.ExportPkcs8PrivateKeyPem();

        // 1. Produce detached XML signature with CoreXml -> verify with Python signxml uri_resolver
        byte[] detachedXml = Encoding.UTF8.GetBytes("<Observation xmlns=\"urn:example:obs\"><Code>LOINC-1234</Code><Note>Zoë &amp; 李</Note></Observation>");
        byte[] detachedSig = await XmlStreamingSignature.SignDetachedAsync(
            [XmlDetachedResource.FromXml("urn:example:obs-1", detachedXml)],
            _credentials);

        // 2. Produce 3-reference SOAP-style signature with CoreXml -> verify all 3 references with Python signxml
        const string soap =
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" " +
            "xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\" " +
            "xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\">" +
            "<s:Header><wsse:Security wsu:Id=\"sec-interop\">" +
            "<wsu:Timestamp wsu:Id=\"ts-interop\"><wsu:Created>2026-04-01T12:00:00Z</wsu:Created></wsu:Timestamp>" +
            "</wsse:Security></s:Header>" +
            "<s:Body wsu:Id=\"body-interop\"><Item xmlns=\"urn:example:item\">ok</Item></s:Body>" +
            "</s:Envelope>";
        var env = new XmlExpandedName("Envelope", "http://www.w3.org/2003/05/soap-envelope");
        var hdr = new XmlExpandedName("Header", "http://www.w3.org/2003/05/soap-envelope");
        var secName = new XmlExpandedName("Security", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd");
        var secParent = XmlTargetSelector.ForIdentifiedElement(secName, XmlIdAttributeRule.WsuId, [env, hdr]);
        var tsTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Timestamp", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"), XmlIdAttributeRule.WsuId, [env, hdr, secName]);
        var bodyTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", "http://www.w3.org/2003/05/soap-envelope"), XmlIdAttributeRule.WsuId, [env]);
        var wsuMultiProfile = new XmlSignatureProfile(
            "stx-wsse-multiref/v1",
            [XmlSignatureAlgorithm.RsaSha256],
            [XmlDigestAlgorithm.Sha256],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [],
            XmlIdAttributeRule.WsuId,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false);
        byte[] multiRefSoap = await XmlStreamingSignature.SignMultiReferenceAsync(
            Encoding.UTF8.GetBytes(soap),
            [tsTarget, bodyTarget],
            secParent,
            _credentials,
            detachedResources: null,
            new XmlSigningOptions { Profile = wsuMultiProfile });

        const string script = """
import base64, sys
from lxml import etree
from signxml import XMLSigner, XMLVerifier, methods, SignatureConfiguration, SignatureMethod, DigestAlgorithm, CanonicalizationMethod

detached_sig = base64.b64decode(sys.stdin.readline().strip())
detached_xml = base64.b64decode(sys.stdin.readline().strip())
multi_soap = base64.b64decode(sys.stdin.readline().strip())
cert_pem = base64.b64decode(sys.stdin.readline().strip())
key_pem = base64.b64decode(sys.stdin.readline().strip())

# Verify STX detached XML signature
def resolve_uri(uri):
    assert uri == "urn:example:obs-1", f"unexpected uri {uri}"
    return etree.fromstring(detached_xml)

XMLVerifier().verify(etree.fromstring(detached_sig), x509_cert=cert_pem, uri_resolver=resolve_uri)

# Verify STX multi-reference SOAP signature (2 references)
cfg = SignatureConfiguration(expect_references=2)
multi_res = XMLVerifier().verify(etree.fromstring(multi_soap), x509_cert=cert_pem, id_attribute="Id", expect_config=cfg)
assert len(multi_res) == 2

# Produce enveloping ds:Object signature with Python signxml -> return base64 for STX to verify
enveloping_payload = etree.fromstring(b'<Receipt xmlns="urn:example:rcpt"><Total>99.50</Total></Receipt>')
signer_env = XMLSigner(
    method=methods.enveloping,
    signature_algorithm=SignatureMethod.RSA_SHA256,
    digest_algorithm=DigestAlgorithm.SHA256,
    c14n_algorithm=CanonicalizationMethod.EXCLUSIVE_XML_CANONICALIZATION_1_0,
)
env_sig = signer_env.sign(enveloping_payload, key=key_pem, cert=cert_pem, reference_uri="#py-obj-1")
env_bytes = etree.tostring(env_sig, encoding="utf-8")

# Produce detached XML signature with Python signxml -> return base64 for STX to verify
signer_det = XMLSigner(
    method=methods.detached,
    signature_algorithm=SignatureMethod.RSA_SHA256,
    digest_algorithm=DigestAlgorithm.SHA256,
    c14n_algorithm=CanonicalizationMethod.EXCLUSIVE_XML_CANONICALIZATION_1_0,
)
det_sig = signer_det.sign(etree.fromstring(detached_xml), key=key_pem, cert=cert_pem, reference_uri="urn:example:py-det-1")
det_bytes = etree.tostring(det_sig, encoding="utf-8")

sys.stdout.write(base64.b64encode(env_bytes).decode("ascii") + "\n")
sys.stdout.write(base64.b64encode(det_bytes).decode("ascii") + "\n")
""";

        string stdin = string.Join('\n',
            Convert.ToBase64String(detachedSig),
            Convert.ToBase64String(detachedXml),
            Convert.ToBase64String(multiRefSoap),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(certPem)),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(keyPem))) + "\n";

        var psi = new ProcessStartInfo
        {
            FileName = python,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(script);
        using Process proc = Process.Start(psi)!;
        proc.StandardInput.Write(stdin);
        proc.StandardInput.Close();
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30_000);
        (proc.ExitCode == 0).ShouldBeTrue($"SignXML bidirectional interop failed: {stderr}");

        string[] lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        lines.Length.ShouldBe(2);

        byte[] pyEnvelopingSig = Convert.FromBase64String(lines[0]);
        byte[] pyDetachedSig = Convert.FromBase64String(lines[1]);

        // Consume Python-produced enveloping signature (signxml enveloping uses Id="object")
        using (VerifiedXmlSignatureBundle envBundle = await XmlStreamingSignature.VerifyEnvelopingAsync(
            pyEnvelopingSig,
            "object",
            XmlEnvelopingObjectKind.CanonicalizedXml,
            _trustPolicy))
        {
            Encoding.UTF8.GetString(envBundle.GetReference("#object").XmlSelection!.ToUtf8Bytes()).ShouldContain("99.50",Shouldly.Case.Sensitive);
        }

        // Consume Python-produced detached XML signature
        using (VerifiedXmlSignatureBundle detBundle = await XmlStreamingSignature.VerifyDetachedAsync(
            pyDetachedSig,
            [XmlDetachedResource.FromXml("urn:example:py-det-1", detachedXml)],
            _trustPolicy))
        {
            detBundle.References.ShouldHaveSingleItem();
            detBundle.GetReference("urn:example:py-det-1").Kind.ShouldBe(XmlReferenceKind.DetachedXml);
        }
    }

    [Test]
    public async Task ReviewHardening_UnqualifiedEnveloping_ProfileEnforcement_OverlapAndTruncatedPipe()
    {
        // 1. Unqualified XML containing XMLDSig local names (<Reference>, <KeyInfo>) preserves empty namespace ("")
        byte[] unqualifiedXml = Encoding.UTF8.GetBytes("<Invoice><Reference>INV-42</Reference><KeyInfo>non-dsig-business-tag</KeyInfo></Invoice>");
        byte[] signedUnqual = XmlStreamingSignature.SignEnvelopingXml(unqualifiedXml, "obj-inv", _credentials);
        using (VerifiedXmlSignatureBundle verUnqual = await XmlStreamingSignature.VerifyEnvelopingAsync(
            signedUnqual, "obj-inv", XmlEnvelopingObjectKind.CanonicalizedXml, _trustPolicy))
        {
            string verifiedText = Encoding.UTF8.GetString(verUnqual.GetReference("#obj-inv").XmlSelection!.ToUtf8Bytes());
            verifiedText.ShouldContain("xmlns=\"\"",Shouldly.Case.Sensitive);
            verifiedText.ShouldContain("<Reference>INV-42</Reference>",Shouldly.Case.Sensitive);
        }

        // Unqualified DTO round-trips cleanly through SerializeAndSignEnvelopingXml (source-gen & reflection)
        var invDto = new PlainInvoiceDto { Reference = "INV-99", Total = 123.45m };
        byte[] invGen = XmlStreamingSignature.SerializeAndSignEnvelopingXml(invDto, "obj-dto-gen", _credentials, StreamingPayloadXmlContext.Default);
        byte[] invRefl = XmlStreamingSignature.SerializeAndSignEnvelopingXml(invDto, "obj-dto-refl", _credentials);
        foreach ((byte[] docBytes, string objId) in new[] { (invGen, "obj-dto-gen"), (invRefl, "obj-dto-refl") })
        {
            using VerifiedXmlSignatureBundle verDto = await XmlStreamingSignature.VerifyEnvelopingAsync(
                docBytes, objId, XmlEnvelopingObjectKind.CanonicalizedXml, _trustPolicy);
            string innerXml = Encoding.UTF8.GetString(verDto.GetReference("#" + objId).XmlSelection!.ToUtf8Bytes());
            innerXml.ShouldContain("<Reference>INV-99</Reference>",Shouldly.Case.Sensitive);
        }

        // 2. Signing enforces Profile.RequiredTransforms & Profile.IdAttributeRule (rejects Enveloped default profile on Enveloping/Base64)
        XmlSecurityException badProfileXml = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlStreamingSignature.SignEnvelopingXml(unqualifiedXml, "obj-bad", _credentials, new XmlSigningOptions { KeyName = "k1" }));
        badProfileXml.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        XmlSecurityException badProfileB64 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlStreamingSignature.SignEnvelopingBase64("abc"u8, "obj-bad-b64", _credentials, new XmlSigningOptions { KeyName = "k1" }));
        badProfileB64.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        var wsuEnvelopingBadRule = new XmlSignatureProfile(
            "bad-wsu-rule/v1",
            [XmlSignatureAlgorithm.RsaSha256],
            [XmlDigestAlgorithm.Sha256],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
            XmlIdAttributeRule.WsuId,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: false,
            allowDetachedReferences: false);
        XmlSecurityException badIdRule = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlStreamingSignature.SignEnvelopingXml(unqualifiedXml, "obj-bad-rule", _credentials, new XmlSigningOptions { Profile = wsuEnvelopingBadRule }));
        badIdRule.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 3. SignMultiReferenceAsync rejects overlapping placement inside a signed target
        byte[] overlapDoc = Encoding.UTF8.GetBytes("<Root xmlns=\"urn:example:r\" Id=\"r1\"><Child>data</Child></Root>");
        var rootTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Root", "urn:example:r"), XmlIdAttributeRule.Id);
        XmlSecurityException overlapEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.SignMultiReferenceAsync(overlapDoc, [rootTarget], rootTarget, _credentials));
        overlapEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);

        // 4. PipeWriter completed early by reader fails closed with IOException instead of silent truncation
        var earlyPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1024, resumeWriterThreshold: 512));
        await earlyPipe.Reader.CompleteAsync();
        byte[] largeXml = Encoding.UTF8.GetBytes("<Batch>" + new string('x', 40 * 1024) + "</Batch>");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(async () =>
            await XmlStreamingSignature.SignEnvelopedAsync(CreateChunkedPipe(largeXml, 4096).Reader, earlyPipe.Writer, XmlTargetSelector.WholeDocument, _credentials));

        // 5. Detached XML verification binds strictly to SignedInfo's empty PrefixList (not caller's signing-time prefixes)
        byte[] xmlWithUnusedNs = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:example:d\" xmlns:ext=\"urn:example:ext\"><Val>1</Val></Doc>");
        byte[] sigNoPrefixList = await XmlStreamingSignature.SignDetachedAsync(
            [XmlDetachedResource.FromXml("urn:example:nopfx", xmlWithUnusedNs)],
            _credentials);
        using VerifiedXmlSignatureBundle verNoPfx = await XmlStreamingSignature.VerifyDetachedAsync(
            sigNoPrefixList,
            [XmlDetachedResource.FromXml("urn:example:nopfx", xmlWithUnusedNs, inclusiveNamespacePrefixes: ["ext"])],
            _trustPolicy);
        verNoPfx.References.ShouldHaveSingleItem();
    }

    private static Pipe CreateChunkedPipe(byte[] data, int chunkSize)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            Span<byte> span = pipe.Writer.GetSpan(len);
            data.AsSpan(offset, len).CopyTo(span);
            pipe.Writer.Advance(len);
        }
        pipe.Writer.Complete();
        return pipe;
    }

    private static ReadOnlySequence<byte> BuildChunkedSequence(byte[] data, int chunkSize)
    {
        if (data.Length <= chunkSize)
            return new ReadOnlySequence<byte>(data);

        Seg? first = null;
        Seg? current = null;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            var seg = new Seg(data.AsSpan(offset, len).ToArray());
            if (first is null) first = seg;
            else current!.SetNext(seg);
            current = seg;
        }
        return new ReadOnlySequence<byte>(first!, 0, current!, current!.Memory.Length);
    }

    private sealed class Seg : ReadOnlySequenceSegment<byte>
    {
        public Seg(ReadOnlyMemory<byte> mem) => Memory = mem;

        public void SetNext(Seg next)
        {
            next.RunningIndex = RunningIndex + Memory.Length;
            Next = next;
        }
    }

    private sealed class ShortReadNonSeekableStream(byte[] data, int chunkSize) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int rem = data.Length - _pos;
            if (rem <= 0) return 0;
            int n = Math.Min(Math.Min(rem, buffer.Length), chunkSize);
            data.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(Read(buffer.Span));
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class WriteOnlyNonSeekableStream : Stream
    {
        private readonly MemoryStream _inner = new();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _inner.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
        public byte[] ToArray() => _inner.ToArray();
    }

    [Test]
    public async Task L02_EnvelopingLargeEscapedBase64Object_And_Over16CandidateCerts_VerifyCleanly()
    {
        // Large (> 4096 B) Base64 ds:Object with XML character reference escaping to exercise HashAndExtractBase64Object scratch path.
        byte[] binary = new byte[4500];
        RandomNumberGenerator.Fill(binary);

        using var nonSeekDest = new WriteOnlyNonSeekableStream();
        await XmlStreamingSignature.SignEnvelopingBase64Async(new MemoryStream(binary), nonSeekDest, "obj-big", _credentials);
        string signedXml = Encoding.UTF8.GetString(nonSeekDest.ToArray());
        // Escape first 'A' or '+' or '=' or first character as a numeric char ref so ValueIsEscaped is true while decoded Base64 stays identical.
        string objOpen = "<ds:Object Id=\"obj-big\">";
        int objStart = signedXml.IndexOf(objOpen, StringComparison.Ordinal);
        if (objStart < 0)
        {
            objOpen = "<Object Id=\"obj-big\">";
            objStart = signedXml.IndexOf(objOpen, StringComparison.Ordinal);
        }
        (objStart >= 0).ShouldBeTrue($"Could not find Object start tag in enveloping signature: {signedXml[..Math.Min(300, signedXml.Length)]}");
        int payloadStart = objStart + objOpen.Length;
        char firstChar = signedXml[payloadStart];
        string escapedXml = signedXml[..payloadStart] + $"&#{(int)firstChar};" + signedXml[(payloadStart + 1)..];
        // Strip unsigned KeyInfo (unprefixed <KeyInfo> from BuildStandaloneSignatureUtf8 or <ds:KeyInfo>)
        // so VerifyEnvelopingAsync evaluates all 19 candidate certs through StackList.
        int kiStart = escapedXml.IndexOf("<ds:KeyInfo", StringComparison.Ordinal);
        string kiCloseTag = "</ds:KeyInfo>";
        if (kiStart < 0)
        {
            kiStart = escapedXml.IndexOf("<KeyInfo", StringComparison.Ordinal);
            kiCloseTag = "</KeyInfo>";
        }
        int kiEnd = kiStart >= 0 ? escapedXml.IndexOf(kiCloseTag, kiStart, StringComparison.Ordinal) : -1;
        (kiStart >= 0 && kiEnd > kiStart).ShouldBeTrue("Expected KeyInfo element in enveloping signature to strip.");
        escapedXml = escapedXml[..kiStart] + escapedXml[(kiEnd + kiCloseTag.Length)..];
        byte[] escapedBytes = Encoding.UTF8.GetBytes(escapedXml);

        // Build trust policy with > 16 candidate certificates so StackList overflows InlineBuffer16 into ArrayPool (clearOnReturn: true).
        var extraKeys = new List<RSA>();
        var extraCerts = new List<X509Certificate2>();
        try
        {
            for (int i = 0; i < 18; i++)
            {
                RSA k = RSA.Create(2048);
                extraKeys.Add(k);
                var req = new CertificateRequest($"CN=extra-{i}.stx.invalid", k, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
                extraCerts.Add(req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30)));
            }
            extraCerts.Add(_cert);
            var manyCertPolicy = new PinnedCertificateTrustPolicy(extraCerts, requireDigitalSignatureKeyUsage: true);

            // Default MaxCandidateVerificationAttempts (16) fails closed before trying the 19th candidate cert.
            XmlSecurityException capEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await XmlStreamingSignature.VerifyEnvelopingAsync(
                    escapedBytes,
                    "obj-big",
                    XmlEnvelopingObjectKind.Base64Binary,
                    manyCertPolicy));
            capEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
            capEx.FailureCode.ShouldBe("CXML_SEC_CANDIDATE_KEY_LIMIT");

            // With raised MaxCandidateVerificationAttempts, VerifyEnvelopingAsync evaluates all 19 candidate certs through StackList.
            var expandedOptions = new XmlVerificationOptions
            {
                Profile = XmlSignatureProfile.EnvelopingBase64RsaSha256V1,
                Limits = new XmlSecurityLimits { MaxCandidateVerificationAttempts = 32 },
            };
            using VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyEnvelopingAsync(
                escapedBytes,
                "obj-big",
                XmlEnvelopingObjectKind.Base64Binary,
                manyCertPolicy,
                expandedOptions);
            VerifiedXmlReference objRef = bundle.GetReference("#obj-big");
            objRef.BinarySelection.ShouldNotBeNull();
            objRef.BinarySelection!.ToArray().ShouldBe(binary);
        }
        finally
        {
            foreach (X509Certificate2 c in extraCerts)
                if (!ReferenceEquals(c, _cert)) c.Dispose();
            foreach (RSA k in extraKeys)
                k.Dispose();
        }
    }

    private sealed class EnvelopingSignXmlInteropFactAttribute : TestAttribute, IApplyToTest
    {
        public new void ApplyToTest(Test test)
        {
            base.ApplyToTest(test);
            string? py = SignXmlInteropTests.TryProbeSignXmlPython(out bool explicitEnv);
            if (!explicitEnv && py is null)
            {
                test.RunState = RunState.Ignored;
                test.Properties.Set(PropertyNames.SkipReason, "Python SignXML/lxml interop runtime not provisioned (set STX_SIGNXML_PYTHON to require).");
            }
        }
    }
}

[XmlSerializable(typeof(SignedOrderDto))]
public sealed partial class StreamingSignOrderContext : XmlSerializerContext
{
}
