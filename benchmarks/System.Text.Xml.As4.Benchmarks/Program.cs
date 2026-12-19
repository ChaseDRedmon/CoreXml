using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.As4;
using System.Text.Xml.Cryptography;

bool verifyOnly = args.Contains("--verify", StringComparer.Ordinal);
Console.WriteLine($"Runtime={Environment.Version} OS={RuntimeInformation.OSDescription} Arch={RuntimeInformation.ProcessArchitecture} CPUs={Environment.ProcessorCount}");

DateTimeOffset now = DateTimeOffset.UtcNow;
using RSA senderRsa = RSA.Create(2048);
using X509Certificate2 senderRsaCert = CreateRsaCert("CN=bench-sender.example.invalid", senderRsa, now);
using RSA receiverRsa = RSA.Create(2048);
using X509Certificate2 receiverRsaCert = CreateRsaCert("CN=bench-receiver.example.invalid", receiverRsa, now);

using ECDsa senderEc = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using X509Certificate2 senderEcCert = CreateEcCert("CN=bench-ec-sender.example.invalid", senderEc, now);
using ECDiffieHellman receiverEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

var rsaTrust = new PinnedCertificateTrustPolicy([senderRsaCert], enforceValidityWindow: false);
var ecTrust = new PinnedCertificateTrustPolicy([senderEcCert], enforceValidityWindow: false);
var rsaDecResolver = StaticRsaDecryptionKeyResolver.FromCertificate(receiverRsaCert, "rx-rsa");
var ecdhDecResolver = StaticEcdhDecryptionKeyResolver.FromEcdh(receiverEcdh, "rx-ecdh");

if (verifyOnly)
{
    await RunCaseAsync("as4-1.15-push-64k-mem", 64 * 1024, 1024 * 1024, isV2: false, isPull: false, iterations: 1);
    await RunCaseAsync("as4-2.0-push-64k-mem", 64 * 1024, 1024 * 1024, isV2: true, isPull: false, iterations: 1);
    await RunCaseAsync("as4-1.15-pull-64k-mem", 64 * 1024, 1024 * 1024, isV2: false, isPull: true, iterations: 1);
    await RunCaseAsync("as4-2.0-push-2m-spill", 2 * 1024 * 1024, 128 * 1024, isV2: true, isPull: false, iterations: 1);
    Console.WriteLine("PASS as4-benchmarks-verify");
    return;
}

(string Name, int Size, int MemThreshold, bool IsV2, bool IsPull, int Iterations)[] cases =
[
    ("as4-1.15-push-64k-mem", 64 * 1024, 1024 * 1024, false, false, 15),
    ("as4-2.0-push-64k-mem", 64 * 1024, 1024 * 1024, true, false, 15),
    ("as4-1.15-pull-64k-mem", 64 * 1024, 1024 * 1024, false, true, 15),
    ("as4-1.15-push-2m-mem", 2 * 1024 * 1024, 8 * 1024 * 1024, false, false, 8),
    ("as4-2.0-push-2m-mem", 2 * 1024 * 1024, 8 * 1024 * 1024, true, false, 8),
    ("as4-1.15-push-2m-spill", 2 * 1024 * 1024, 256 * 1024, false, false, 8),
    ("as4-2.0-push-2m-spill", 2 * 1024 * 1024, 256 * 1024, true, false, 8),
    ("as4-1.15-push-16m-mem", 16 * 1024 * 1024, 32 * 1024 * 1024, false, false, 3),
    ("as4-2.0-push-16m-mem", 16 * 1024 * 1024, 32 * 1024 * 1024, true, false, 3),
    ("as4-1.15-push-16m-spill", 16 * 1024 * 1024, 1024 * 1024, false, false, 3),
    ("as4-2.0-push-16m-spill", 16 * 1024 * 1024, 1024 * 1024, true, false, 3),
];

Console.WriteLine("case | payload_B | MiB/s | p50_ms | p95_ms | B/op | gen0 | gen1 | gen2 | peak_rss_MiB");
foreach (var c in cases)
{
    await RunCaseAsync(c.Name, c.Size, c.MemThreshold, c.IsV2, c.IsPull, c.Iterations);
}

