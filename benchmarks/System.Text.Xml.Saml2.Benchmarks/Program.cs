using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Saml2;
using System.Xml;
using Microsoft.IdentityModel.Tokens;
using IdmSaml2 = Microsoft.IdentityModel.Tokens.Saml2;

bool verifyOnly = args.Contains("--verify", StringComparer.Ordinal);
string? csvPath = null;
for (int i = 0; i < args.Length - 1; i++)
{
    if (string.Equals(args[i], "--csv", StringComparison.Ordinal))
        csvPath = args[i + 1];
}

Console.WriteLine($"Runtime={Environment.Version} OS={RuntimeInformation.OSDescription} Arch={RuntimeInformation.ProcessArchitecture} CPUs={Environment.ProcessorCount}");
Console.WriteLine($"SignedXml={typeof(SignedXml).Assembly.GetName().Version} IdentityModel={typeof(IdmSaml2.Saml2SecurityTokenHandler).Assembly.GetName().Version}");

DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
using var rsa = RSA.Create(2048);
using X509Certificate2 idpCert = new CertificateRequest("CN=idp.example.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
    .CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
using var spRsa = RSA.Create(2048);
using X509Certificate2 spCert = new CertificateRequest("CN=sp.example.invalid", spRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
    .CreateSelfSigned(now.AddDays(-1), now.AddDays(30));

var trust = new PinnedCertificateTrustPolicy([idpCert], enforceValidityWindow: false);
var verifyOpts = new Saml2VerificationOptions { TimeProvider = new FixedBenchTime(now), ValidateLifetime = true, ExpectedAudience = "https://sp.example.invalid" };

var assertion = new Saml2Assertion(
    "_bench_a1",
    now,
    new Saml2Issuer("https://idp.example.invalid"),
    new Saml2Subject(
        new Saml2NameId("alice@example.invalid", Saml2Constants.NameIdFormatEmailAddress),
        [new Saml2SubjectConfirmation(Saml2Constants.SubjectConfirmationMethodBearer, new Saml2SubjectConfirmationData(NotOnOrAfter: now.AddMinutes(5), Recipient: "https://sp.example.invalid/acs"))]),
    new Saml2Conditions(now.AddMinutes(-1), now.AddMinutes(5), [new Saml2AudienceRestriction(["https://sp.example.invalid"])]),
    [new Saml2AuthnStatement(now, new Saml2AuthnContext(Saml2Constants.AuthnContextPasswordProtectedTransport), "_sess1")],
    [new Saml2AttributeStatement([new Saml2Attribute("urn:oid:department", ["engineering"])])]);

byte[] signedAssertion = Saml2ProtocolVerifier.SignAssertion(Saml2ProtocolSerializer.WriteAssertion(assertion), XmlSigningCredentials.FromCertificate(idpCert));
byte[] signedResponse = Saml2ProtocolVerifier.SignResponse(
    Saml2ProtocolSerializer.WriteResponse(new Saml2Response(
        "_bench_r1", now, new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
        new Saml2Issuer("https://idp.example.invalid"), Assertions: [assertion])),
    XmlSigningCredentials.FromCertificate(idpCert));
byte[] encryptedAssertion = Saml2EncryptedAssertionProcessor.EncryptAssertion(signedAssertion, XmlEncryptionRecipient.FromCertificate(spCert));
byte[] encryptedResponse = Saml2EncryptedAssertionProcessor.WrapEncryptedAssertionInResponse(
    "_bench_er1", now, new Saml2Issuer("https://idp.example.invalid"),
    new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)), encryptedAssertion);
var rsaDecResolver = StaticRsaDecryptionKeyResolver.FromCertificate(spCert);

// HTTP-Redirect DEFLATE payload
byte[] authnReqBytes = Saml2ProtocolSerializer.WriteAuthnRequest(new Saml2AuthnRequest("_bench_ar1", now, new Saml2Issuer("https://sp.example.invalid"), "https://idp.example.invalid/sso", "https://sp.example.invalid/acs"));
string redirectQuery = Saml2HttpRedirectBinding.EncodeRequest(authnReqBytes, "relay-bench", XmlSigningCredentials.FromCertificate(idpCert), XmlSignatureAlgorithm.RsaSha256);

