using System.Buffers.Binary;
using System.Diagnostics;
using System.Formats.Asn1;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Cryptography.XAdES;
using System.Text.Xml.Packaging.Asic;
using System.Xml;

namespace SystemTextXml.XAdES.Benchmarks;

internal static class Program
{
    private static readonly DateTimeOffset BaseTimeUtc = new(2026, 12, 19, 4, 0, 0, TimeSpan.Zero);

    private static async Task<int> Main(string[] args)
    {
        bool verifyOnly = args.Contains("--verify", StringComparer.Ordinal);
        bool quick = args.Contains("--quick", StringComparer.Ordinal);
        bool asicOnly = args.Contains("--asic-only", StringComparer.Ordinal);

        using var pki = new BenchPki();
        int[] payloadSizes = verifyOnly ? [64 * 1024] : [64 * 1024, 1024 * 1024, 16 * 1024 * 1024];

        Console.WriteLine($"XAdES Benchmarks | TFM={AppContext.TargetFrameworkName} | Runtime={Environment.Version} | Mode={(verifyOnly ? "VERIFY" : "BENCH")}");
        Console.WriteLine("Case,SizeKiB,ms/op,MiB/s,B/op,Gen0,Gen1,Gen2,PeakRssMiB");

        foreach (int sizeBytes in payloadSizes)
        {
            byte[] payload = BuildSyntheticXmlPayload(sizeBytes);
            int sizeKiB = sizeBytes / 1024;
            int iterations = verifyOnly ? 1 : (sizeBytes >= 16 * 1024 * 1024 ? 3 : (quick ? 5 : 15));
            int warmup = verifyOnly ? 0 : 2;

            XadesLimits limits = CreateLimitsForPayload(sizeBytes);
            var creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerCert);
            var timeProvider = new FixedBenchTimeProvider(BaseTimeUtc);
            var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerCert], timeProvider, requireDigitalSignatureKeyUsage: true);
            var tsaTrust = new PinnedCertificateTrustPolicy([pki.TsaCert], timeProvider, requireDigitalSignatureKeyUsage: true);
            var caTrust = new PinnedCertificateTrustPolicy([pki.CaCert], timeProvider, requireDigitalSignatureKeyUsage: false);

            // Baseline DOM SignedXml (SHA-256 + Exc-C14N + Enveloped)
            if (!asicOnly)
            {
                byte[] domSigned = SignDomBaseline(payload, pki.SignerRsa, pki.SignerCert);
                if (!VerifyDomBaseline(domSigned, pki.SignerCert))
                    throw new InvalidOperationException("DOM SignedXml baseline failed verification.");

                if (!verifyOnly)
                {
                    await RunBenchAsync($"DOM-SignedXml-Sign", sizeBytes, sizeKiB, warmup, iterations, () =>
                    {
                        _ = SignDomBaseline(payload, pki.SignerRsa, pki.SignerCert);
                        return ValueTask.CompletedTask;
                    });
                    await RunBenchAsync($"DOM-SignedXml-Verify", sizeBytes, sizeKiB, warmup, iterations, () =>
                    {
                        if (!VerifyDomBaseline(domSigned, pki.SignerCert))
                            throw new InvalidOperationException("DOM verify failed.");
                        return ValueTask.CompletedTask;
                    });
                }

                foreach (XadesLevel level in new[] { XadesLevel.BaselineB, XadesLevel.BaselineT, XadesLevel.BaselineLT, XadesLevel.BaselineLTA })
                {
                    var signOpts = new XadesSigningOptions
                    {
                        Level = level,
                        Packaging = XadesPackaging.Enveloped,
                        SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
                        DigestAlgorithm = XmlDigestAlgorithm.Sha256,
                        CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
                        SigningTimeUtc = BaseTimeUtc,
                        TimestampClient = level >= XadesLevel.BaselineT ? pki.TsaClient : null,
                        RevocationProvider = level >= XadesLevel.BaselineLT ? pki.RevocationProvider : null,
                        Limits = limits,
                    };
                    var verifyOpts = new XadesVerificationOptions
                    {
                        MinimumLevel = level,
                        ExpectedPackaging = XadesPackaging.Enveloped,
                        TimestampTrustPolicy = tsaTrust,
                        RevocationTrustPolicy = caTrust,
                        RequireRevocationSignatures = level >= XadesLevel.BaselineLT,
                        EvaluationTimeUtc = BaseTimeUtc,
                        Limits = CreateLimitsForPayload(sizeBytes + 256 * 1024),
                    };

                    byte[] signed = await XadesSigner.SignAsync(payload, creds, signOpts);
                    XadesVerificationResult res = XadesVerifier.Verify(signed, signerTrust, verifyOpts);
                    if (!res.IsValid || res.VerifiedLevel != level)
                        throw new InvalidOperationException($"XAdES {level} verification failed for {sizeKiB} KiB.");

                    if (verifyOnly)
                    {
                        Console.WriteLine($"VERIFY_OK XAdES-{level} {sizeKiB}KiB signedBytes={signed.Length}");
                        continue;
                    }

                    await RunBenchAsync($"XAdES-{level}-Sign", sizeBytes, sizeKiB, warmup, iterations, async () =>
                    {
                        _ = await XadesSigner.SignAsync(payload, creds, signOpts);
                    });
                    await RunBenchAsync($"XAdES-{level}-Verify", sizeBytes, sizeKiB, warmup, iterations, () =>
                    {
                        _ = XadesVerifier.Verify(signed, signerTrust, verifyOpts);
                        return ValueTask.CompletedTask;
                    });
                }
            }

            // ASiC-S and ASiC-E vs SignedXml + ZipArchive baseline
            AsicLimits asicLimits = new()
            {
                MaxEntryBytes = Math.Max(64L * 1024 * 1024, sizeBytes + 4 * 1024 * 1024),
                MaxTotalBytes = Math.Max(256L * 1024 * 1024, sizeBytes * 4L + 16 * 1024 * 1024),
            };
            byte[] summaryPayload = "synthetic-summary"u8.ToArray();
            byte[] zipBaseline = SignZipArchiveSignedXmlBaseline(payload, pki.SignerRsa, pki.SignerCert);
            if (!VerifyZipArchiveSignedXmlBaseline(zipBaseline, pki.SignerCert))
                throw new InvalidOperationException("ZipArchive+SignedXml single-entry enveloped baseline failed verification.");

            byte[] zipDetachedBaseline = SignZipArchiveDetachedSignedXmlBaseline(payload, summaryPayload, pki.SignerRsa, pki.SignerCert);
            if (!VerifyZipArchiveDetachedSignedXmlBaseline(zipDetachedBaseline, pki.SignerCert))
                throw new InvalidOperationException("ZipArchive+SignedXml detached multi-entry baseline failed verification.");

            if (!verifyOnly)
            {
                Console.WriteLine("# Note: ZipArchive-SignedXml-1Entry-VerifySigOnly is the historical non-ASiC single-entry Enveloped Exc-C14N baseline (verifySignatureOnly: true; no mimetype/manifest/bomb/trust checks).");
                await RunBenchAsync("ZipArchive-SignedXml-1Entry-VerifySigOnly-Sign", sizeBytes, sizeKiB, warmup, iterations, () =>
                {
                    _ = SignZipArchiveSignedXmlBaseline(payload, pki.SignerRsa, pki.SignerCert);
                    return ValueTask.CompletedTask;
                });
                await RunBenchAsync("ZipArchive-SignedXml-1Entry-VerifySigOnly-Verify", sizeBytes, sizeKiB, warmup, iterations, () =>
                {
                    if (!VerifyZipArchiveSignedXmlBaseline(zipBaseline, pki.SignerCert))
                        throw new InvalidOperationException("ZipArchive+SignedXml single-entry verify failed.");
                    return ValueTask.CompletedTask;
                });

                Console.WriteLine("# Note: ZipArchive-SignedXml-Detached2Entry-VerifySigOnly is the apples-to-apples multi-entry detached SignedXml control (mimetype stored first + 2 payloads + META-INF/manifest.xml + detached ds:Signature verifying all 3 references; verifySignatureOnly: true; no XAdES/bomb/trust checks).");
                await RunBenchAsync("ZipArchive-SignedXml-Detached2Entry-VerifySigOnly-Sign", sizeBytes, sizeKiB, warmup, iterations, () =>
                {
                    _ = SignZipArchiveDetachedSignedXmlBaseline(payload, summaryPayload, pki.SignerRsa, pki.SignerCert);
                    return ValueTask.CompletedTask;
                });
                await RunBenchAsync("ZipArchive-SignedXml-Detached2Entry-VerifySigOnly-Verify", sizeBytes, sizeKiB, warmup, iterations, () =>
                {
                    if (!VerifyZipArchiveDetachedSignedXmlBaseline(zipDetachedBaseline, pki.SignerCert))
                        throw new InvalidOperationException("ZipArchive+SignedXml detached multi-entry verify failed.");
                    return ValueTask.CompletedTask;
                });
            }
            else
            {
                Console.WriteLine($"VERIFY_OK ZipArchive-SignedXml-1Entry-VerifySigOnly {sizeKiB}KiB zipBytes={zipBaseline.Length}");
                Console.WriteLine($"VERIFY_OK ZipArchive-SignedXml-Detached2Entry-VerifySigOnly {sizeKiB}KiB zipBytes={zipDetachedBaseline.Length}");
            }

            foreach (AsicContainerKind asicKind in new[] { AsicContainerKind.AsicS, AsicContainerKind.AsicE })
            {
                AsicEntryInput[] asicEntries = asicKind == AsicContainerKind.AsicS
                    ? [new AsicEntryInput("payload.xml", payload, "application/xml", CompressionLevel.Fastest)]
                    :
                    [
                        new AsicEntryInput("payload.xml", payload, "application/xml", CompressionLevel.Fastest),
                        new AsicEntryInput("meta/summary.txt", summaryPayload, "text/plain", CompressionLevel.Fastest),
                    ];
                var asicSignOpts = new AsicSigningOptions
                {
                    Kind = asicKind,
                    XadesLevel = XadesLevel.BaselineB,
                    SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
                    DigestAlgorithm = XmlDigestAlgorithm.Sha256,
                    CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
                    SigningTimeUtc = BaseTimeUtc,
                    CompressionLevel = CompressionLevel.Fastest,
                    Limits = asicLimits,
                };
                var asicVerifyOpts = new AsicVerificationOptions
                {
                    ExpectedKind = asicKind,
                    MinimumLevel = XadesLevel.BaselineB,
                    EvaluationTimeUtc = BaseTimeUtc,
                    Limits = asicLimits,
                };

                byte[] asicBytes;
                using (var ms = new MemoryStream())
                {
                    await AsicContainerWriter.CreateAndSignAsync(ms, asicEntries, creds, asicSignOpts);
                    asicBytes = ms.ToArray();
                }
                using (var ms = new MemoryStream(asicBytes))
                {
                    AsicVerificationResult ar = AsicContainerReader.Verify(ms, signerTrust, asicVerifyOpts);
                    if (ar.Kind != asicKind || ar.Entries.Count != asicEntries.Length)
                        throw new InvalidOperationException($"{asicKind} verify failed for {sizeKiB} KiB.");
                }

                if (verifyOnly)
                {
                    Console.WriteLine($"VERIFY_OK {asicKind}-B {sizeKiB}KiB zipBytes={asicBytes.Length}");
                    continue;
                }

                await RunBenchAsync($"{asicKind}-B-Sign", sizeBytes, sizeKiB, warmup, iterations, async () =>
                {
                    using var ms = new MemoryStream();
                    await AsicContainerWriter.CreateAndSignAsync(ms, asicEntries, creds, asicSignOpts);
                });
                await RunBenchAsync($"{asicKind}-B-Verify", sizeBytes, sizeKiB, warmup, iterations, () =>
                {
                    using var ms = new MemoryStream(asicBytes, writable: false);
                    _ = AsicContainerReader.Verify(ms, signerTrust, asicVerifyOpts);
                    return ValueTask.CompletedTask;
                });
            }
        }

        if (verifyOnly)
            Console.WriteLine("PASS xades-benchmarks-verify");
        return 0;
    }

    private static async ValueTask RunBenchAsync(string name, int sizeBytes, int sizeKiB, int warmup, int iterations, Func<ValueTask> action)
    {
        for (int i = 0; i < warmup; i++)
            await action();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int gen0Start = GC.CollectionCount(0);
        int gen1Start = GC.CollectionCount(1);
        int gen2Start = GC.CollectionCount(2);
        long allocStart = GC.GetTotalAllocatedBytes(precise: true);

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
            await action();
        sw.Stop();

        long allocBytes = GC.GetTotalAllocatedBytes(precise: true) - allocStart;
        int gen0 = GC.CollectionCount(0) - gen0Start;
        int gen1 = GC.CollectionCount(1) - gen1Start;
        int gen2 = GC.CollectionCount(2) - gen2Start;

        double msPerOp = sw.Elapsed.TotalMilliseconds / iterations;
        double mibPerSec = (sizeBytes / (1024.0 * 1024.0)) / (msPerOp / 1000.0);
        double bytesPerOp = (double)allocBytes / iterations;
        double peakRssMiB = GetPeakRssMiB();

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{name},{sizeKiB},{msPerOp:F3},{mibPerSec:F2},{bytesPerOp:F0},{gen0},{gen1},{gen2},{peakRssMiB:F1}"));
    }

    private static double GetPeakRssMiB()
    {
        try
        {
            using Process proc = Process.GetCurrentProcess();
            return proc.PeakWorkingSet64 / (1024.0 * 1024.0);
        }
        catch
        {
            return 0;
        }
    }

    private static XadesLimits CreateLimitsForPayload(int payloadBytes)
    {
        int padded = Math.Max(4 * 1024 * 1024, payloadBytes + 4 * 1024 * 1024);
        return new XadesLimits
        {
            MaxInputBytes = padded,
            MaxDecodedCharacters = padded,
            MaxExpandedCanonicalBytes = padded,
            MaxDecodedBase64Bytes = 4 * 1024 * 1024,
            MaxAggregateWorkUnits = Math.Max(2_000_000L, padded * 8L),
        };
    }

    private static byte[] BuildSyntheticXmlPayload(int targetBytes)
    {
        const string header = "<Envelope xmlns=\"urn:example:bench\" Id=\"doc-1\">";
        const string footer = "</Envelope>";
        const string chunk = "<Item code=\"A1\">0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef</Item>";
        int targetBody = Math.Max(chunk.Length, targetBytes - header.Length - footer.Length);
        int count = targetBody / chunk.Length;

        var sb = new StringBuilder(header.Length + (count * chunk.Length) + footer.Length);
        sb.Append(header);
        for (int i = 0; i < count; i++)
            sb.Append(chunk);
        sb.Append(footer);
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static byte[] SignDomBaseline(byte[] payloadUtf8, RSA rsa, X509Certificate2 cert)
    {
        var doc = new XmlDocument { PreserveWhitespace = true };
        using (var ms = new MemoryStream(payloadUtf8, writable: false))
            doc.Load(ms);

        var signedXml = new SignedXml(doc) { SigningKey = rsa };
        signedXml.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        signedXml.SignedInfo.SignatureMethod = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";
        var reference = new Reference { Uri = "", DigestMethod = "http://www.w3.org/2001/04/xmlenc#sha256" };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigExcC14NTransform());
        signedXml.AddReference(reference);
        var keyInfo = new KeyInfo();
        keyInfo.AddClause(new KeyInfoX509Data(cert));
        signedXml.KeyInfo = keyInfo;
        signedXml.ComputeSignature();

        XmlElement sigElem = signedXml.GetXml();
        doc.DocumentElement!.AppendChild(doc.ImportNode(sigElem, true));
        return Encoding.UTF8.GetBytes(doc.OuterXml);
    }

    private static bool VerifyDomBaseline(byte[] signedUtf8, X509Certificate2 cert)
    {
        var doc = new XmlDocument { PreserveWhitespace = true };
        using (var ms = new MemoryStream(signedUtf8, writable: false))
            doc.Load(ms);
        XmlNodeList nodes = doc.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl);
        if (nodes.Count != 1)
            return false;
        var signedXml = new SignedXml(doc);
        signedXml.LoadXml((XmlElement)nodes[0]!);
        return signedXml.CheckSignature(cert, verifySignatureOnly: true);
    }

    private static byte[] SignZipArchiveSignedXmlBaseline(byte[] payloadUtf8, RSA rsa, X509Certificate2 cert)
    {
        byte[] signed = SignDomBaseline(payloadUtf8, rsa, cert);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry mime = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using (Stream s = mime.Open())
                s.Write(Encoding.ASCII.GetBytes(AsicConstants.AsicSMediaType));

            ZipArchiveEntry entry = zip.CreateEntry("payload.xml", CompressionLevel.Fastest);
            using (Stream s = entry.Open())
                s.Write(signed);
        }
        return ms.ToArray();
    }

    private static bool VerifyZipArchiveSignedXmlBaseline(byte[] zipBytes, X509Certificate2 cert)
    {
        using var ms = new MemoryStream(zipBytes, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        ZipArchiveEntry? entry = zip.GetEntry("payload.xml");
        if (entry is null)
            return false;
        using Stream s = entry.Open();
        using var buf = new MemoryStream();
        s.CopyTo(buf);
        return VerifyDomBaseline(buf.ToArray(), cert);
    }

    private const string DetachedPayloadEntry = "payload.xml";
    private const string DetachedSummaryEntry = "meta/summary.txt";
    private const string DetachedManifestEntry = "META-INF/manifest.xml";
    private const string DetachedSignatureEntry = "META-INF/signatures001.xml";

    private static byte[] SignZipArchiveDetachedSignedXmlBaseline(byte[] payloadUtf8, byte[] summaryUtf8, RSA rsa, X509Certificate2 cert)
    {
        byte[] manifestUtf8 = Encoding.UTF8.GetBytes(
            """<?xml version="1.0" encoding="utf-8"?><manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0" manifest:version="1.2"><manifest:file-entry manifest:full-path="/" manifest:media-type="application/vnd.etsi.asic-e+zip"/><manifest:file-entry manifest:full-path="payload.xml" manifest:media-type="application/xml"/><manifest:file-entry manifest:full-path="meta/summary.txt" manifest:media-type="text/plain"/></manifest:manifest>""");

        using var payloadStream = new MemoryStream(payloadUtf8, writable: false);
        using var summaryStream = new MemoryStream(summaryUtf8, writable: false);
        using var manifestStream = new MemoryStream(manifestUtf8, writable: false);

        var signedXml = new SignedXml { SigningKey = rsa };
        signedXml.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        signedXml.SignedInfo.SignatureMethod = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";
        signedXml.AddReference(new Reference(payloadStream) { Uri = DetachedPayloadEntry, DigestMethod = "http://www.w3.org/2001/04/xmlenc#sha256" });
        signedXml.AddReference(new Reference(summaryStream) { Uri = DetachedSummaryEntry, DigestMethod = "http://www.w3.org/2001/04/xmlenc#sha256" });
        signedXml.AddReference(new Reference(manifestStream) { Uri = DetachedManifestEntry, DigestMethod = "http://www.w3.org/2001/04/xmlenc#sha256" });
        var keyInfo = new KeyInfo();
        keyInfo.AddClause(new KeyInfoX509Data(cert));
        signedXml.KeyInfo = keyInfo;
        signedXml.ComputeSignature();

        byte[] signatureUtf8 = Encoding.UTF8.GetBytes(signedXml.GetXml().OuterXml);

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry mime = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using (Stream s = mime.Open())
                s.Write(Encoding.ASCII.GetBytes(AsicConstants.AsicEMediaType));

            WriteZipEntry(zip, DetachedPayloadEntry, payloadUtf8, CompressionLevel.Fastest);
            WriteZipEntry(zip, DetachedSummaryEntry, summaryUtf8, CompressionLevel.Fastest);
            WriteZipEntry(zip, DetachedManifestEntry, manifestUtf8, CompressionLevel.Fastest);
            WriteZipEntry(zip, DetachedSignatureEntry, signatureUtf8, CompressionLevel.Fastest);
        }
        return ms.ToArray();
    }

    private static void WriteZipEntry(ZipArchive zip, string name, byte[] data, CompressionLevel level)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, level);
        using Stream s = entry.Open();
        s.Write(data);
    }

    private static bool VerifyZipArchiveDetachedSignedXmlBaseline(byte[] zipBytes, X509Certificate2 cert)
    {
        if (zipBytes.Length < 30 ||
            BinaryPrimitives.ReadUInt32LittleEndian(zipBytes.AsSpan(0, 4)) != 0x04034b50u ||
            BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(8, 2)) != 0)
        {
            return false;
        }

        using var ms = new MemoryStream(zipBytes, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        if (zip.Entries.Count != 5 || !string.Equals(zip.Entries[0].FullName, "mimetype", StringComparison.Ordinal))
            return false;

        if (zip.Entries[0].CompressedLength != zip.Entries[0].Length)
            return false;

        byte[] mimeBytes = ReadZipEntry(zip.Entries[0]);
        if (!mimeBytes.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(AsicConstants.AsicEMediaType)))
            return false;

        ZipArchiveEntry? sigEntry = zip.GetEntry(DetachedSignatureEntry);
        ZipArchiveEntry? payloadEntry = zip.GetEntry(DetachedPayloadEntry);
        ZipArchiveEntry? summaryEntry = zip.GetEntry(DetachedSummaryEntry);
        ZipArchiveEntry? manifestEntry = zip.GetEntry(DetachedManifestEntry);
        if (sigEntry is null || payloadEntry is null || summaryEntry is null || manifestEntry is null)
            return false;

        var entryMap = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [DetachedPayloadEntry] = ReadZipEntry(payloadEntry),
            [DetachedSummaryEntry] = ReadZipEntry(summaryEntry),
            [DetachedManifestEntry] = ReadZipEntry(manifestEntry),
        };

        byte[] sigBytes = ReadZipEntry(sigEntry);
        var sigDoc = new XmlDocument { PreserveWhitespace = true };
        using (var sigMs = new MemoryStream(sigBytes, writable: false))
            sigDoc.Load(sigMs);

        if (sigDoc.DocumentElement is null)
            return false;

        var signedXml = new SignedXml();
        signedXml.LoadXml(sigDoc.DocumentElement);

        if (signedXml.SignedInfo?.References.Count != 3 ||
            !string.Equals(signedXml.SignedInfo.CanonicalizationMethod, SignedXml.XmlDsigExcC14NTransformUrl, StringComparison.Ordinal) ||
            !string.Equals(signedXml.SignedInfo.SignatureMethod, "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256", StringComparison.Ordinal))
        {
            return false;
        }

        // Modern .NET SignedXml rejects external detached URIs inside CheckSignature (no resolver delegation
        // for detached file entries), so verify every Reference digest and the canonicalized SignedInfo directly.
        var referencedUris = new HashSet<string>(StringComparer.Ordinal);
        Span<byte> computedDigest = stackalloc byte[SHA256.HashSizeInBytes];
        foreach (Reference reference in signedXml.SignedInfo.References)
        {
            if (reference.Uri is null ||
                !referencedUris.Add(reference.Uri) ||
                reference.TransformChain.Count != 0 ||
                !string.Equals(reference.DigestMethod, "http://www.w3.org/2001/04/xmlenc#sha256", StringComparison.Ordinal) ||
                reference.DigestValue is null ||
                !entryMap.TryGetValue(reference.Uri, out byte[]? entryBytes))
            {
                return false;
            }

            SHA256.HashData(entryBytes, computedDigest);
            if (!CryptographicOperations.FixedTimeEquals(computedDigest, reference.DigestValue))
                return false;
        }

        if (!referencedUris.Contains(DetachedPayloadEntry) ||
            !referencedUris.Contains(DetachedSummaryEntry) ||
            !referencedUris.Contains(DetachedManifestEntry))
        {
            return false;
        }

        XmlNodeList signedInfoNodes = sigDoc.DocumentElement.GetElementsByTagName("SignedInfo", SignedXml.XmlDsigNamespaceUrl);
        if (signedInfoNodes.Count != 1 || signedXml.SignatureValue is null)
            return false;

        var signedInfoDoc = new XmlDocument { PreserveWhitespace = true };
        signedInfoDoc.LoadXml(signedInfoNodes[0]!.OuterXml);
        var c14n = new XmlDsigExcC14NTransform();
        c14n.LoadInput(signedInfoDoc);
        using var c14nStream = (Stream)c14n.GetOutput(typeof(Stream));
        using var c14nBuf = new MemoryStream();
        c14nStream.CopyTo(c14nBuf);

        using RSA? rsa = cert.GetRSAPublicKey();
        return rsa is not null &&
               rsa.VerifyData(c14nBuf.ToArray(), signedXml.SignatureValue, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    private static byte[] ReadZipEntry(ZipArchiveEntry entry)
    {
        using Stream s = entry.Open();
        using var buf = new MemoryStream();
        s.CopyTo(buf);
        return buf.ToArray();
    }

    private sealed class BenchPki : IDisposable
    {
        public RSA SignerRsa { get; }
        public X509Certificate2 SignerCert { get; }
        public RSA TsaRsa { get; }
        public X509Certificate2 TsaCert { get; }
        public RSA CaRsa { get; }
        public X509Certificate2 CaCert { get; }
        public IXadesTimestampClient TsaClient { get; }
        public IXadesRevocationProvider RevocationProvider { get; }

        public BenchPki()
        {
            DateTimeOffset notBefore = BaseTimeUtc.AddDays(-10);
            DateTimeOffset notAfter = BaseTimeUtc.AddDays(365);

            CaRsa = RSA.Create(2048);
            CaCert = CreateSelfSigned("CN=bench-ca.example.invalid", CaRsa, notBefore, notAfter, isCa: true, tsa: false);

            SignerRsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=bench-signer.example.invalid", SignerRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
            using (X509Certificate2 issued = req.Create(CaCert, notBefore, notAfter, [0x01, 0x01]))
                SignerCert = issued.CopyWithPrivateKey(SignerRsa);

            TsaRsa = RSA.Create(2048);
            TsaCert = CreateSelfSigned("CN=bench-tsa.example.invalid", TsaRsa, notBefore, notAfter, isCa: false, tsa: true);

            byte[] crlDer = CreateCrl(CaRsa, CaCert, BaseTimeUtc.AddHours(-1), BaseTimeUtc.AddDays(7));
            TsaClient = new MockTsa(XmlSigningCredentials.FromRsa(TsaRsa, TsaCert));
            RevocationProvider = new MockRev(new XadesRevocationMaterial([CaCert.RawData], [crlDer], []));
        }

        public void Dispose()
        {
            SignerCert.Dispose();
            SignerRsa.Dispose();
            TsaCert.Dispose();
            TsaRsa.Dispose();
            CaCert.Dispose();
            CaRsa.Dispose();
        }

        private static X509Certificate2 CreateSelfSigned(string subject, RSA rsa, DateTimeOffset notBefore, DateTimeOffset notAfter, bool isCa, bool tsa)
        {
            var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(isCa, false, 0, critical: true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(
                isCa ? X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature : X509KeyUsageFlags.DigitalSignature,
                critical: true));
            if (tsa)
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(XadesConstants.TimeStampingEkuOid)], critical: true));
            return req.CreateSelfSigned(notBefore, notAfter);
        }

        private static byte[] CreateCrl(RSA caKey, X509Certificate2 caCert, DateTimeOffset thisUpdate, DateTimeOffset nextUpdate)
        {
            var tbs = new AsnWriter(AsnEncodingRules.DER);
            using (tbs.PushSequence())
            {
                tbs.WriteInteger(1);
                using (tbs.PushSequence()) { tbs.WriteObjectIdentifier("1.2.840.113549.1.1.11"); tbs.WriteNull(); }
                tbs.WriteEncodedValue(caCert.SubjectName.RawData);
                tbs.WriteGeneralizedTime(thisUpdate.ToUniversalTime(), omitFractionalSeconds: true);
                tbs.WriteGeneralizedTime(nextUpdate.ToUniversalTime(), omitFractionalSeconds: true);
            }
            byte[] tbsDer = tbs.Encode();
            byte[] sig = caKey.SignData(tbsDer, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var crl = new AsnWriter(AsnEncodingRules.DER);
            using (crl.PushSequence())
            {
                crl.WriteEncodedValue(tbsDer);
                using (crl.PushSequence()) { crl.WriteObjectIdentifier("1.2.840.113549.1.1.11"); crl.WriteNull(); }
                crl.WriteBitString(sig);
            }
            return crl.Encode();
        }

        private sealed class MockTsa(XmlSigningCredentials creds) : IXadesTimestampClient
        {
            private int _seq;
            public ValueTask<ReadOnlyMemory<byte>> RequestTimestampAsync(XadesTimestampRequest request, CancellationToken cancellationToken = default)
            {
                int n = Interlocked.Increment(ref _seq);
                byte[] token = XadesTimestampCodec.CreateSyntheticTimestampToken(
                    request.MessageImprint.Span,
                    request.DigestAlgorithm,
                    creds,
                    BaseTimeUtc.AddSeconds(n),
                    [(byte)(n & 0xFF)]);
                return ValueTask.FromResult<ReadOnlyMemory<byte>>(token);
            }
        }

        private sealed class MockRev(XadesRevocationMaterial mat) : IXadesRevocationProvider
        {
            public ValueTask<XadesRevocationMaterial> GetRevocationMaterialAsync(X509Certificate2 signerCertificate, IReadOnlyList<X509Certificate2> additionalCertificates, CancellationToken cancellationToken = default)
                => ValueTask.FromResult(mat);
        }
    }

    private sealed class FixedBenchTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
