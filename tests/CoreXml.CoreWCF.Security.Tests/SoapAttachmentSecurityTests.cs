using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Healthcare.Contracts.Tefca;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Security.Tests;

internal static class AttTestNames
{
    internal const string Ns = "urn:example:att:service";
    internal const string ProvideAction = TefcaNamespaces.Iti80Action;
    internal const string ProvideReplyAction = TefcaNamespaces.Iti80ReplyAction;
}

[MessageContract(IsWrapped = false)]
public sealed class AttProvideRequestMessage
{
    [MessageBodyMember(Name = "ProvideAndRegisterDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti80ProvideAndRegisterDocumentSetRequest Body { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class AttProvideReplyMessage
{
    [MessageBodyMember(Name = "AttachmentReceipt", Namespace = AttTestNames.Ns)]
    public string Value { get; set; } = null!;
}

[ServiceContract(Namespace = AttTestNames.Ns)]
public interface IAttStockService
{
    [OperationContract(Action = AttTestNames.ProvideAction, ReplyAction = AttTestNames.ProvideReplyAction)]
    [XmlSerializerFormat]
    AttProvideReplyMessage Provide(AttProvideRequestMessage request);
}

[ServiceContract(Namespace = AttTestNames.Ns)]
public interface IAttReflectionService
{
    [OperationContract(Action = AttTestNames.ProvideAction, ReplyAction = AttTestNames.ProvideReplyAction)]
    [XmlSerializerFormat]
    [UseCoreXml]
    AttProvideReplyMessage Provide(AttProvideRequestMessage request);
}

[ServiceContract(Namespace = AttTestNames.Ns)]
public interface IAttGeneratedService
{
    [OperationContract(Action = AttTestNames.ProvideAction, ReplyAction = AttTestNames.ProvideReplyAction)]
    [XmlSerializerFormat]
    [UseCoreXml(typeof(TefcaXmlContext))]
    AttProvideReplyMessage Provide(AttProvideRequestMessage request);
}

public sealed class AttRecorder
{
    private int _calls;
    public int Calls => Volatile.Read(ref _calls);
    public int LastDtoDocCount { get; set; }
    public int LastVerifiedAttCount { get; set; }
    public string? LastDoc1Sha256 { get; set; }
    public string? LastDoc2Sha256 { get; set; }

    public void Reset()
    {
        Interlocked.Exchange(ref _calls, 0);
        LastDtoDocCount = 0;
        LastVerifiedAttCount = 0;
        LastDoc1Sha256 = null;
        LastDoc2Sha256 = null;
    }

    public void Increment() => Interlocked.Increment(ref _calls);
}

public sealed class AttDispatchService(IHttpContextAccessor accessor, AttRecorder recorder)
    : IAttStockService, IAttReflectionService, IAttGeneratedService
{
    public AttProvideReplyMessage Provide(AttProvideRequestMessage request)
    {
        recorder.Increment();
        HttpContext http = accessor.HttpContext ?? throw new InvalidOperationException("Missing HttpContext.");
        AuthenticatedSoapAttachmentsContext attCtx = http.Features.Get<AuthenticatedSoapAttachmentsContext>()
            ?? throw new InvalidOperationException("Missing AuthenticatedSoapAttachmentsContext.");

        if (request.Body.Documents is null || request.Body.Documents.Count != 2 || attCtx.Package.Attachments.Count != 2)
            throw new InvalidOperationException("Expected two authenticated documents.");

        // Prove DTO consumed the exact authenticated attachment bytes for both documents!
        for (int i = 0; i < request.Body.Documents.Count; i++)
        {
            var dtoDoc = request.Body.Documents[i];
            if (!attCtx.Package.TryGetAttachmentByDocumentId(dtoDoc.Id!, out VerifiedSoapAttachment? verified) || verified is null)
                throw new InvalidOperationException($"Missing verified attachment for Document '{dtoDoc.Id}'.");

            byte[] dtoSha = SHA256.HashData(dtoDoc.Content!);
            if (!dtoSha.AsSpan().SequenceEqual(verified.PayloadSha256.Span))
                throw new InvalidOperationException($"Digest mismatch between DTO and verified attachment '{dtoDoc.Id}'.");
        }

        recorder.LastDtoDocCount = request.Body.Documents.Count;
        recorder.LastVerifiedAttCount = attCtx.Package.Attachments.Count;
        recorder.LastDoc1Sha256 = Convert.ToHexStringLower(attCtx.Package.Attachments[0].PayloadSha256.Span);
        recorder.LastDoc2Sha256 = Convert.ToHexStringLower(attCtx.Package.Attachments[1].PayloadSha256.Span);
        return new AttProvideReplyMessage { Value = $"ok:{attCtx.Package.Attachments.Count}" };
    }
}

public sealed class SoapAttachmentSecurityTests
{
    [TestCase(SoapAttachmentSecurityModel.SwaContentOnly,WsSecurityProtectionMode.SignedOnly,false,false,SoapAttachmentTransferEncoding.Binary)]
    [TestCase(SoapAttachmentSecurityModel.SwaContentOnly,WsSecurityProtectionMode.SignThenEncrypt,true,false,SoapAttachmentTransferEncoding.Binary)]
    [TestCase(SoapAttachmentSecurityModel.SwaComplete,WsSecurityProtectionMode.SignedOnly,true,false,SoapAttachmentTransferEncoding.Base64)]
    [TestCase(SoapAttachmentSecurityModel.SwaComplete,WsSecurityProtectionMode.SignThenEncrypt,true,true,SoapAttachmentTransferEncoding.Binary)]
    [TestCase(SoapAttachmentSecurityModel.MtomXopBinaryOptimized,WsSecurityProtectionMode.SignedOnly,true,false,SoapAttachmentTransferEncoding.Binary)]
    [TestCase(SoapAttachmentSecurityModel.MtomXopBinaryOptimized,WsSecurityProtectionMode.SignedOnly,false,true,SoapAttachmentTransferEncoding.EightBit)]
    [TestCase(SoapAttachmentSecurityModel.MtomXopBinaryOptimized,WsSecurityProtectionMode.SignThenEncrypt,true,true,SoapAttachmentTransferEncoding.Binary)]
    public async Task TwoDocument_AllModels_Reordered_NonSeekable_TextAndBinary_RoundTrip(
        SoapAttachmentSecurityModel model,
        WsSecurityProtectionMode mode,
        bool reverseOrder,
        bool attachmentsBeforeRoot,
        SoapAttachmentTransferEncoding transferEncoding)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var senderRsa = RSA.Create(2048);
        using var receiverRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = CreateSelfSigned(senderRsa, "CN=att-sender.invalid", now);
        using X509Certificate2 receiverCert = CreateSelfSigned(receiverRsa, "CN=att-receiver.invalid", now);

        byte[] doc1 = TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(4096);
        byte[] doc2 = TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(8192);
        string doc1Marker = Encoding.UTF8.GetString(doc1, 0, Math.Min(48, doc1.Length));

        SoapAttachmentSecurityProfile profile = (model, mode) switch
        {
            (SoapAttachmentSecurityModel.SwaContentOnly, WsSecurityProtectionMode.SignedOnly) => SoapAttachmentSecurityProfile.SwaContentOnlySignedV1,
            (SoapAttachmentSecurityModel.SwaContentOnly, WsSecurityProtectionMode.SignThenEncrypt) => SoapAttachmentSecurityProfile.SwaContentOnlySignThenEncryptV1,
            (SoapAttachmentSecurityModel.SwaComplete, WsSecurityProtectionMode.SignedOnly) => SoapAttachmentSecurityProfile.SwaCompleteSignedV1,
            (SoapAttachmentSecurityModel.SwaComplete, WsSecurityProtectionMode.SignThenEncrypt) => SoapAttachmentSecurityProfile.SwaCompleteSignThenEncryptV1,
            (SoapAttachmentSecurityModel.MtomXopBinaryOptimized, WsSecurityProtectionMode.SignedOnly) => SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
            (SoapAttachmentSecurityModel.MtomXopBinaryOptimized, WsSecurityProtectionMode.SignThenEncrypt) => SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1,
            _ => throw new ArgumentOutOfRangeException(nameof(model), model, "Unsupported attachment security profile combination."),
        };

        byte[] soapEnvelope = BuildTwoDocSoap12Envelope(
            "https://gateway.example.invalid/documents",
            AttTestNames.ProvideAction,
            $"urn:uuid:att-{model}-{mode}-{reverseOrder}-{attachmentsBeforeRoot}",
            includeXop: model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized);

        SoapAttachmentInput[] inputs =
        [
            new SoapAttachmentInput
            {
                ContentId = "doc-1@example.invalid",
                DocumentId = "urn:uuid:doc-1",
                ContentType = "text/xml; charset=utf-8",
                TransferEncoding = transferEncoding,
                AdditionalHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Disposition"] = "attachment; filename=\"ccda-1.xml\"",
                    ["Content-Description"] = "Synthetic Document 1",
                },
                PayloadBytes = doc1,
            },
            new SoapAttachmentInput
            {
                ContentId = "doc-2@example.invalid",
                DocumentId = "urn:uuid:doc-2",
                ContentType = "application/octet-stream",
                TransferEncoding = transferEncoding,
                AdditionalHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Disposition"] = "attachment; filename=\"ccda-2.bin\"",
                    ["Content-Description"] = "Synthetic Document 2",
                },
                PayloadStream = new NonSeekableChunkedStream(doc2, 512),
            },
        ];

        using var wireStream = new MemoryStream();
        string contentType = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            soapEnvelope,
            inputs,
            wireStream,
            new SoapAttachmentProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                EncryptionRecipient = mode == WsSecurityProtectionMode.SignThenEncrypt
                    ? XmlEncryptionRecipient.FromCertificate(receiverCert, "recv-att-key")
                    : null,
                TimeProvider = clock,
                ReverseAttachmentOrder = reverseOrder,
                PlaceAttachmentsBeforeRoot = attachmentsBeforeRoot,
            });

        byte[] wireBytes = wireStream.ToArray();
        if (mode == WsSecurityProtectionMode.SignThenEncrypt)
        {
            string wireText = Encoding.UTF8.GetString(wireBytes);
            wireText.ShouldContain("CipherReference",Case.Sensitive);
            wireText.ShouldNotContain(doc1Marker,Case.Sensitive);
        }

        // Validate from a strictly NON-SEEKABLE chunked stream (512-byte chunks)!
        using var nonSeekable = new NonSeekableChunkedStream(wireBytes, 512);
        using ValidatedSoapAttachmentPackage pkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
            nonSeekable,
            contentType,
            new SoapAttachmentValidationOptions
            {
                Profile = profile,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: true, timeProvider: clock),
                DecryptionKeyResolver = mode == WsSecurityProtectionMode.SignThenEncrypt
                    ? StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "recv-att-key")
                    : null,
                ReplayCache = new BoundedMemoryReplayCache(32),
                TimeProvider = clock,
                AllowedActions = [AttTestNames.ProvideAction],
            });

        pkg.Attachments.Count.ShouldBe(2);
        pkg.SoapContext.SoapBodyIsProtected.ShouldBeTrue();
        pkg.SoapContext.VerifiedAction.ShouldBe(AttTestNames.ProvideAction);

        pkg.TryGetAttachmentByContentId("doc-1@example.invalid", out VerifiedSoapAttachment? v1).ShouldBeTrue();
        pkg.TryGetAttachmentByContentId("cid:doc-2@example.invalid", out VerifiedSoapAttachment? v2).ShouldBeTrue();
        v1.ShouldNotBeNull();
        v2.ShouldNotBeNull();

        v1!.ToArray().ShouldBe(doc1);
        v2!.ToArray().ShouldBe(doc2);
        v1.PayloadSha256.ToArray().ShouldBe(SHA256.HashData(doc1));
        v2.PayloadSha256.ToArray().ShouldBe(SHA256.HashData(doc2));
        v1.WasEncrypted.ShouldBe(mode == WsSecurityProtectionMode.SignThenEncrypt);

        if (model == SoapAttachmentSecurityModel.SwaComplete)
        {
            v1.ContentType.ShouldBe("text/xml; charset=utf-8");
            v1.Headers["Content-Disposition"].ShouldBe("attachment; filename=\"ccda-1.xml\"");
            v2.Headers["Content-Description"].ShouldBe("Synthetic Document 2");
        }

        if (model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized)
        {
            pkg.TryGetAttachmentByDocumentId("urn:uuid:doc-1", out VerifiedSoapAttachment? byDoc1).ShouldBeTrue();
            pkg.TryGetAttachmentByDocumentId("urn:uuid:doc-2", out VerifiedSoapAttachment? byDoc2).ShouldBeTrue();
            byDoc1.ShouldBeSameAs(v1);
            byDoc2.ShouldBeSameAs(v2);
        }
    }
    [TestCase(WsSecurityProtectionMode.SignedOnly)]
    [TestCase(WsSecurityProtectionMode.SignThenEncrypt)]
    public async Task CoreWcf_StockReflectionAndGenerated_MtomXop_EndToEnd(WsSecurityProtectionMode mode)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var senderRsa = RSA.Create(2048);
        using var serverRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = CreateSelfSigned(senderRsa, "CN=xds-sender.invalid", now);
        using X509Certificate2 serverCert = CreateSelfSigned(serverRsa, "CN=xds-server.invalid", now);

        SoapAttachmentSecurityProfile profile = mode == WsSecurityProtectionMode.SignedOnly
            ? SoapAttachmentSecurityProfile.MtomXopBinarySignedV1
            : SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1;

        var recorder = new AttRecorder();
        var serverOpts = new SoapAttachmentValidationOptions
        {
            Profile = profile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: true, timeProvider: clock),
            DecryptionKeyResolver = mode == WsSecurityProtectionMode.SignThenEncrypt
                ? StaticRsaDecryptionKeyResolver.FromCertificate(serverCert, "xds-server-key")
                : null,
            ReplayCache = new BoundedMemoryReplayCache(64),
            TimeProvider = clock,
            AllowedActions = [AttTestNames.ProvideAction],
        };

        await using WebApplication app = await StartHostAsync(serverOpts, recorder);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };

        byte[] doc1 = TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(4096);
        byte[] doc2 = TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(8192);
        Iti80ProvideAndRegisterDocumentSetRequest dto = XdsMetadataFixtures.Provide(doc1, doc2);
        string doc1Id = dto.Documents![0].Id!;
        string doc2Id = dto.Documents[1].Id!;

        // Serialize DTO once with empty placeholders replaced by <xop:Include href="cid:..."/> (just like XdsWire!)
        string rawBodyXml = CoreXml.XmlSerializer.Serialize(dto, TefcaXmlContext.Default);
        string b64Doc1 = Convert.ToBase64String(doc1);
        string b64Doc2 = Convert.ToBase64String(doc2);
        string xopBodyXml = rawBodyXml
            .Replace(b64Doc1, "<xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:xds-doc-1@example.invalid\"/>", StringComparison.Ordinal)
            .Replace(b64Doc2, "<xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:xds-doc-2@example.invalid\"/>", StringComparison.Ordinal);
        xopBodyXml.ShouldNotContain(b64Doc1,Case.Sensitive);

        foreach (string dispatchMode in new[] { "stock", "reflection", "generated" })
        {
            recorder.Reset();
            var endpoint = new Uri(new Uri(app.Urls.Single()), "/" + dispatchMode);
            byte[] plainEnv = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                $"<s:Header><a:Action s:mustUnderstand=\"1\">{AttTestNames.ProvideAction}</a:Action>" +
                $"<a:To s:mustUnderstand=\"1\">{endpoint.AbsoluteUri}</a:To>" +
                $"<a:MessageID>urn:uuid:iti80-{mode}-{dispatchMode}</a:MessageID></s:Header>" +
                $"<s:Body>{xopBodyXml}</s:Body></s:Envelope>");

            using var ms = new MemoryStream();
            string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                plainEnv,
                [
                    new SoapAttachmentInput { ContentId = "xds-doc-1@example.invalid", DocumentId = doc1Id, PayloadBytes = doc1 },
                    new SoapAttachmentInput { ContentId = "xds-doc-2@example.invalid", DocumentId = doc2Id, PayloadBytes = doc2 },
                ],
                ms,
                new SoapAttachmentProtectionOptions
                {
                    Profile = profile,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    EncryptionRecipient = mode == WsSecurityProtectionMode.SignThenEncrypt
                        ? XmlEncryptionRecipient.FromCertificate(serverCert, "xds-server-key")
                        : null,
                    TimeProvider = clock,
                    ReverseAttachmentOrder = true, // reversed MIME order like XdsWire!
                });

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(ms.ToArray()) };
            req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(ct);
            using HttpResponseMessage resp = await http.SendAsync(req);
            string respText = await resp.Content.ReadAsStringAsync();
            (resp.StatusCode == HttpStatusCode.OK).ShouldBeTrue($"dispatchMode={dispatchMode} status={resp.StatusCode} body={respText}");
            recorder.Calls.ShouldBe(1);
            recorder.LastDtoDocCount.ShouldBe(2);
            recorder.LastVerifiedAttCount.ShouldBe(2);
            respText.ShouldContain("ok:2",Case.Sensitive);
        }

        // Negative over Kestrel: tamper 1 byte in attachment #2 -> 401 SOAP 1.2 fault, 0 dispatches!
        recorder.Reset();
        var genEp = new Uri(new Uri(app.Urls.Single()), "/generated");
        byte[] plainNeg = Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            $"<s:Header><a:Action s:mustUnderstand=\"1\">{AttTestNames.ProvideAction}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{genEp.AbsoluteUri}</a:To>" +
            $"<a:MessageID>urn:uuid:iti80-tamper-{mode}</a:MessageID></s:Header>" +
            $"<s:Body>{xopBodyXml}</s:Body></s:Envelope>");
        using var negMs = new MemoryStream();
        string negCt = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            plainNeg,
            [
                new SoapAttachmentInput { ContentId = "xds-doc-1@example.invalid", DocumentId = doc1Id, PayloadBytes = doc1 },
                new SoapAttachmentInput { ContentId = "xds-doc-2@example.invalid", DocumentId = doc2Id, PayloadBytes = doc2 },
            ],
            negMs,
            new SoapAttachmentProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                EncryptionRecipient = mode == WsSecurityProtectionMode.SignThenEncrypt
                    ? XmlEncryptionRecipient.FromCertificate(serverCert, "xds-server-key")
                    : null,
                TimeProvider = clock,
            });

        byte[] tamperedWire = negMs.ToArray();
        string negBoundary = CoreXml.Mtom.XmlMultipartContentType.Parse(negCt).Boundary;
        int closingIdx = tamperedWire.AsSpan().LastIndexOf(Encoding.ASCII.GetBytes("\r\n--" + negBoundary + "--"));
        closingIdx.ShouldBeGreaterThan(10);
        tamperedWire[closingIdx - 10] ^= 0xFF; // flip byte in final attachment body (before closing boundary)
        using var badReq = new HttpRequestMessage(HttpMethod.Post, genEp) { Content = new ByteArrayContent(tamperedWire) };
        badReq.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(negCt);
        using HttpResponseMessage badResp = await http.SendAsync(badReq);
        badResp.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        recorder.Calls.ShouldBe(0);
    }

    [Test]
    public async Task NegativeMatrix_Holdback_DiskSpillCleanup_And_CancellationRecovery()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var senderRsa = RSA.Create(2048);
        using var receiverRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = CreateSelfSigned(senderRsa, "CN=neg-att-sender.invalid", now);
        using X509Certificate2 receiverCert = CreateSelfSigned(receiverRsa, "CN=neg-att-receiver.invalid", now);

        string stagingDir = Path.Combine(Path.GetTempPath(), "stx-att-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        try
        {
            // Force spill-to-disk for anything > 1024 bytes so every test exercises real disk staging + cleanup!
            var spillLimits = new SoapAttachmentLimits
            {
                MaxInMemoryPartBytes = 1024,
                MaxRetainedMemoryBytes = 2048,
                MaxTotalStagingBytes = 1024 * 1024,
                StagingDirectory = stagingDir,
            };

            byte[] doc1 = TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(4096);
            byte[] doc2 = TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(6144);

            SoapAttachmentValidationOptions MakeValOpts(SoapAttachmentSecurityProfile p, SoapAttachmentLimits? lim = null) => new()
            {
                Profile = p,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: true, timeProvider: clock),
                DecryptionKeyResolver = p.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt
                    ? StaticRsaDecryptionKeyResolver.FromCertificate(receiverCert, "neg-recv-key")
                    : null,
                ReplayCache = new AlwaysAcceptReplayCache(),
                TimeProvider = clock,
                Limits = lim ?? spillLimits,
            };

            async Task<(byte[] Wire, string ContentType)> BuildWireAsync(SoapAttachmentSecurityProfile p, string boundary = "stx-neg-bnd")
            {
                using var ms = new MemoryStream();
                byte[] env = BuildTwoDocSoap12Envelope(
                    "https://gw.invalid/docs",
                    AttTestNames.ProvideAction,
                    "urn:uuid:neg-" + Guid.NewGuid().ToString("N"),
                    includeXop: p.Model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized);
                string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                    env,
                    [
                        new SoapAttachmentInput
                        {
                            ContentId = "doc-1@example.invalid",
                            ContentType = "text/xml",
                            AdditionalHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Disposition"] = "attachment; filename=\"d1.xml\"" },
                            PayloadBytes = doc1,
                        },
                        new SoapAttachmentInput
                        {
                            ContentId = "doc-2@example.invalid",
                            ContentType = "application/octet-stream",
                            AdditionalHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Disposition"] = "attachment; filename=\"d2.bin\"" },
                            PayloadBytes = doc2,
                        },
                    ],
                    ms,
                    new SoapAttachmentProtectionOptions
                    {
                        Profile = p,
                        SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                        EncryptionRecipient = p.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt
                            ? XmlEncryptionRecipient.FromCertificate(receiverCert, "neg-recv-key")
                            : null,
                        TimeProvider = clock,
                        Boundary = boundary,
                    });
                return (ms.ToArray(), ct);
            }

            // 1. Verify disk spill works AND Dispose() cleans up all staging files!
            (byte[] validMtom, string validMtomCt) = await BuildWireAsync(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1);
            using (ValidatedSoapAttachmentPackage spilledPkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
                new NonSeekableChunkedStream(validMtom, 512), validMtomCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1)))
            {
                (spilledPkg.DiskStagingBytes > 0).ShouldBeTrue();
                spilledPkg.Attachments.ShouldAllMatch(a => a.WasSpilledToDisk.ShouldBeTrue());
                Directory.GetFiles(stagingDir).Length.ShouldBe(2);
            }
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 2. Swapped bytes between Document 1 and Document 2 -> rejected + 0 staging files left!
            string mtomStr = Encoding.UTF8.GetString(validMtom);
            string swapped = mtomStr
                .Replace("Content-ID: <doc-1@example.invalid>", "Content-ID: <TEMP_SWAP>", StringComparison.Ordinal)
                .Replace("Content-ID: <doc-2@example.invalid>", "Content-ID: <doc-1@example.invalid>", StringComparison.Ordinal)
                .Replace("Content-ID: <TEMP_SWAP>", "Content-ID: <doc-2@example.invalid>", StringComparison.Ordinal);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(swapped)), validMtomCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1)));
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 3. Duplicate Content-ID -> CXML_ATT_DUPLICATE_CONTENT_ID + 0 staging files!
            string dupCid = mtomStr.Replace("Content-ID: <doc-2@example.invalid>", "Content-ID: <doc-1@example.invalid>", StringComparison.Ordinal);
            XmlSecurityException dupEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(dupCid)), validMtomCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1)));
            dupEx.FailureCode.ShouldBe("CXML_ATT_DUPLICATE_CONTENT_ID");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 4. Missing Content-ID header -> CXML_ATT_MISSING_CONTENT_ID + 0 staging files!
            string noCid = mtomStr.Replace("Content-ID: <doc-2@example.invalid>\r\n", "", StringComparison.Ordinal);
            XmlSecurityException noCidEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(noCid)), validMtomCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1)));
            noCidEx.FailureCode.ShouldBe("CXML_ATT_MISSING_CONTENT_ID");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 5. Altered protected MIME header under SwaComplete -> rejected + 0 staging files!
            (byte[] swaComplete, string swaCompleteCt) = await BuildWireAsync(SoapAttachmentSecurityProfile.SwaCompleteSignedV1);
            string tamperedHdr = Encoding.UTF8.GetString(swaComplete).Replace("filename=\"d1.xml\"", "filename=\"evil.exe\"", StringComparison.Ordinal);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(tamperedHdr)), swaCompleteCt, MakeValOpts(SoapAttachmentSecurityProfile.SwaCompleteSignedV1)));
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 6. Invalid AES-256-GCM tag on encrypted attachment #2 (holdback: attachment #1 never published, 0 staging files!)
            (byte[] encWire, string encCt) = await BuildWireAsync(SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1);
            byte[] badTag = encWire.ToArray();
            badTag[^40] ^= 0x80;
            XmlSecurityException gcmEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(badTag), encCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1)));
            gcmEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 7. Late truncation (cut off closing boundary mid-part #2 -> holdback + 0 staging files!)
            byte[] truncated = validMtom[..(validMtom.Length - 200)];
            XmlSecurityException truncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new NonSeekableChunkedStream(truncated, 512), validMtomCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1)));
            truncEx.FailureCode.ShouldBe("CXML_ATT_TRUNCATED_MULTIPART");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 8. Over-budget limits: MaxParts & MaxDecodedBytesPerPart -> LimitExceeded + 0 staging files!
            var tinyParts = new SoapAttachmentLimits { MaxParts = 2, StagingDirectory = stagingDir };
            XmlSecurityException partsEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(validMtom), validMtomCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1, tinyParts)));
            partsEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            var tinyPartSize = new SoapAttachmentLimits { MaxDecodedBytesPerPart = 2048, MaxAggregateDecodedBytes = 4096, StagingDirectory = stagingDir };
            XmlSecurityException sizeEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(validMtom), validMtomCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1, tinyPartSize)));
            sizeEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 9. Cancellation mid-stream -> OperationCanceledException + 0 staging files left!
            using var cts = new CancellationTokenSource();
            using var cancelStream = new CancellingChunkedStream(validMtom, 512, cancelAfterBytes: validMtom.Length / 2, cts);
            await Should.ThrowAsync<OperationCanceledException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(cancelStream, validMtomCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1), cts.Token));
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 10. External CipherReference URI (http://...) -> rejected with ZERO outbound fetch!
            string externalRef = Encoding.UTF8.GetString(encWire).Replace("URI=\"cid:doc-1@example.invalid\"", "URI=\"http://127.0.0.1:1/secret\"", StringComparison.Ordinal);
            XmlSecurityException extEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(externalRef)), encCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1)));
            extEx.FailureCode.ShouldBe("CXML_ATT_EXTERNAL_CIPHER_REF");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 11. cid: still rejected on non-attachment XmlSignatureProfile!
            XmlDetachedResource cidRes = XmlDetachedResource.ForAttachmentContentId("cid:doc-1@example.invalid", new byte[] { 1, 2, 3 });
            XmlSecurityException cidGateEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await XmlStreamingSignature.SignDetachedAsync(
                    [cidRes],
                    XmlSigningCredentials.FromCertificate(senderCert),
                    new XmlSigningOptions { Profile = XmlSignatureProfile.DetachedRsaSha256V1 }));
            cidGateEx.FailureCode.ShouldBe("CXML_SEC_CID_REQUIRES_ATTACHMENT_PROFILE");

            // 12. EncryptSoapBody = true full round-trip AND plaintext-body downgrade rejection!
            var encBodyAndAttProfile = new SoapAttachmentSecurityProfile(
                "stx-mtom-enc-body-and-att/v1",
                SoapAttachmentSecurityModel.MtomXopBinaryOptimized,
                WsSecurityProtectionMode.SignThenEncrypt,
                encryptSoapBody: true);
            (byte[] encBothWire, string encBothCt) = await BuildWireAsync(encBodyAndAttProfile);
            string encBothText = Encoding.UTF8.GetString(encBothWire);
            encBothText.ShouldNotContain("urn:uuid:doc-1",Case.Sensitive); // <s:Body> itself is encrypted!
            using (ValidatedSoapAttachmentPackage bothPkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
                new NonSeekableChunkedStream(encBothWire, 512), encBothCt, MakeValOpts(encBodyAndAttProfile)))
            {
                bothPkg.SoapContext.WasEncrypted.ShouldBeTrue();
                bothPkg.Attachments.Count.ShouldBe(2);
                bothPkg.TryGetAttachmentByDocumentId("urn:uuid:doc-1", out VerifiedSoapAttachment? b1).ShouldBeTrue();
                b1!.ToArray().ShouldBe(doc1);
            }
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // Plaintext <s:Body> with encrypted attachments rejected when EncryptSoapBody = true
            XmlSecurityException bodyDowngradeEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(encWire), encCt, MakeValOpts(encBodyAndAttProfile)));
            bodyDowngradeEx.FailureCode.ShouldBe("CXML_WSSEC_ENCRYPTION_REQUIRED");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 13. Strict EncryptedData descriptor allowlist: OAEPparams and duplicate CipherReference rejected!
            string withOaepParams = Encoding.UTF8.GetString(encWire).Replace(
                "<ds:DigestMethod",
                "<xenc:OAEPparams>AAAA</xenc:OAEPparams><ds:DigestMethod",
                StringComparison.Ordinal);
            XmlSecurityException oaepEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(withOaepParams)), encCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1)));
            oaepEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            string dupCipherRef = Encoding.UTF8.GetString(encWire).Replace(
                "<xenc:CipherReference URI=\"cid:doc-1@example.invalid\"/>",
                "<xenc:CipherReference URI=\"http://127.0.0.1:1/evil\"/><xenc:CipherReference URI=\"cid:doc-1@example.invalid\"/>",
                StringComparison.Ordinal);
            XmlSecurityException dupRefEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(dupCipherRef)), encCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1)));
            dupRefEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 14. Duplicate routing header (<a:Action>) rejected fail-closed!
            string dupAction = mtomStr.Replace("</s:Header>", "<a:Action>urn:evil/Action</a:Action></s:Header>", StringComparison.Ordinal);
            XmlSecurityException dupActEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(dupAction)), validMtomCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1)));
            dupActEx.FailureCode.ShouldBe("CXML_WSSEC_DUPLICATE_ACTION");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 15. SwaComplete with empty ProtectedMimeHeaders round-trips cleanly when encrypted!
            var emptyHdrCompleteProfile = new SoapAttachmentSecurityProfile(
                "stx-swa-complete-empty-hdrs/v1",
                SoapAttachmentSecurityModel.SwaComplete,
                WsSecurityProtectionMode.SignThenEncrypt,
                protectedMimeHeaders: []);
            (byte[] emptyHdrWire, string emptyHdrCt) = await BuildWireAsync(emptyHdrCompleteProfile);
            using (ValidatedSoapAttachmentPackage emptyHdrPkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
                new MemoryStream(emptyHdrWire), emptyHdrCt, MakeValOpts(emptyHdrCompleteProfile)))
            {
                emptyHdrPkg.Attachments[0].ToArray().ShouldBe(doc1);
                emptyHdrPkg.Attachments[1].ToArray().ShouldBe(doc2);
            }
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 16. Nested/non-empty <xop:Include> rejected!
            byte[] nestedXopSoap = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                $"<s:Header><a:Action s:mustUnderstand=\"1\">{AttTestNames.ProvideAction}</a:Action><a:To s:mustUnderstand=\"1\">https://gw.invalid/docs</a:To><a:MessageID>urn:uuid:nested-xop</a:MessageID></s:Header>" +
                "<s:Body><xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
                "<xdsb:Document id=\"urn:uuid:doc-1\"><xop:Include href=\"cid:doc-1@example.invalid\"><xop:Include href=\"cid:doc-2@example.invalid\"/></xop:Include></xdsb:Document>" +
                "</xdsb:Req></s:Body></s:Envelope>");
            using var nestedMs = new MemoryStream();
            string nestedCt = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                nestedXopSoap,
                [
                    new SoapAttachmentInput { ContentId = "doc-1@example.invalid", PayloadBytes = doc1 },
                    new SoapAttachmentInput { ContentId = "doc-2@example.invalid", PayloadBytes = doc2 },
                ],
                nestedMs,
                new SoapAttachmentProtectionOptions
                {
                    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    TimeProvider = clock,
                });
            XmlSecurityException nestedEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(nestedMs.ToArray()), nestedCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1)));
            nestedEx.FailureCode.ShouldBe("CXML_ATT_INVALID_XOP_INCLUDE");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 17. Outbound WriteProtectedMultipartAsync maps reader depth/attribute limits to XmlSecurityException (never raw XmlProcessingException)
            XmlSecurityException depthOutEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                    BuildTwoDocSoap12Envelope("https://gw.invalid/docs", AttTestNames.ProvideAction, "urn:uuid:depth-out", includeXop: true),
                    [
                        new SoapAttachmentInput { ContentId = "doc-1@example.invalid", PayloadBytes = doc1 },
                        new SoapAttachmentInput { ContentId = "doc-2@example.invalid", PayloadBytes = doc2 },
                    ],
                    new MemoryStream(),
                    new SoapAttachmentProtectionOptions
                    {
                        Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                        SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                        Limits = new SoapAttachmentLimits { XmlLimits = new XmlSecurityLimits { MaxDepth = 2 } },
                        TimeProvider = clock,
                    }));
            depthOutEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
            depthOutEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_DEPTH");

            XmlSecurityException attrOutEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                    BuildTwoDocSoap12Envelope("https://gw.invalid/docs", AttTestNames.ProvideAction, "urn:uuid:attr-out", includeXop: true),
                    [
                        new SoapAttachmentInput { ContentId = "doc-1@example.invalid", PayloadBytes = doc1 },
                        new SoapAttachmentInput { ContentId = "doc-2@example.invalid", PayloadBytes = doc2 },
                    ],
                    new MemoryStream(),
                    new SoapAttachmentProtectionOptions
                    {
                        Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                        SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                        Limits = new SoapAttachmentLimits { XmlLimits = new XmlSecurityLimits { MaxAttributesPerElement = 1 } },
                        TimeProvider = clock,
                    }));
            attrOutEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
            attrOutEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_ATTRIBUTES");

            // 18. Signed MTOM <s:Body> right at MaxAttributesPerElement survives C14N ancestor xmlns hoisting in VerifyMtomXopBindings
            byte[] boundaryBodySoap = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                $"<s:Header><a:Action s:mustUnderstand=\"1\">{AttTestNames.ProvideAction}</a:Action><a:To s:mustUnderstand=\"1\">https://gw.invalid/docs</a:To><a:MessageID>urn:uuid:hoist-ok</a:MessageID></s:Header>" +
                "<s:Body a1=\"1\" a2=\"2\"><xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
                "<xdsb:Document id=\"urn:uuid:doc-1\"><xop:Include href=\"cid:doc-1@example.invalid\"/></xdsb:Document>" +
                "</xdsb:Req></s:Body></s:Envelope>");
            using var hoistMs = new MemoryStream();
            string hoistCt = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                boundaryBodySoap,
                [new SoapAttachmentInput { ContentId = "doc-1@example.invalid", PayloadBytes = doc1 }],
                hoistMs,
                new SoapAttachmentProtectionOptions
                {
                    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    TimeProvider = clock,
                });
            var tightAttrValOpts = MakeValOpts(
                SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                new SoapAttachmentLimits
                {
                    StagingDirectory = stagingDir,
                    // Signed <s:Body> has wsu:Id + a1 + a2 = 3 wire attributes; C14N hoists xmlns:s and xmlns:wsu (total 5)
                    XmlLimits = new XmlSecurityLimits { MaxAttributesPerElement = 3 },
                });
            using (ValidatedSoapAttachmentPackage hoistPkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
                new MemoryStream(hoistMs.ToArray()), hoistCt, tightAttrValOpts))
            {
                hoistPkg.Attachments.ShouldHaveSingleItem();
                hoistPkg.Attachments[0].ToArray().ShouldBe(doc1);
            }
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 19. Post-C14N leaf reader exceeding secondary MaxAttributes (32) maps to XmlSecurityException (never raw XmlProcessingException)
            string extraAttrs = string.Concat(Enumerable.Range(0, 35).Select(i => $" p{i}=\"v\""));
            byte[] manyAttrActionSoap = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                $"<s:Header><a:Action s:mustUnderstand=\"1\"{extraAttrs}>{AttTestNames.ProvideAction}</a:Action><a:To s:mustUnderstand=\"1\">https://gw.invalid/docs</a:To><a:MessageID>urn:uuid:many-attr-action</a:MessageID></s:Header>" +
                "<s:Body><xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
                "<xdsb:Document id=\"urn:uuid:doc-1\"><xop:Include href=\"cid:doc-1@example.invalid\"/></xdsb:Document>" +
                "</xdsb:Req></s:Body></s:Envelope>");
            using var manyAttrMs = new MemoryStream();
            string manyAttrCt = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                manyAttrActionSoap,
                [new SoapAttachmentInput { ContentId = "doc-1@example.invalid", PayloadBytes = doc1 }],
                manyAttrMs,
                new SoapAttachmentProtectionOptions
                {
                    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    TimeProvider = clock,
                });
            XmlSecurityException leafAttrEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(
                    new MemoryStream(manyAttrMs.ToArray()),
                    manyAttrCt,
                    MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1)));
            leafAttrEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
            leafAttrEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_ATTRIBUTES");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 20. Repeated <xop:Include> amplification during CoreWCF text rehydration is strictly bounded (#862)
            byte[] ampPayload = new byte[4096];
            Array.Fill(ampPayload, (byte)0x42);
            byte[] validSingleIncludeSoap = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                $"<s:Header><a:Action s:mustUnderstand=\"1\">{AttTestNames.ProvideAction}</a:Action><a:To s:mustUnderstand=\"1\">https://gw.invalid/docs</a:To><a:MessageID>urn:uuid:amp-xop</a:MessageID></s:Header>" +
                "<s:Body><xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
                "<xdsb:Item><xop:Include href=\"cid:amp@example.invalid\"/></xdsb:Item>" +
                "</xdsb:Req></s:Body></s:Envelope>");
            using var ampMs = new MemoryStream();
            string ampCt = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                validSingleIncludeSoap,
                [new SoapAttachmentInput { ContentId = "amp@example.invalid", PayloadBytes = ampPayload }],
                ampMs,
                new SoapAttachmentProtectionOptions
                {
                    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    TimeProvider = clock,
                });
            var tightRehydrateLimits = new SoapAttachmentLimits
            {
                StagingDirectory = stagingDir,
                MaxDecodedBytesPerPart = 8 * 1024,
                MaxAggregateDecodedBytes = 16 * 1024,
                XmlLimits = new XmlSecurityLimits { MaxInputBytes = 16 * 1024 },
            };
            using (ValidatedSoapAttachmentPackage ampPkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
                new MemoryStream(ampMs.ToArray()),
                ampCt,
                MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1, tightRehydrateLimits)))
            {
                // Valid single-include rehydration succeeds
                byte[] validRehydrated = SoapAttachmentMiddleware.ReconstructVerifiedXopIncludesForCoreWcf(
                    ampPkg.CreateDispatchEnvelopeUtf8(stripVerifiedSecurityHeader: true),
                    ampPkg,
                    tightRehydrateLimits);
                Encoding.UTF8.GetString(validRehydrated).ShouldContain(Convert.ToBase64String(ampPayload),Case.Sensitive);

                // Defense-in-depth: even if multiple <xop:Include> elements reference the same attachment, output is strictly bounded
                string ampIncludes = string.Concat(Enumerable.Repeat("<xdsb:Item><xop:Include href=\"cid:amp@example.invalid\"/></xdsb:Item>", 20));
                byte[] amplifiedSoap = Encoding.UTF8.GetBytes(
                    "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body>" +
                    "<xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
                    ampIncludes +
                    "</xdsb:Req></s:Body></s:Envelope>");
                XmlSecurityException ampEx = Assert.Throws<XmlSecurityException>(() =>
                    SoapAttachmentMiddleware.ReconstructVerifiedXopIncludesForCoreWcf(amplifiedSoap, ampPkg, tightRehydrateLimits));
                ampEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
                ampEx.FailureCode.ShouldBe("CXML_ATT_LIMIT_AGGREGATE_BYTES");
            }
            Directory.GetFiles(stagingDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }
    }

    [Test]
    public async Task P30_M01_SpilledDecryptedAttachment_UsesPrivateUnixPermissionsAndCleansUp()
    {
        if (OperatingSystem.IsWindows())
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var senderRsa = RSA.Create(2048);
        using var serverRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = CreateSelfSigned(senderRsa, "CN=m01-sender.invalid", now);
        using X509Certificate2 serverCert = CreateSelfSigned(serverRsa, "CN=m01-server.invalid", now);

        string stagingDir = Path.Combine(Path.GetTempPath(), "stx-m01-" + Guid.NewGuid().ToString("N"));
        try
        {
            // >256 KiB payload so default MaxInMemoryPartBytes spills decrypted plaintext to disk.
            byte[] payload = new byte[(256 * 1024) + 1024];
            RandomNumberGenerator.Fill(payload);

            var limits = new SoapAttachmentLimits { StagingDirectory = stagingDir };
            byte[] soap = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                $"<s:Header><a:Action s:mustUnderstand=\"1\">{AttTestNames.ProvideAction}</a:Action><a:To s:mustUnderstand=\"1\">https://gw.invalid/docs</a:To><a:MessageID>urn:uuid:m01-spill</a:MessageID></s:Header>" +
                "<s:Body><xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
                "<xdsb:Document id=\"urn:uuid:doc-m01\"><xop:Include href=\"cid:doc-m01@example.invalid\"/></xdsb:Document>" +
                "</xdsb:Req></s:Body></s:Envelope>");

            using var wire = new MemoryStream();
            string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                soap,
                [new SoapAttachmentInput { ContentId = "doc-m01@example.invalid", PayloadBytes = payload }],
                wire,
                new SoapAttachmentProtectionOptions
                {
                    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(serverCert, "server-enc"),
                    Limits = limits,
                    TimeProvider = clock,
                });

            Directory.Exists(stagingDir).ShouldBeTrue();
            File.GetUnixFileMode(stagingDir).ShouldBe(                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            using (ValidatedSoapAttachmentPackage pkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
                new MemoryStream(wire.ToArray()),
                ct,
                new SoapAttachmentValidationOptions
                {
                    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: true, timeProvider: clock),
                    DecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(serverCert, "server-enc"),
                    ReplayCache = new BoundedMemoryReplayCache(16),
                    Limits = limits,
                    TimeProvider = clock,
                }))
            {
                VerifiedSoapAttachment att = pkg.Attachments.ShouldHaveSingleItem();
                att.WasEncrypted.ShouldBeTrue();
                att.WasSpilledToDisk.ShouldBeTrue();
                string spillPath = Directory.GetFiles(stagingDir).ShouldHaveSingleItem();
                File.GetUnixFileMode(spillPath).ShouldBe(                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
                att.ToArray().ShouldBe(payload);
            }

            Directory.GetFiles(stagingDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }
    }

    [Test]
    public async Task P30_M03_UnsignedOptionalHeaders_ResidualEncryption_EncryptionProfile_AndExtendedFlags()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var senderRsa2048 = RSA.Create(2048);
        using var serverRsa2048 = RSA.Create(2048);
        using X509Certificate2 senderCert = CreateSelfSigned(senderRsa2048, "CN=m03-sender.invalid", now);
        using X509Certificate2 serverCert2048 = CreateSelfSigned(serverRsa2048, "CN=m03-server2048.invalid", now);

        // (d) Unsupported extended header flags on SoapProfile fail closed in constructor.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new SoapAttachmentSecurityProfile(
            "stx-m03-ext/v1",
            SoapAttachmentSecurityModel.MtomXopBinaryOptimized,
            WsSecurityProtectionMode.SignedOnly,
            soapProfile: new WsSecuritySoapProfile(
                "ext-att/soap",
                WsSecurityProtectionMode.SignedOnly,
                signatureProfile: SoapAttachmentSecurityProfile.AttachmentSignatureRsaSha256V1)
                .WithExtendedHeaderProtection(signReplyToWhenPresent: true)));

        // (a) Reply-style profile (RequireToHeader=false, RequireMessageIdHeader=false) rejects injected unsigned <a:To> / <a:MessageID>.
        var replySoapProfile = new WsSecuritySoapProfile(
            "m03-reply/soap",
            WsSecurityProtectionMode.SignedOnly,
            requireActionHeader: true,
            requireToHeader: false,
            requireMessageIdHeader: false,
            requireRelatesToHeader: false,
            signatureProfile: SoapAttachmentSecurityProfile.AttachmentSignatureRsaSha256V1);
        var replyAttProfile = new SoapAttachmentSecurityProfile(
            "m03-reply/v1",
            SoapAttachmentSecurityModel.MtomXopBinaryOptimized,
            WsSecurityProtectionMode.SignedOnly,
            soapProfile: replySoapProfile);

        byte[] replySoap = Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            $"<s:Header><a:Action s:mustUnderstand=\"1\">{AttTestNames.ProvideReplyAction}</a:Action></s:Header>" +
            "<s:Body><xdsb:Resp xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
            "<xdsb:Document id=\"urn:uuid:doc-r\"><xop:Include href=\"cid:doc-r@example.invalid\"/></xdsb:Document>" +
            "</xdsb:Resp></s:Body></s:Envelope>");

        using var replyMs = new MemoryStream();
        string replyCt = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            replySoap,
            [new SoapAttachmentInput { ContentId = "doc-r@example.invalid", PayloadBytes = new byte[] { 1, 2, 3, 4 } }],
            replyMs,
            new SoapAttachmentProtectionOptions
            {
                Profile = replyAttProfile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                TimeProvider = clock,
            });
        string replyWire = Encoding.UTF8.GetString(replyMs.ToArray());

        SoapAttachmentValidationOptions MakeReplyValOpts() => new()
        {
            Profile = replyAttProfile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: true, timeProvider: clock),
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = clock,
        };

        string injectedTo = replyWire.Replace("</s:Header>", "<a:To>https://forged.invalid/</a:To></s:Header>", StringComparison.Ordinal);
        XmlSecurityException toEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(injectedTo)), replyCt, MakeReplyValOpts()));
        toEx.FailureCode.ShouldBe("CXML_WSSEC_MISSING_SIGNED_TO");

        string injectedMid = replyWire.Replace("</s:Header>", "<a:MessageID>urn:uuid:forged</a:MessageID></s:Header>", StringComparison.Ordinal);
        XmlSecurityException midEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(injectedMid)), replyCt, MakeReplyValOpts()));
        midEx.FailureCode.ShouldBe("CXML_WSSEC_MISSING_SIGNED_MESSAGE_ID");

        // (b) SignedOnly rejects inline <xenc:EncryptedData> and <xenc:EncryptedKey>.
        string injectedEncData = replyWire.Replace(
            "</s:Body>",
            "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\"><xenc:CipherData><xenc:CipherValue>AAAA</xenc:CipherValue></xenc:CipherData></xenc:EncryptedData></s:Body>",
            StringComparison.Ordinal);
        XmlSecurityException encDataEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(injectedEncData)), replyCt, MakeReplyValOpts()));
        encDataEx.FailureCode.ShouldBe("CXML_ATT_UNEXPECTED_ENCRYPTION");

        string injectedEncKey = replyWire.Replace(
            "</s:Header>",
            "<xenc:EncryptedKey xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\"><xenc:CipherData><xenc:CipherValue>AAAA</xenc:CipherValue></xenc:CipherData></xenc:EncryptedKey></s:Header>",
            StringComparison.Ordinal);
        XmlSecurityException encKeyEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(Encoding.UTF8.GetBytes(injectedEncKey)), replyCt, MakeReplyValOpts()));
        encKeyEx.FailureCode.ShouldBe("CXML_ATT_UNEXPECTED_ENCRYPTION");

        // (c) Custom 3072-bit EncryptionProfile on SoapProfile is enforced for SOAP body encryption.
        var rsa3072EncProfile = new XmlEncryptionProfile(
            "stx-m03-rsa3072/v1",
            [XmlContentEncryptionAlgorithm.Aes256Gcm],
            [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256],
            minimumRsaKeySizeBits: 3072);
        var strictSoapProfile = new WsSecuritySoapProfile(
            "m03-rsa3072/soap",
            WsSecurityProtectionMode.SignThenEncrypt,
            signatureProfile: SoapAttachmentSecurityProfile.AttachmentSignatureRsaSha256V1,
            encryptionProfile: rsa3072EncProfile);
        var strictAttProfile = new SoapAttachmentSecurityProfile(
            "m03-rsa3072/v1",
            SoapAttachmentSecurityModel.MtomXopBinaryOptimized,
            WsSecurityProtectionMode.SignThenEncrypt,
            encryptSoapBody: true,
            soapProfile: strictSoapProfile);

        byte[] reqSoap = BuildTwoDocSoap12Envelope("https://gw.invalid/docs", AttTestNames.ProvideAction, "urn:uuid:m03-3072", includeXop: true);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                reqSoap,
                [
                    new SoapAttachmentInput { ContentId = "doc-1@example.invalid", PayloadBytes = new byte[] { 1, 2, 3 } },
                    new SoapAttachmentInput { ContentId = "doc-2@example.invalid", PayloadBytes = new byte[] { 4, 5, 6 } },
                ],
                new MemoryStream(),
                new SoapAttachmentProtectionOptions
                {
                    Profile = strictAttProfile,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(serverCert2048, "server-2048"),
                    TimeProvider = clock,
                }));
    }

    [Test]
    public async Task P30_M05b_SoapAttachmentMiddleware_XopRehydrationFailure_EmitsFaultWithoutAcceptedAudit()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = CreateSelfSigned(senderRsa, "CN=m05b-sender.invalid", now);

        byte[] payload = new byte[4096];
        Array.Fill(payload, (byte)0x41);
        // Declare xmlns:a locally on each header (not on s:Envelope) so InspectSoapForAttachmentVerify sees max 4
        // active bindings at xdsb:Req (s, wsu, xdsb, xop), whereas canonical dispatch wraps verifiedBodyBytes
        // (which hoists xmlns:s onto s:Body) in <s:Envelope xmlns:s="...">, giving 5 active bindings in
        // ReconstructVerifiedXopIncludesForCoreWcf and deterministically throwing CXML_SEC_LIMIT_NAMESPACES.
        byte[] soap = Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\">" +
            "<s:Header>" +
            $"<a:Action xmlns:a=\"http://www.w3.org/2005/08/addressing\" s:mustUnderstand=\"1\">{AttTestNames.ProvideAction}</a:Action>" +
            "<a:To xmlns:a=\"http://www.w3.org/2005/08/addressing\" s:mustUnderstand=\"1\">https://gw.invalid/docs</a:To>" +
            "<a:MessageID xmlns:a=\"http://www.w3.org/2005/08/addressing\">urn:uuid:m05b</a:MessageID>" +
            "</s:Header>" +
            "<s:Body><xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
            "<xdsb:Document id=\"urn:uuid:doc-m05b\"><xop:Include href=\"cid:doc-m05b@example.invalid\"/></xdsb:Document>" +
            "</xdsb:Req></s:Body></s:Envelope>");

        using var wire = new MemoryStream();
        string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            soap,
            [new SoapAttachmentInput { ContentId = "doc-m05b@example.invalid", PayloadBytes = payload }],
            wire,
            new SoapAttachmentProtectionOptions
            {
                Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                TimeProvider = clock,
            });

        // Confirm at the tight binding limit where ValidateMultipartAsync succeeds,
        // ReconstructVerifiedXopIncludesForCoreWcf fails with stage="xop-rehydration", 413 SOAP 1.2 fault, and zero "accepted" audit.
        var audits = new List<SoapSecurityAuditEvent>();
        bool sawXopRehydrationFailure = false;
        for (int maxNs = 3; maxNs <= 10; maxNs++)
        {
            audits.Clear();
            bool nextCalled = false;
            var middleware = new SoapAttachmentMiddleware(
                _ => { nextCalled = true; return Task.CompletedTask; },
                new SoapAttachmentValidationOptions
                {
                    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: true, timeProvider: clock),
                    ReplayCache = new BoundedMemoryReplayCache(16),
                    TimeProvider = clock,
                    ReconstructXopForTextCoreWcf = true,
                    Limits = new SoapAttachmentLimits
                    {
                        XmlLimits = new XmlSecurityLimits { MaxNamespaceBindings = maxNs },
                    },
                    AuditCallback = audits.Add,
                });

            var ctx = new DefaultHttpContext();
            ctx.Request.Method = HttpMethods.Post;
            ctx.Request.Path = "/xds";
            ctx.Request.ContentType = ct;
            ctx.Request.Body = new MemoryStream(wire.ToArray());
            var respBody = new MemoryStream();
            ctx.Response.Body = respBody;

            await middleware.InvokeAsync(ctx);
            if (audits.Any(a => !a.Succeeded && string.Equals(a.Stage, "xop-rehydration", StringComparison.Ordinal)))
            {
                sawXopRehydrationFailure = true;
                nextCalled.ShouldBeFalse();
                ctx.Response.StatusCode.ShouldBe(StatusCodes.Status413PayloadTooLarge);
                Encoding.UTF8.GetString(respBody.ToArray()).ShouldContain("s:Fault",Case.Sensitive);
                audits.Any(a => a.Succeeded && string.Equals(a.Stage, "accepted", StringComparison.Ordinal)).ShouldBeFalse();
                break;
            }
        }
        sawXopRehydrationFailure.ShouldBeTrue("Expected to trigger xop-rehydration failure via tight MaxNamespaceBindings.");
    }

    [Test]
    public async Task UnrecognizedMustUnderstandHeader_RejectedWithSoap12MustUnderstandFault_And_OutboundAllowed()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var senderRsa = RSA.Create(2048);
        using var serverRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = CreateSelfSigned(senderRsa, "CN=att-mu-sender.invalid", now);
        using X509Certificate2 serverCert = CreateSelfSigned(serverRsa, "CN=att-mu-server.invalid", now);

        byte[] payload = "attachment-payload"u8.ToArray();

        async Task<(byte[] Wire, string ContentType)> BuildWithExtraHeaderAsync(string extraHeaderXml, SoapAttachmentSecurityProfile profile)
        {
            byte[] soap = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                $"<s:Header><a:Action s:mustUnderstand=\"1\">{AttTestNames.ProvideAction}</a:Action>" +
                "<a:To s:mustUnderstand=\"1\">https://gw.invalid/docs</a:To>" +
                $"<a:MessageID>urn:uuid:att-mu-{Guid.NewGuid():N}</a:MessageID>" +
                extraHeaderXml +
                "</s:Header>" +
                "<s:Body><xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
                "<xdsb:Document id=\"urn:uuid:doc-mu\"><xop:Include href=\"cid:doc-mu@example.invalid\"/></xdsb:Document>" +
                "</xdsb:Req></s:Body></s:Envelope>");

            using var ms = new MemoryStream();
            string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                soap,
                [new SoapAttachmentInput { ContentId = "doc-mu@example.invalid", PayloadBytes = payload }],
                ms,
                new SoapAttachmentProtectionOptions
                {
                    Profile = profile,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    EncryptionRecipient = profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt
                        ? XmlEncryptionRecipient.FromCertificate(serverCert, "att-mu-key")
                        : null,
                    TimeProvider = clock,
                });
            return (ms.ToArray(), ct);
        }

        SoapAttachmentValidationOptions MakeValOpts(SoapAttachmentSecurityProfile profile, List<SoapSecurityAuditEvent>? audits = null) => new()
        {
            Profile = profile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: true, timeProvider: clock),
            DecryptionKeyResolver = profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt
                ? StaticRsaDecryptionKeyResolver.FromCertificate(serverCert, "att-mu-key")
                : null,
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = clock,
            AuditCallback = audits is null ? null : audits.Add,
        };

        // 1. Outbound WriteProtectedMultipartAsync succeeds (both SignedOnly and SignThenEncrypt + EncryptSoapBody) even with custom mustUnderstand="1" header.
        const string targetedHdr = "<evil:AttMandatory xmlns:evil=\"urn:attacker:att-ns\" s:mustUnderstand=\"1\">x</evil:AttMandatory>";
        (byte[] signedWire, string signedCt) = await BuildWithExtraHeaderAsync(targetedHdr, SoapAttachmentSecurityProfile.MtomXopBinarySignedV1);

        var encBodyProfile = new SoapAttachmentSecurityProfile(
            "stx-att-mu-encbody/v1",
            SoapAttachmentSecurityModel.MtomXopBinaryOptimized,
            WsSecurityProtectionMode.SignThenEncrypt,
            encryptSoapBody: true);
        (byte[] encWire, string encCt) = await BuildWithExtraHeaderAsync(targetedHdr, encBodyProfile);

        // 2. Inbound ValidateMultipartAsync rejects targeted unrecognized mustUnderstand="1" on both SignedOnly and SignThenEncrypt.
        XmlSecurityException exSigned = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(signedWire), signedCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1)));
        exSigned.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        exSigned.FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");

        XmlSecurityException exEnc = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(encWire), encCt, MakeValOpts(encBodyProfile)));
        exEnc.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        exEnc.FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");

        // 3. Targeted role/next rejected; role/none, other custom role, and mustUnderstand="0" allowed.
        (byte[] nextWire, string nextCt) = await BuildWithExtraHeaderAsync(
            "<x:NextHdr xmlns:x=\"urn:example:hdr\" s:mustUnderstand=\"true\" s:role=\"http://www.w3.org/2003/05/soap-envelope/role/next\"/>",
            SoapAttachmentSecurityProfile.MtomXopBinarySignedV1);
        XmlSecurityException exNext = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(nextWire), nextCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1)));
        exNext.FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");

        foreach (string allowedHdr in new[]
        {
            "<x:NoneHdr xmlns:x=\"urn:example:hdr\" s:mustUnderstand=\"1\" s:role=\"http://www.w3.org/2003/05/soap-envelope/role/none\"/>",
            "<x:OtherHdr xmlns:x=\"urn:example:hdr\" s:mustUnderstand=\"1\" s:role=\"urn:example:other-role\"/>",
            "<x:OptHdr xmlns:x=\"urn:example:hdr\" s:mustUnderstand=\"0\"/>",
        })
        {
            (byte[] okWire, string okCt) = await BuildWithExtraHeaderAsync(allowedHdr, SoapAttachmentSecurityProfile.MtomXopBinarySignedV1);
            using ValidatedSoapAttachmentPackage okPkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
                new MemoryStream(okWire), okCt, MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1));
            okPkg.Attachments.ShouldHaveSingleItem();
        }

        // 4. SoapAttachmentMiddleware returns HTTP 500 + SOAP 1.2 s:MustUnderstand fault with zero dispatch and zero QName reflection.
        var audits = new List<SoapSecurityAuditEvent>();
        bool dispatched = false;
        var middleware = new SoapAttachmentMiddleware(
            _ => { dispatched = true; return Task.CompletedTask; },
            MakeValOpts(SoapAttachmentSecurityProfile.MtomXopBinarySignedV1, audits));

        var ctx = new DefaultHttpContext();
        ctx.Request.Method = HttpMethods.Post;
        ctx.Request.Path = "/xds";
        ctx.Request.ContentType = signedCt;
        ctx.Request.Body = new MemoryStream(signedWire);
        var respBody = new MemoryStream();
        ctx.Response.Body = respBody;

        await middleware.InvokeAsync(ctx);

        dispatched.ShouldBeFalse();
        ctx.Response.StatusCode.ShouldBe(StatusCodes.Status500InternalServerError);
        ctx.Response.ContentType.ShouldStartWith("application/soap+xml", Case.Insensitive);
        string faultXml = Encoding.UTF8.GetString(respBody.ToArray());
        faultXml.ShouldContain("s:MustUnderstand", Case.Sensitive);
        faultXml.ShouldNotContain("AttMandatory", Case.Sensitive);
        faultXml.ShouldNotContain("urn:attacker:att-ns", Case.Sensitive);
        audits.ShouldHaveSingleItem();
        audits[0].FailureCode.ShouldBe("CXML_WSSEC_UNRECOGNIZED_MUST_UNDERSTAND");
    }

    private static byte[] BuildTwoDocSoap12Envelope(string toUri, string action, string msgId, bool includeXop)
    {
        string body = includeXop
            ? "<xdsb:ProvideAndRegisterDocumentSetRequest xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
              "<xdsb:Document id=\"urn:uuid:doc-1\"><xop:Include href=\"cid:doc-1@example.invalid\"/></xdsb:Document>" +
              "<xdsb:Document id=\"urn:uuid:doc-2\"><xop:Include href=\"cid:doc-2@example.invalid\"/></xdsb:Document>" +
              "</xdsb:ProvideAndRegisterDocumentSetRequest>"
            : "<xdsb:ProvideAndRegisterDocumentSetRequest xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\">" +
              "<xdsb:Manifest><xdsb:Item id=\"urn:uuid:doc-1\" cid=\"doc-1@example.invalid\"/><xdsb:Item id=\"urn:uuid:doc-2\" cid=\"doc-2@example.invalid\"/></xdsb:Manifest>" +
              "</xdsb:ProvideAndRegisterDocumentSetRequest>";

        return Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            $"<s:Header><a:Action s:mustUnderstand=\"1\">{action}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{toUri}</a:To>" +
            $"<a:MessageID>{msgId}</a:MessageID></s:Header>" +
            $"<s:Body>{body}</s:Body></s:Envelope>");
    }

    private static async Task<WebApplication> StartHostAsync(SoapAttachmentValidationOptions options, AttRecorder recorder)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Listen(IPAddress.Loopback, 0);
            o.Limits.MaxRequestBodySize = options.Limits.MaxAggregateDecodedBytes;
        });
        builder.Services.AddSingleton(recorder);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddTransient<AttDispatchService>();
        builder.Services.AddServiceModelServices();

        WebApplication app = builder.Build();
        app.UseCoreXmlSoapAttachments(options);
        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement { MaxReceivedMessageSize = options.Limits.MaxAggregateDecodedBytes });
            services.AddService<AttDispatchService>();
            services.AddServiceEndpoint<AttDispatchService, IAttStockService>(binding, "/stock");
            services.AddServiceEndpoint<AttDispatchService, IAttReflectionService>(binding, "/reflection");
            services.AddServiceEndpoint<AttDispatchService, IAttGeneratedService>(binding, "/generated");
        });

        await app.StartAsync();
        return app;
    }

    private static X509Certificate2 CreateSelfSigned(RSA rsa, string subject, DateTimeOffset now)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        return req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class AlwaysAcceptReplayCache : IXmlReplayCache
    {
        public XmlReplayCheckResult CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) => XmlReplayCheckResult.Accepted;
    }
    [TestCase(int.MaxValue,int.MaxValue,int.MaxValue)]
    [TestCase(int.MaxValue - 1,int.MaxValue,int.MaxValue)]
    [TestCase(int.MaxValue - 7,int.MaxValue,int.MaxValue - 5)]
    [TestCase(16,24,18)]
    public void SoapAttachmentLimits_BoundaryMaxParts_DoesNotOverflowDerivedCryptoLimits(
        int maxParts,
        int expectedMinRefs,
        int expectedMinEncrypted)
    {
        var limits = new SoapAttachmentLimits
        {
            MaxParts = maxParts,
            MaxDecodedBytesPerPart = long.MaxValue,
            MaxHeaderBytesPerPart = int.MaxValue,
        };

        XmlSecurityLimits descriptorLimits = SoapAttachmentProcessor.CreateAttachmentDescriptorLimits(limits);
        descriptorLimits.MaxEncryptedNodes.ShouldBe(expectedMinEncrypted);

        XmlSecurityLimits cryptoLimits = SoapAttachmentProcessor.CreateAttachmentCryptoLimits(limits);
        cryptoLimits.MaxReferences.ShouldBe(expectedMinRefs);
        cryptoLimits.MaxEncryptedNodes.ShouldBe(expectedMinEncrypted);
        cryptoLimits.MaxInputBytes.ShouldBe(int.MaxValue);
        cryptoLimits.MaxDecodedBase64Bytes.ShouldBe(int.MaxValue);
    }

    [Test]
    public async Task SoapAttachmentMiddleware_StreamsRehydratedXopViaPooledBuffer_AndCleansUpOnSuccessAndFailure()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var senderRsa = RSA.Create(2048);
        using X509Certificate2 senderCert = CreateSelfSigned(senderRsa, "CN=xop-stream-sender.invalid", now);

        string stagingDir = Path.Combine(Path.GetTempPath(), "stx-xop-stream-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        try
        {
            byte[] payload = RandomNumberGenerator.GetBytes(24 * 1024);
            string expectedB64 = Convert.ToBase64String(payload);
            byte[] soap = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                $"<s:Header><a:Action s:mustUnderstand=\"1\">{AttTestNames.ProvideAction}</a:Action><a:To s:mustUnderstand=\"1\">https://gw.invalid/docs</a:To><a:MessageID>urn:uuid:xop-stream-1</a:MessageID></s:Header>" +
                "<s:Body><xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
                "<xdsb:Document id=\"urn:uuid:doc-s\"><xop:Include href=\"cid:stream@example.invalid\"/></xdsb:Document>" +
                "</xdsb:Req></s:Body></s:Envelope>");

            using var wire = new MemoryStream();
            string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                soap,
                [new SoapAttachmentInput { ContentId = "stream@example.invalid", PayloadBytes = payload }],
                wire,
                new SoapAttachmentProtectionOptions
                {
                    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    TimeProvider = clock,
                });
            byte[] wireBytes = wire.ToArray();

            var limits = new SoapAttachmentLimits { StagingDirectory = stagingDir, MaxInMemoryPartBytes = 4096 };
            var valOpts = new SoapAttachmentValidationOptions
            {
                Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], timeProvider: clock),
                ReplayCache = new AlwaysAcceptReplayCache(),
                TimeProvider = clock,
                Limits = limits,
                ReconstructXopForTextCoreWcf = true,
            };

            // 1. Async pooled helper returns null when no <xop:Include> exists and matches sync wrapper when present.
            using (ValidatedSoapAttachmentPackage pkg = await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(wireBytes), ct, valOpts))
            {
                byte[] noInclude = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><Ping/></s:Body></s:Envelope>"u8.ToArray();
                using XmlPooledBufferWriter? none = await SoapAttachmentMiddleware.ReconstructVerifiedXopIncludesToPooledBufferAsync(
                    noInclude, pkg, limits, CancellationToken.None);
                none.ShouldBeNull();

                byte[] dispatch = pkg.CreateDispatchEnvelopeUtf8(stripVerifiedSecurityHeader: true);
                byte[] syncOut = SoapAttachmentMiddleware.ReconstructVerifiedXopIncludesForCoreWcf(dispatch, pkg, limits);
                using XmlPooledBufferWriter? asyncOut = await SoapAttachmentMiddleware.ReconstructVerifiedXopIncludesToPooledBufferAsync(
                    dispatch, pkg, limits, CancellationToken.None);
                asyncOut.ShouldNotBeNull();
                asyncOut.WrittenSpan.ToArray().ShouldBe(syncOut);
                Encoding.UTF8.GetString(asyncOut.WrittenSpan).ShouldContain(expectedB64, Case.Sensitive);

                // Amplification pre-size check preserves CXML_ATT_LIMIT_AGGREGATE_BYTES.
                var tightLimits = new SoapAttachmentLimits
                {
                    StagingDirectory = stagingDir,
                    MaxDecodedBytesPerPart = 32 * 1024,
                    MaxAggregateDecodedBytes = 32 * 1024,
                    XmlLimits = new XmlSecurityLimits { MaxInputBytes = 32 * 1024 },
                };
                string repeated = string.Concat(Enumerable.Repeat("<xdsb:Item><xop:Include href=\"cid:stream@example.invalid\"/></xdsb:Item>", 6));
                byte[] amplified = Encoding.UTF8.GetBytes(
                    "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body>" +
                    "<xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
                    repeated + "</xdsb:Req></s:Body></s:Envelope>");
                XmlSecurityException ampEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                    await SoapAttachmentMiddleware.ReconstructVerifiedXopIncludesToPooledBufferAsync(amplified, pkg, tightLimits, CancellationToken.None));
                ampEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
                ampEx.FailureCode.ShouldBe("CXML_ATT_LIMIT_AGGREGATE_BYTES");
            }

            // 2. Middleware dispatches rehydrated Body via pooled read stream and restores original Body afterwards.
            string? capturedBody = null;
            long? capturedLength = null;
            Stream? capturedStream = null;
            var middleware = new SoapAttachmentMiddleware(async ctx =>
            {
                capturedStream = ctx.Request.Body;
                capturedLength = ctx.Request.ContentLength;
                using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8, leaveOpen: true);
                capturedBody = await reader.ReadToEndAsync();
            }, valOpts);

            var http = new DefaultHttpContext();
            using var originalReqBody = new MemoryStream(wireBytes);
            http.Request.Method = HttpMethods.Post;
            http.Request.Path = "/xds";
            http.Request.ContentType = ct;
            http.Request.Body = originalReqBody;

            await middleware.InvokeAsync(http);
            capturedBody.ShouldNotBeNull();
            capturedBody.ShouldContain(expectedB64, Case.Sensitive);
            capturedLength.ShouldBe(Encoding.UTF8.GetByteCount(capturedBody));
            http.Request.Body.ShouldBeSameAs(originalReqBody);
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = capturedStream!.ReadByte());

            // 3. Downstream exception restores original Body and disposes replay/pooled buffers.
            Stream? failingCapturedStream = null;
            var failingMiddleware = new SoapAttachmentMiddleware(ctx =>
            {
                failingCapturedStream = ctx.Request.Body;
                throw new InvalidOperationException("downstream-boom");
            }, valOpts);

            var failHttp = new DefaultHttpContext();
            using var failReqBody = new MemoryStream(wireBytes);
            failHttp.Request.Method = HttpMethods.Post;
            failHttp.Request.Path = "/xds";
            failHttp.Request.ContentType = ct;
            failHttp.Request.Body = failReqBody;

            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () =>
                await failingMiddleware.InvokeAsync(failHttp));
            failHttp.Request.Body.ShouldBeSameAs(failReqBody);
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = failingCapturedStream!.ReadByte());

            Directory.GetFiles(stagingDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }
    }

    private sealed class NonSeekableChunkedStream(byte[] data, int maxChunk) : Stream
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
            int n = Math.Min(Math.Min(rem, buffer.Length), maxChunk);
            data.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CancellingChunkedStream(byte[] data, int maxChunk, int cancelAfterBytes, CancellationTokenSource cts) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_pos >= cancelAfterBytes)
            {
                cts.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }
            int rem = data.Length - _pos;
            if (rem <= 0) return ValueTask.FromResult(0);
            int n = Math.Min(Math.Min(rem, buffer.Length), maxChunk);
            data.AsSpan(_pos, n).CopyTo(buffer.Span);
            _pos += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