async Task RunCaseAsync(string name, int payloadSize, int memThreshold, bool isV2, bool isPull, int iterations)
{
    byte[] payload = CreateSyntheticXmlPayload(payloadSize);
    var limits = new As4Limits
    {
        InMemoryThresholdBytes = memThreshold,
        MaxAttachmentBytes = 64L * 1024 * 1024,
        MaxTotalAttachmentBytes = 128L * 1024 * 1024,
        MaxUncompressedBytes = 64L * 1024 * 1024,
        MaxCompressionRatio = 500.0,
        MaxCryptoInputBytes = 64 * 1024 * 1024,
    };

    As4Mep mep = isPull ? As4Mep.OneWayPull : As4Mep.OneWayPush;
    As4PMode pMode = isV2
        ? As4PMode.CreateEDelivery20(name, mep, compressionEnabled: true, limits: limits)
        : As4PMode.CreateEDelivery115(name, mep, compressionEnabled: true, limits: limits);

    XmlSigningCredentials signCreds = isV2
        ? XmlSigningCredentials.FromEcdsa(senderEc, senderEcCert)
        : XmlSigningCredentials.FromCertificate(senderRsaCert);
    XmlEncryptionRecipient encRecip = isV2
        ? XmlEncryptionRecipient.FromEcdhPublicKey(receiverEcdh, "rx-ecdh")
        : XmlEncryptionRecipient.FromCertificate(receiverRsaCert, "rx-rsa");
    IXmlSignerTrustPolicy trust = isV2 ? ecTrust : rsaTrust;

    // Warmup
    await ExecuteRoundTripAsync(payload, pMode, signCreds, encRecip, trust, isV2, isPull);

    double[] samplesMs = new double[iterations];
    int g0Before = GC.CollectionCount(0);
    int g1Before = GC.CollectionCount(1);
    int g2Before = GC.CollectionCount(2);
    long allocBefore = GC.GetTotalAllocatedBytes(precise: false);

    var sw = new Stopwatch();
    for (int i = 0; i < iterations; i++)
    {
        sw.Restart();
        await ExecuteRoundTripAsync(payload, pMode, signCreds, encRecip, trust, isV2, isPull);
        sw.Stop();
        samplesMs[i] = sw.Elapsed.TotalMilliseconds;
    }

    long allocDelta = GC.GetTotalAllocatedBytes(precise: false) - allocBefore;
    int g0 = GC.CollectionCount(0) - g0Before;
    int g1 = GC.CollectionCount(1) - g1Before;
    int g2 = GC.CollectionCount(2) - g2Before;
    Array.Sort(samplesMs);
    double p50 = Percentile(samplesMs, 0.50);
    double p95 = Percentile(samplesMs, 0.95);
    double mibPerSec = (payloadSize / (1024.0 * 1024.0)) / (p50 / 1000.0);
    long bytesPerOp = allocDelta / iterations;
    double peakRssMiB = GetPeakRssMiB();

    Console.WriteLine(string.Format(
        CultureInfo.InvariantCulture,
        "{0} | {1} | {2:F2} | {3:F3} | {4:F3} | {5} | {6} | {7} | {8} | {9:F1}",
        name, payloadSize, mibPerSec, p50, p95, bytesPerOp, g0, g1, g2, peakRssMiB));
}