// IdentityModel + SignedXml comparison token (same assertion shape)
var idmHandler = new IdmSaml2.Saml2SecurityTokenHandler();
var idmKey = new X509SecurityKey(idpCert);
var idmCreds = new SigningCredentials(idmKey, SecurityAlgorithms.RsaSha256Signature, SecurityAlgorithms.Sha256Digest);
var idmDescriptor = new SecurityTokenDescriptor
{
    Issuer = "https://idp.example.invalid",
    Audience = "https://sp.example.invalid",
    NotBefore = now.UtcDateTime.AddMinutes(-1),
    Expires = now.UtcDateTime.AddMinutes(5),
    IssuedAt = now.UtcDateTime,
    SigningCredentials = idmCreds,
    Subject = new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("email", "alice@example.invalid")]),
};
string idmTokenXml = idmHandler.WriteToken(idmHandler.CreateToken(idmDescriptor));
byte[] idmTokenBytes = Encoding.UTF8.GetBytes(idmTokenXml);
var idmValidation = new TokenValidationParameters
{
    ValidateIssuer = true,
    ValidIssuer = "https://idp.example.invalid",
    ValidateAudience = true,
    ValidAudience = "https://sp.example.invalid",
    ValidateLifetime = false,
    IssuerSigningKey = new X509SecurityKey(idpCert),
};

// Metadata bundles: 10, 500, 5,000 entities
byte[] meta10 = BuildMetadataBundle(10, idpCert, now);
byte[] meta500 = BuildMetadataBundle(500, idpCert, now);
byte[] meta5000 = BuildMetadataBundle(5000, idpCert, now);

if (verifyOnly)
{
    _ = Saml2ProtocolVerifier.VerifyResponse(signedResponse, trust, verifyOpts);
    _ = Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(encryptedResponse, rsaDecResolver, trust, verificationOptions: verifyOpts);
    _ = Saml2HttpRedirectBinding.DecodeAndVerify(redirectQuery, trust);
    _ = idmHandler.ValidateToken(idmTokenXml, idmValidation, out _);
    _ = Saml2MetadataReader.ReadEntitiesDescriptor(meta10, Saml2Limits.FederationMetadata);
    _ = Saml2MetadataReader.ReadEntitiesDescriptor(meta500, Saml2Limits.FederationMetadata);
    _ = Saml2MetadataReader.ReadEntitiesDescriptor(meta5000, Saml2Limits.FederationMetadata);
    _ = ReadEntitiesWithXmlReader(meta10);
    Console.WriteLine("PASS saml2-bench-verify");
    return;
}

var results = new List<BenchResult>
{
    Measure("STX.Saml2", "ResponseVerify_RSA256", signedResponse.Length, 2000, () =>
        _ = Saml2ProtocolVerifier.VerifyResponse(signedResponse, trust, verifyOpts)),
    Measure("IdentityModel", "AssertionVerify_RSA256", idmTokenBytes.Length, 2000, () =>
        _ = idmHandler.ValidateToken(idmTokenXml, idmValidation, out _)),
    Measure("STX.Saml2", "EncryptedAssertion_DecryptVerify_RsaOaepGcm", encryptedResponse.Length, 1000, () =>
        _ = Saml2EncryptedAssertionProcessor.DecryptAndVerifyAssertion(encryptedResponse, rsaDecResolver, trust, verificationOptions: verifyOpts)),
    Measure("STX.Saml2", "HttpRedirect_DeflateVerify_RSA256", redirectQuery.Length, 2000, () =>
        _ = Saml2HttpRedirectBinding.DecodeAndVerify(redirectQuery, trust)),
    Measure("STX.Saml2", "MetadataBundle_10", meta10.Length, 500, () =>
        _ = Saml2MetadataReader.ReadEntitiesDescriptor(meta10, Saml2Limits.FederationMetadata)),
    Measure("XmlReader", "MetadataBundle_10", meta10.Length, 500, () =>
        _ = ReadEntitiesWithXmlReader(meta10)),
    Measure("STX.Saml2", "MetadataBundle_500", meta500.Length, 50, () =>
        _ = Saml2MetadataReader.ReadEntitiesDescriptor(meta500, Saml2Limits.FederationMetadata)),
    Measure("XmlReader", "MetadataBundle_500", meta500.Length, 50, () =>
        _ = ReadEntitiesWithXmlReader(meta500)),
    Measure("STX.Saml2", "MetadataBundle_5000", meta5000.Length, 10, () =>
        _ = Saml2MetadataReader.ReadEntitiesDescriptor(meta5000, Saml2Limits.FederationMetadata)),
    Measure("XmlReader", "MetadataBundle_5000", meta5000.Length, 10, () =>
        _ = ReadEntitiesWithXmlReader(meta5000)),
};

Console.WriteLine();
Console.WriteLine("=== SAML 2.0 BENCHMARK RESULTS ===");
Console.WriteLine("engine | workload | wire_B | req/s | p50_us | p95_us | B/op | gen0/1k | gen1/1k | gen2/1k | rss_MiB");
foreach (BenchResult r in results)
{
    Console.WriteLine(string.Format(
        CultureInfo.InvariantCulture,
        "{0} | {1} | {2} | {3:F1} | {4:F1} | {5:F1} | {6} | {7:F2} | {8:F2} | {9:F2} | {10:F1}",
        r.Engine, r.Workload, r.WireBytes, r.ReqPerSec, r.P50Us, r.P95Us, r.BytesPerOp, r.Gen0Per1k, r.Gen1Per1k, r.Gen2Per1k, r.PeakRssMiB));
}

