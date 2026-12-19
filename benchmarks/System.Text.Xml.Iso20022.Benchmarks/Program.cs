using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Iso20022;
using System.Text.Xml.Schema;
using System.Xml;
using System.Xml.Serialization;
using BclXmlSchemaSet = System.Xml.Schema.XmlSchemaSet;
using StxXmlCompiledSchema = System.Text.Xml.Schema.XmlCompiledSchema;
using StxXmlSchemaCompilationOptions = System.Text.Xml.Schema.XmlSchemaCompilationOptions;

namespace SystemTextXml.Iso20022.Benchmarks;

public static class Program
{
    private const string BahXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   xmlns="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   elementFormDefault="qualified">
          <xs:element name="AppHdr">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="BizMsgIdr" type="xs:string"/>
                <xs:element name="MsgDefIdr" type="xs:string"/>
                <xs:element name="CreDt" type="xs:string"/>
              </xs:sequence>
              <xs:attribute name="Id" type="xs:string" use="optional"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string PainXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                   xmlns="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                   elementFormDefault="qualified">
          <xs:element name="Document">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="CstmrCdtTrfInitn">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="PmtInf">
                        <xs:complexType>
                          <xs:sequence>
                            <xs:element name="CdtTrfTxInf" maxOccurs="unbounded">
                              <xs:complexType>
                                <xs:sequence>
                                  <xs:element name="EndToEndId" type="xs:string"/>
                                  <xs:element name="InstdAmt">
                                    <xs:complexType>
                                      <xs:simpleContent>
                                        <xs:extension base="xs:string">
                                          <xs:attribute name="Ccy" type="xs:string" use="required"/>
                                        </xs:extension>
                                      </xs:simpleContent>
                                    </xs:complexType>
                                  </xs:element>
                                </xs:sequence>
                              </xs:complexType>
                            </xs:element>
                          </xs:sequence>
                        </xs:complexType>
                      </xs:element>
                    </xs:sequence>
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
              <xs:attribute name="Id" type="xs:string" use="optional"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string CamtXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:camt.053.001.10"
                   xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.10"
                   elementFormDefault="qualified">
          <xs:element name="Document">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="BkToCstmrStmt">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="Stmt">
                        <xs:complexType>
                          <xs:sequence>
                            <xs:element name="Ntry" maxOccurs="unbounded">
                              <xs:complexType>
                                <xs:sequence>
                                  <xs:element name="Amt">
                                    <xs:complexType>
                                      <xs:simpleContent>
                                        <xs:extension base="xs:string">
                                          <xs:attribute name="Ccy" type="xs:string" use="required"/>
                                        </xs:extension>
                                      </xs:simpleContent>
                                    </xs:complexType>
                                  </xs:element>
                                  <xs:element name="EndToEndId" type="xs:string"/>
                                </xs:sequence>
                              </xs:complexType>
                            </xs:element>
                          </xs:sequence>
                        </xs:complexType>
                      </xs:element>
                    </xs:sequence>
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
              <xs:attribute name="Id" type="xs:string" use="optional"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private static string BuildEnvelopeXsd(string docNs, string docFile) => $"""
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:bah="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   xmlns:doc="{docNs}">
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:head.001.001.03" schemaLocation="bah.xsd"/>
          <xs:import namespace="{docNs}" schemaLocation="{docFile}"/>
          <xs:element name="BusinessMessage">
            <xs:complexType>
              <xs:sequence>
                <xs:element ref="bah:AppHdr"/>
                <xs:element ref="doc:Document"/>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    public static async Task<int> Main(string[] args)
    {
        bool verifyOnly = args.Contains("--verify", StringComparer.Ordinal);
        string? csvPath = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--csv", StringComparison.Ordinal))
                csvPath = args[i + 1];
        }

        Console.WriteLine($"Runtime={Environment.Version} OS={RuntimeInformation.OSDescription} Arch={RuntimeInformation.ProcessArchitecture} CPUs={Environment.ProcessorCount}");

        using RSA rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=stx-iso20022-bench", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var creds = XmlSigningCredentials.FromCertificate(cert);
        var trust = new PinnedCertificateTrustPolicy([cert]);
        byte[] lauKey = RandomNumberGenerator.GetBytes(32);

        // Compile STX offline schemas
        var painResolver = new DictionaryXmlSchemaResolver()
            .Add("bah.xsd", BahXsd, Iso20022Constants.Head001V03Namespace)
            .Add("pain.xsd", PainXsd, "urn:iso:std:iso:20022:tech:xsd:pain.001.001.11");
        StxXmlCompiledSchema stxPainSchema = StxXmlCompiledSchema.Compile(
            BuildEnvelopeXsd("urn:iso:std:iso:20022:tech:xsd:pain.001.001.11", "pain.xsd"),
            new StxXmlSchemaCompilationOptions { Resolver = painResolver });

        var camtResolver = new DictionaryXmlSchemaResolver()
            .Add("bah.xsd", BahXsd, Iso20022Constants.Head001V03Namespace)
            .Add("camt.xsd", CamtXsd, "urn:iso:std:iso:20022:tech:xsd:camt.053.001.10");
        StxXmlCompiledSchema stxCamtSchema = StxXmlCompiledSchema.Compile(
            BuildEnvelopeXsd("urn:iso:std:iso:20022:tech:xsd:camt.053.001.10", "camt.xsd"),
            new StxXmlSchemaCompilationOptions { Resolver = camtResolver });

        // Compile BCL XmlSchemaSet baselines
        BclXmlSchemaSet bclPainSchema = CompileBclSchema(BuildEnvelopeXsd("urn:iso:std:iso:20022:tech:xsd:pain.001.001.11", "pain.xsd"), "urn:iso:std:iso:20022:tech:xsd:pain.001.001.11", PainXsd);
        BclXmlSchemaSet bclCamtSchema = CompileBclSchema(BuildEnvelopeXsd("urn:iso:std:iso:20022:tech:xsd:camt.053.001.10", "camt.xsd"), "urn:iso:std:iso:20022:tech:xsd:camt.053.001.10", CamtXsd);

        var painSerializer = new System.Xml.Serialization.XmlSerializer(typeof(BclPainEnvelope));
        var camtSerializer = new System.Xml.Serialization.XmlSerializer(typeof(BclCamtEnvelope));

        if (verifyOnly)
        {
            byte[] p10 = BuildPainEnvelope(10);
            byte[] c10 = BuildCamtEnvelope(10);
            await RunVerifyAsync(p10, c10, stxPainSchema, stxCamtSchema, bclPainSchema, bclCamtSchema, painSerializer, camtSerializer, creds, trust, cert, lauKey);
            Console.WriteLine("PASS iso20022-bench-verify");
            return 0;
        }

        int[] batchSizes = [10, 1_000, 50_000];
        var rows = new List<BenchRow>();

        Console.WriteLine();
        Console.WriteLine("engine | msg | tx | stage | wire_B | ms | tx/s | MiB/s | B/tx | gen0 | gen1 | gen2 | working_set_MiB");

        foreach (int tx in batchSizes)
        {
            byte[] painXml = BuildPainEnvelope(tx);
            byte[] camtXml = BuildCamtEnvelope(tx);

            // Only run dual-target XMLDSig on 10 and 1,000 tx batches (50k tx XMLDSig with BCL SignedXml DOM is very slow)
            bool runSign = tx <= 1_000;
            int iters = tx switch
            {
                10 => 200,
                1_000 => 15,
                _ => 2,
            };

            rows.Add(Measure("STX", "pain.001", tx, "stream+xsd+finx+lau", painXml.Length, iters, () =>
            {
                using var ms = new MemoryStream(painXml, writable: false);
                var opts = new Iso20022EnvelopeValidationOptions { CharacterSet = Iso20022CharacterSet.FinX, CompiledSchema = stxPainSchema };
                Iso20022EnvelopeValidationResult r = Iso20022EnvelopeReader.ValidateEnvelope(ms, opts);
                if (!r.IsValid) throw new InvalidOperationException("STX pain invalid");
                byte[] mac = Iso20022LauAuthenticator.ComputeExactMac(painXml, lauKey);
                if (!Iso20022LauAuthenticator.VerifyExactMac(painXml, lauKey, mac)) throw new InvalidOperationException("LAU mismatch");
            }));

            rows.Add(Measure("BCL", "pain.001", tx, "xmlser+xsd+lau", painXml.Length, iters, () =>
            {
                var settings = new XmlReaderSettings { ValidationType = ValidationType.Schema, Schemas = bclPainSchema, DtdProcessing = DtdProcessing.Prohibit };
                using var ms = new MemoryStream(painXml, writable: false);
                using var xr = XmlReader.Create(ms, settings);
                _ = painSerializer.Deserialize(xr);
                byte[] mac = HMACSHA256.HashData(lauKey, painXml);
                if (!CryptographicOperations.FixedTimeEquals(mac, HMACSHA256.HashData(lauKey, painXml))) throw new InvalidOperationException("LAU mismatch");
            }));

            rows.Add(Measure("STX", "camt.053", tx, "stream+xsd+finx+lau", camtXml.Length, iters, () =>
            {
                using var ms = new MemoryStream(camtXml, writable: false);
                var opts = new Iso20022EnvelopeValidationOptions { CharacterSet = Iso20022CharacterSet.FinX, CompiledSchema = stxCamtSchema };
                Iso20022EnvelopeValidationResult r = Iso20022EnvelopeReader.ValidateEnvelope(ms, opts);
                if (!r.IsValid) throw new InvalidOperationException("STX camt invalid");
                byte[] mac = Iso20022LauAuthenticator.ComputeExactMac(camtXml, lauKey);
                if (!Iso20022LauAuthenticator.VerifyExactMac(camtXml, lauKey, mac)) throw new InvalidOperationException("LAU mismatch");
            }));

            rows.Add(Measure("BCL", "camt.053", tx, "xmlser+xsd+lau", camtXml.Length, iters, () =>
            {
                var settings = new XmlReaderSettings { ValidationType = ValidationType.Schema, Schemas = bclCamtSchema, DtdProcessing = DtdProcessing.Prohibit };
                using var ms = new MemoryStream(camtXml, writable: false);
                using var xr = XmlReader.Create(ms, settings);
                _ = camtSerializer.Deserialize(xr);
                byte[] mac = HMACSHA256.HashData(lauKey, camtXml);
                if (!CryptographicOperations.FixedTimeEquals(mac, HMACSHA256.HashData(lauKey, camtXml))) throw new InvalidOperationException("LAU mismatch");
            }));

            if (runSign)
            {
                int signIters = tx == 10 ? 25 : 5;
                byte[] stxSigned = await Iso20022Signer.SignEnvelopeAsync(painXml, creds);
                byte[] bclSigned = SignBclDualRef(painXml, cert);

                rows.Add(Measure("STX", "pain.001", tx, "dual-xmldsig-verify", stxSigned.Length, signIters, () =>
                {
                    using Iso20022VerifiedEnvelope v = Iso20022Verifier.VerifyEnvelopeAsync(stxSigned, trust).AsTask().GetAwaiter().GetResult();
                    if (v.Header.BizMsgIdr.Length == 0) throw new InvalidOperationException("STX verify empty");
                }));

                rows.Add(Measure("BCL", "pain.001", tx, "signedxml-verify", bclSigned.Length, signIters, () =>
                {
                    VerifyBclDualRef(bclSigned, cert);
                }));
            }
        }

        foreach (BenchRow m in rows)
        {
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0} | {1} | {2} | {3} | {4} | {5:F2} | {6:F0} | {7:F1} | {8:F0} | {9} | {10} | {11} | {12:F1}",
                m.Engine, m.Message, m.TxCount, m.Stage, m.WireBytes, m.MeanMs, m.TxPerSec, m.MiBPerSec, m.BytesPerTx,
                m.Gen0, m.Gen1, m.Gen2, m.PeakRssMiB));
        }

        if (csvPath is not null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("runtime,engine,message,tx_count,stage,wire_bytes,mean_ms,tx_per_s,mib_per_s,bytes_per_tx,gen0,gen1,gen2,working_set_mib");
            foreach (BenchRow m in rows)
            {
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4},{5},{6:F3},{7:F1},{8:F2},{9:F1},{10},{11},{12},{13:F1}",
                    Environment.Version, m.Engine, m.Message, m.TxCount, m.Stage, m.WireBytes, m.MeanMs, m.TxPerSec,
                    m.MiBPerSec, m.BytesPerTx, m.Gen0, m.Gen1, m.Gen2, m.PeakRssMiB));
            }
            File.WriteAllText(csvPath, sb.ToString());
        }

        return 0;
    }

    private static async Task RunVerifyAsync(
        byte[] painXml,
        byte[] camtXml,
        StxXmlCompiledSchema stxPainSchema,
        StxXmlCompiledSchema stxCamtSchema,
        BclXmlSchemaSet bclPainSchema,
        BclXmlSchemaSet bclCamtSchema,
        System.Xml.Serialization.XmlSerializer painSerializer,
        System.Xml.Serialization.XmlSerializer camtSerializer,
        XmlSigningCredentials creds,
        IXmlSignerTrustPolicy trust,
        X509Certificate2 cert,
        byte[] lauKey)
    {
        Iso20022EnvelopeValidationResult pr = Iso20022EnvelopeReader.ValidateEnvelope(painXml, new() { CharacterSet = Iso20022CharacterSet.FinX, CompiledSchema = stxPainSchema });
        if (!pr.IsValid || pr.TransactionCount != 10) throw new InvalidOperationException("STX pain verify failed: " + string.Join("; ", pr.Diagnostics));

        Iso20022EnvelopeValidationResult cr = Iso20022EnvelopeReader.ValidateEnvelope(camtXml, new() { CharacterSet = Iso20022CharacterSet.FinX, CompiledSchema = stxCamtSchema });
        if (!cr.IsValid || cr.TransactionCount != 10) throw new InvalidOperationException("STX camt verify failed: " + string.Join("; ", cr.Diagnostics));

        using (var ms = new MemoryStream(painXml, writable: false))
        using (var xr = XmlReader.Create(ms, new XmlReaderSettings { ValidationType = ValidationType.Schema, Schemas = bclPainSchema, DtdProcessing = DtdProcessing.Prohibit }))
        {
            _ = painSerializer.Deserialize(xr);
        }
        using (var ms = new MemoryStream(camtXml, writable: false))
        using (var xr = XmlReader.Create(ms, new XmlReaderSettings { ValidationType = ValidationType.Schema, Schemas = bclCamtSchema, DtdProcessing = DtdProcessing.Prohibit }))
        {
            _ = camtSerializer.Deserialize(xr);
        }

        byte[] mac = Iso20022LauAuthenticator.ComputeExactMac(painXml, lauKey);
        if (!Iso20022LauAuthenticator.VerifyExactMac(painXml, lauKey, mac)) throw new InvalidOperationException("LAU verify failed");

        byte[] stxSigned = await Iso20022Signer.SignEnvelopeAsync(painXml, creds);
        using Iso20022VerifiedEnvelope verified = await Iso20022Verifier.VerifyEnvelopeAsync(stxSigned, trust);
        if (!string.Equals(verified.Header.BizMsgIdr, "BENCH-MSG-1", StringComparison.Ordinal)) throw new InvalidOperationException("STX dual-ref verify failed");

        byte[] bclSigned = SignBclDualRef(painXml, cert);
        VerifyBclDualRef(bclSigned, cert);
    }

    private static BenchRow Measure(string engine, string msg, int txCount, string stage, int wireBytes, int iterations, Action action)
    {
        // Warmup
        action();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int g0 = GC.CollectionCount(0);
        int g1 = GC.CollectionCount(1);
        int g2 = GC.CollectionCount(2);
        long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
        long start = Stopwatch.GetTimestamp();

        for (int i = 0; i < iterations; i++)
            action();

        double elapsedSec = Stopwatch.GetElapsedTime(start).TotalSeconds;
        long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
        g0 = GC.CollectionCount(0) - g0;
        g1 = GC.CollectionCount(1) - g1;
        g2 = GC.CollectionCount(2) - g2;

        double meanMs = (elapsedSec / iterations) * 1000.0;
        double txPerSec = (txCount * (double)iterations) / elapsedSec;
        double mibPerSec = ((wireBytes * (double)iterations) / (1024.0 * 1024.0)) / elapsedSec;
        double bytesPerTx = allocDelta / ((double)iterations * txCount);
        double peakRssMiB = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);

        return new BenchRow(engine, msg, txCount, stage, wireBytes, meanMs, txPerSec, mibPerSec, bytesPerTx, g0, g1, g2, peakRssMiB);
    }

    private static BclXmlSchemaSet CompileBclSchema(string envXsd, string docNs, string docXsd)
    {
        var set = new BclXmlSchemaSet { XmlResolver = new InMemoryXmlResolver(docXsd, docNs) };
        using var rEnv = XmlReader.Create(new StringReader(envXsd));
        set.Add(null, rEnv);
        set.Compile();
        return set;
    }

    private static byte[] SignBclDualRef(byte[] xml, X509Certificate2 cert)
    {
        var doc = new XmlDocument { PreserveWhitespace = true };
        using var ms = new MemoryStream(xml);
        doc.Load(ms);
        var signedXml = new SignedXml(doc) { SigningKey = cert.GetRSAPrivateKey() };
        signedXml.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        signedXml.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;

        var r1 = new Reference("#bah-1") { DigestMethod = SignedXml.XmlDsigSHA256Url };
        r1.AddTransform(new XmlDsigExcC14NTransform());
        signedXml.AddReference(r1);

        var r2 = new Reference("#doc-1") { DigestMethod = SignedXml.XmlDsigSHA256Url };
        r2.AddTransform(new XmlDsigExcC14NTransform());
        signedXml.AddReference(r2);

        signedXml.ComputeSignature();
        XmlElement sigEl = signedXml.GetXml();
        doc.DocumentElement!.AppendChild(doc.ImportNode(sigEl, deep: true));
        return Encoding.UTF8.GetBytes(doc.OuterXml);
    }

    private static void VerifyBclDualRef(byte[] signedBytes, X509Certificate2 cert)
    {
        var doc = new XmlDocument { PreserveWhitespace = true };
        using var ms = new MemoryStream(signedBytes);
        doc.Load(ms);
        XmlNodeList sigNodes = doc.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl);
        if (sigNodes.Count != 1) throw new InvalidOperationException("Expected 1 Signature");
        var signedXml = new SignedXml(doc);
        signedXml.LoadXml((XmlElement)sigNodes[0]!);
        if (!signedXml.CheckSignature(cert, verifySignatureOnly: true))
            throw new InvalidOperationException("BCL SignedXml verify failed");
    }

    private static byte[] BuildPainEnvelope(int txCount)
    {
        var buffer = new ArrayBufferWriter<byte>(Math.Max(1024, txCount * 96));
        using var writer = new Iso20022EnvelopeWriter(buffer, Iso20022CharacterSet.FinX);
        writer.WriteEnvelopeStart();
        writer.WriteAppHdr(new Iso20022MessageHeader
        {
            NamespaceUri = Iso20022Constants.Head001V03Namespace,
            BizMsgIdr = "BENCH-MSG-1",
            MsgDefIdr = "pain.001.001.11",
            RawCreationDateTime = "2025-05-01T10:15:30Z",
            ElementId = "bah-1",
        });
        writer.WriteDocumentStart("urn:iso:std:iso:20022:tech:xsd:pain.001.001.11", "doc-1");
        writer.WriteStartElement("CstmrCdtTrfInitn");
        writer.WriteStartElement("PmtInf");
        for (int i = 0; i < txCount; i++)
        {
            writer.WriteStartElement("CdtTrfTxInf");
            writer.WriteSimpleElement("EndToEndId", $"E2E-{i}");
            writer.WriteAmountElement("InstdAmt", "125.50", "EUR");
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteDocumentEnd();
        writer.WriteEnvelopeEnd();
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] BuildCamtEnvelope(int txCount)
    {
        var buffer = new ArrayBufferWriter<byte>(Math.Max(1024, txCount * 96));
        using var writer = new Iso20022EnvelopeWriter(buffer, Iso20022CharacterSet.FinX);
        writer.WriteEnvelopeStart();
        writer.WriteAppHdr(new Iso20022MessageHeader
        {
            NamespaceUri = Iso20022Constants.Head001V03Namespace,
            BizMsgIdr = "BENCH-CAMT-1",
            MsgDefIdr = "camt.053.001.10",
            RawCreationDateTime = "2025-05-01T10:15:30Z",
            ElementId = "bah-1",
        });
        writer.WriteDocumentStart("urn:iso:std:iso:20022:tech:xsd:camt.053.001.10", "doc-1");
        writer.WriteStartElement("BkToCstmrStmt");
        writer.WriteStartElement("Stmt");
        for (int i = 0; i < txCount; i++)
        {
            writer.WriteStartElement("Ntry");
            writer.WriteAmountElement("Amt", "45.25", "USD");
            writer.WriteSimpleElement("EndToEndId", $"NTRY-{i}");
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteDocumentEnd();
        writer.WriteEnvelopeEnd();
        return buffer.WrittenSpan.ToArray();
    }

    private sealed class InMemoryXmlResolver(string docXsd, string docNs) : XmlResolver
    {
        public override object? GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            string name = absoluteUri.Segments[^1];
            string content = string.Equals(name, "bah.xsd", StringComparison.Ordinal) ? BahXsd : docXsd;
            _ = docNs;
            return new MemoryStream(Encoding.UTF8.GetBytes(content));
        }
    }

    private readonly record struct BenchRow(
        string Engine,
        string Message,
        int TxCount,
        string Stage,
        int WireBytes,
        double MeanMs,
        double TxPerSec,
        double MiBPerSec,
        double BytesPerTx,
        int Gen0,
        int Gen1,
        int Gen2,
        double PeakRssMiB);
}

[XmlRoot("BusinessMessage")]
public sealed class BclPainEnvelope
{
    [XmlElement("AppHdr", Namespace = "urn:iso:std:iso:20022:tech:xsd:head.001.001.03")]
    public BclAppHdr? AppHdr { get; set; }

    [XmlElement("Document", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.11")]
    public BclPainDocument? Document { get; set; }
}

[XmlRoot("BusinessMessage")]
public sealed class BclCamtEnvelope
{
    [XmlElement("AppHdr", Namespace = "urn:iso:std:iso:20022:tech:xsd:head.001.001.03")]
    public BclAppHdr? AppHdr { get; set; }

    [XmlElement("Document", Namespace = "urn:iso:std:iso:20022:tech:xsd:camt.053.001.10")]
    public BclCamtDocument? Document { get; set; }
}

public sealed class BclAppHdr
{
    [XmlAttribute("Id")]
    public string? Id { get; set; }
    public string? BizMsgIdr { get; set; }
    public string? MsgDefIdr { get; set; }
    public string? CreDt { get; set; }
}

public sealed class BclPainDocument
{
    [XmlAttribute("Id")]
    public string? Id { get; set; }
    public BclCstmrCdtTrfInitn? CstmrCdtTrfInitn { get; set; }
}

public sealed class BclCstmrCdtTrfInitn
{
    public BclPmtInf? PmtInf { get; set; }
}

public sealed class BclPmtInf
{
    [XmlElement("CdtTrfTxInf")]
    public List<BclTxInf>? Transactions { get; set; }
}

public sealed class BclTxInf
{
    public string? EndToEndId { get; set; }
    public BclAmt? InstdAmt { get; set; }
}

public sealed class BclCamtDocument
{
    [XmlAttribute("Id")]
    public string? Id { get; set; }
    public BclBkToCstmrStmt? BkToCstmrStmt { get; set; }
}

public sealed class BclBkToCstmrStmt
{
    public BclStmt? Stmt { get; set; }
}

public sealed class BclStmt
{
    [XmlElement("Ntry")]
    public List<BclNtry>? Entries { get; set; }
}

public sealed class BclNtry
{
    public BclAmt? Amt { get; set; }
    public string? EndToEndId { get; set; }
}

public sealed class BclAmt
{
    [XmlAttribute("Ccy")]
    public string? Ccy { get; set; }
    [XmlText]
    public string? Value { get; set; }
}