async Task ExecuteRoundTripAsync(
    byte[] payload,
    As4PMode pMode,
    XmlSigningCredentials signCreds,
    XmlEncryptionRecipient encRecip,
    IXmlSignerTrustPolicy trust,
    bool isV2,
    bool isPull)
{
    DateTimeOffset ts = DateTimeOffset.UtcNow;
    if (isPull)
    {
        var pullMsg = new EbMs3Messaging(SignalMessage: new EbMs3SignalMessage(
            new EbMs3MessageInfo(ts, $"pull-{Guid.NewGuid():N}@rx.example.invalid"),
            PullRequest: new EbMs3PullRequest(As4Namespaces.DefaultMpc)));
        using As4ProtectedMessage protPull = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            Messaging = pullMsg,
            PMode = pMode,
            SigningCredentials = signCreds,
        });
        using As4ValidatedMessage valPull = await As4MessageValidator.ValidateEnvelopeAsync(
            protPull.SoapEnvelopeUtf8,
            new As4ValidationOptions { PMode = pMode, TrustPolicy = trust });
        if (valPull.Messaging.SignalMessage?.PullRequest is null)
            throw new InvalidOperationException("PullRequest missing.");
    }

    string msgId = $"msg-{Guid.NewGuid():N}@tx.example.invalid";
    var userMsg = new EbMs3Messaging(UserMessage: new EbMs3UserMessage(
        new EbMs3MessageInfo(ts, msgId),
        new EbMs3PartyInfo(
            new EbMs3Party([new EbMs3PartyId("sender-1")], As4Namespaces.DefaultRole),
            new EbMs3Party([new EbMs3PartyId("receiver-1")], As4Namespaces.DefaultRole)),
        new EbMs3CollaborationInfo(new EbMs3Service(As4Namespaces.TestService), "BenchAction", "conv-bench")));

    using As4ProtectedMessage protectedMsg = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
    {
        Messaging = userMsg,
        PMode = pMode,
        BodyInnerXmlUtf8 = "<BusinessHeader xmlns=\"urn:example:bench\"><Ref>42</Ref></BusinessHeader>"u8.ToArray(),
        Attachments = [new As4AttachmentInput("doc-1@tx.example.invalid", "application/xml", payload, compress: true)],
        SigningCredentials = signCreds,
        EncryptionRecipient = encRecip,
    });

    byte[] wire = await protectedMsg.ToWireBytesAsync();
    using var wireStream = new MemoryStream(wire, writable: false);
    using As4ValidatedMessage validated = await As4MessageValidator.ValidateAsync(
        wireStream,
        protectedMsg.ContentTypeHeader,
        new As4ValidationOptions
        {
            PMode = pMode,
            TrustPolicy = trust,
            RsaDecryptionKeyResolver = isV2 ? null : rsaDecResolver,
            KeyAgreementDecryptionKeyResolver = isV2 ? ecdhDecResolver : null,
        });

    byte[] receiptSoap = await As4ReceiptBuilder.BuildReceiptSoapAsync(
        validated,
        $"rcpt-{Guid.NewGuid():N}@rx.example.invalid",
        pMode,
        signingCredentials: signCreds);

    if (validated.Attachments[0].Length != payload.Length || receiptSoap.Length == 0)
        throw new InvalidOperationException("Benchmark verification mismatch.");
}

static byte[] CreateSyntheticXmlPayload(int targetSize)
{
    var sb = new StringBuilder(targetSize + 256);
    sb.Append("<Document xmlns=\"urn:example:bench\">");
    int idx = 0;
    while (sb.Length < targetSize - 16)
    {
        sb.Append(CultureInfo.InvariantCulture, $"<Record id=\"{idx++}\">Synthetic payload entry {idx:D6} value={(idx * 37) % 997}</Record>");
    }
    sb.Append("</Document>");
    byte[] raw = Encoding.UTF8.GetBytes(sb.ToString());
    if (raw.Length == targetSize)
        return raw;
    byte[] exact = new byte[targetSize];
    if (raw.Length > targetSize)
        raw.AsSpan(0, targetSize).CopyTo(exact);
    else
    {
        raw.CopyTo(exact, 0);
        exact.AsSpan(raw.Length).Fill((byte)' ');
    }
    return exact;
}

static double Percentile(double[] sorted, double p)
{
    if (sorted.Length == 0) return 0;
    double idx = p * (sorted.Length - 1);
    int lo = (int)Math.Floor(idx);
    int hi = (int)Math.Ceiling(idx);
    if (lo == hi) return sorted[lo];
    return sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
}

static double GetPeakRssMiB()
{
    if (File.Exists("/proc/self/status"))
    {
        foreach (string line in File.ReadLines("/proc/self/status"))
        {
            if (line.StartsWith("VmHWM:", StringComparison.Ordinal))
            {
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double kb))
                    return kb / 1024.0;
            }
        }
    }
    return Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);
}

static X509Certificate2 CreateRsaCert(string subject, RSA rsa, DateTimeOffset now)
{
    var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
    return req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(2));
}

static X509Certificate2 CreateEcCert(string subject, ECDsa ec, DateTimeOffset now)
{
    var req = new CertificateRequest(subject, ec, HashAlgorithmName.SHA256);
    req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
    return req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(2));
}