if (csvPath is not null)
{
    var sb = new StringBuilder();
    sb.AppendLine("runtime,engine,workload,wire_bytes,iterations,req_per_sec,p50_us,p95_us,bytes_per_op,gen0_per_1k,gen1_per_1k,gen2_per_1k,peak_rss_mib");
    foreach (BenchResult r in results)
    {
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "{0},{1},{2},{3},{4},{5:F2},{6:F2},{7:F2},{8},{9:F3},{10:F3},{11:F3},{12:F2}",
            Environment.Version, r.Engine, r.Workload, r.WireBytes, r.Iterations, r.ReqPerSec, r.P50Us, r.P95Us,
            r.BytesPerOp, r.Gen0Per1k, r.Gen1Per1k, r.Gen2Per1k, r.PeakRssMiB));
    }
    File.WriteAllText(csvPath, sb.ToString());
}

static BenchResult Measure(string engine, string workload, int wireBytes, int iterations, Action action)
{
    // Warmup
    int warmup = Math.Max(3, iterations / 10);
    for (int i = 0; i < warmup; i++)
        action();

    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();

    double[] samplesUs = new double[iterations];
    int g0Before = GC.CollectionCount(0);
    int g1Before = GC.CollectionCount(1);
    int g2Before = GC.CollectionCount(2);
    long allocBefore = GC.GetAllocatedBytesForCurrentThread();
    long totalStart = Stopwatch.GetTimestamp();

    for (int i = 0; i < iterations; i++)
    {
        long t0 = Stopwatch.GetTimestamp();
        action();
        long t1 = Stopwatch.GetTimestamp();
        samplesUs[i] = Stopwatch.GetElapsedTime(t0, t1).TotalMicroseconds;
    }

    double totalSec = Stopwatch.GetElapsedTime(totalStart).TotalSeconds;
    long allocAfter = GC.GetAllocatedBytesForCurrentThread();
    int g0 = GC.CollectionCount(0) - g0Before;
    int g1 = GC.CollectionCount(1) - g1Before;
    int g2 = GC.CollectionCount(2) - g2Before;

    Array.Sort(samplesUs);
    double p50 = samplesUs[(int)(samplesUs.Length * 0.50)];
    double p95 = samplesUs[Math.Min(samplesUs.Length - 1, (int)(samplesUs.Length * 0.95))];
    double rssMiB = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);

    return new BenchResult(
        engine, workload, wireBytes, iterations,
        iterations / Math.Max(totalSec, 1e-9),
        p50, p95,
        (allocAfter - allocBefore) / iterations,
        g0 * 1000.0 / iterations,
        g1 * 1000.0 / iterations,
        g2 * 1000.0 / iterations,
        rssMiB);
}

static byte[] BuildMetadataBundle(int count, X509Certificate2 cert, DateTimeOffset now)
{
    var entities = new List<Saml2EntityDescriptor>(count);
    for (int i = 0; i < count; i++)
    {
        entities.Add(new Saml2EntityDescriptor(
            $"https://sp-{i}.example.invalid/metadata",
            $"_e{i}",
            now.AddDays(7),
            SpSsoDescriptor: new Saml2SpSsoDescriptor(
                [Saml2Constants.ProtocolNamespace],
                [new Saml2KeyDescriptor(Saml2KeyUse.Signing, [cert.RawDataMemory])],
                [new Saml2IndexedEndpoint(Saml2Constants.HttpPostBinding, $"https://sp-{i}.example.invalid/acs", 0, IsDefault: true)])));
    }
    return Saml2MetadataWriter.WriteEntitiesDescriptor(new Saml2EntitiesDescriptor(entities, "_bundle", "bench-fed", now.AddDays(7)), Saml2Limits.FederationMetadata);
}

static int ReadEntitiesWithXmlReader(byte[] utf8)
{
    using var ms = new MemoryStream(utf8, writable: false);
    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = false };
    using var reader = XmlReader.Create(ms, settings);
    int count = 0;
    while (reader.Read())
    {
        if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, "EntityDescriptor", StringComparison.Ordinal) && string.Equals(reader.NamespaceURI, Saml2Constants.MetadataNamespace, StringComparison.Ordinal))
            count++;
    }
    return count;
}

internal sealed class FixedBenchTime(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;
}

internal sealed record BenchResult(
    string Engine,
    string Workload,
    int WireBytes,
    int Iterations,
    double ReqPerSec,
    double P50Us,
    double P95Us,
    long BytesPerOp,
    double Gen0Per1k,
    double Gen1Per1k,
    double Gen2Per1k,
    double PeakRssMiB);
