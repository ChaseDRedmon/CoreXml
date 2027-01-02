using System.Buffers;
using System.Text;
using CoreXml.Catalogs;
using CoreXml.Schema;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Iso20022.Tests;

public sealed class Iso20022CatalogSchemaCompilerTests
{
    private const string EnvelopeRootUri = "http://example.invalid/iso20022/envelope.xsd";

    private const string CatalogXml = """
        <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
          <uri name="http://example.invalid/iso20022/envelope.xsd" uri="schemas/envelope.xsd"/>
          <uri name="http://example.invalid/iso20022/head.001.001.03.xsd" uri="schemas/head.001.001.03.xsd"/>
          <system systemId="http://example.invalid/iso20022/pain.001.001.11.xsd" uri="schemas/pain.001.001.11.xsd"/>
          <rewriteURI uriStartString="http://example.invalid/iso20022/rewrite/" rewritePrefix="schemas/parts/"/>
          <uri name="http://example.invalid/iso20022/types.xsd" uri="schemas/types.xsd"/>
        </catalog>
        """;

    private const string TypesXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:types.common"
                   elementFormDefault="qualified">
          <xs:simpleType name="BicCodeType">
            <xs:restriction base="xs:string">
              <xs:pattern value="[A-Z0-9]{8}([A-Z0-9]{3})?"/>
            </xs:restriction>
          </xs:simpleType>
          <xs:simpleType name="CurrencyCodeType">
            <xs:restriction base="xs:string">
              <xs:pattern value="[A-Z]{3}"/>
            </xs:restriction>
          </xs:simpleType>
          <xs:complexType name="ActiveCurrencyAndAmount">
            <xs:simpleContent>
              <xs:extension base="xs:decimal">
                <xs:attribute name="Ccy" type="t:CurrencyCodeType" use="required" xmlns:t="urn:iso:std:iso:20022:tech:xsd:types.common"/>
              </xs:extension>
            </xs:simpleContent>
          </xs:complexType>
        </xs:schema>
        """;

    private const string Head001Xsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:h="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   xmlns:t="urn:iso:std:iso:20022:tech:xsd:types.common"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   elementFormDefault="qualified">
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:types.common"
                     schemaLocation="http://example.invalid/iso20022/types.xsd"/>
          <xs:complexType name="PartyIdentification">
            <xs:sequence>
              <xs:element name="FIId">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="FinInstnId">
                      <xs:complexType>
                        <xs:sequence>
                          <xs:element name="BICFI" type="t:BicCodeType"/>
                        </xs:sequence>
                      </xs:complexType>
                    </xs:element>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:sequence>
          </xs:complexType>
          <xs:element name="AppHdr">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="Fr" type="h:PartyIdentification"/>
                <xs:element name="To" type="h:PartyIdentification"/>
                <xs:element name="BizMsgIdr" type="xs:string"/>
                <xs:element name="MsgDefIdr" type="xs:string"/>
                <xs:element name="BizSvc" type="xs:string" minOccurs="0"/>
                <xs:element name="CreDt" type="xs:dateTime"/>
              </xs:sequence>
              <xs:attribute name="Id" type="xs:string" use="optional"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string PainTxPartXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:t="urn:iso:std:iso:20022:tech:xsd:types.common"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                   elementFormDefault="qualified">
          <xs:complexType name="CreditTransferTx">
            <xs:sequence>
              <xs:element name="EndToEndId" type="xs:string"/>
              <xs:element name="InstdAmt" type="t:ActiveCurrencyAndAmount"/>
            </xs:sequence>
          </xs:complexType>
        </xs:schema>
        """;

    private const string Pain001Xsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:p="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                   elementFormDefault="qualified">
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:types.common"
                     schemaLocation="http://example.invalid/iso20022/types.xsd"/>
          <xs:include schemaLocation="http://example.invalid/iso20022/rewrite/pain-tx.xsd"/>
          <xs:element name="Document">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="CstmrCdtTrfInitn">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="PmtInf">
                        <xs:complexType>
                          <xs:sequence>
                            <xs:element name="CdtTrfTxInf" type="p:CreditTransferTx" maxOccurs="unbounded"/>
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

    private const string EnvelopeXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:h="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   xmlns:p="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                   elementFormDefault="qualified">
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                     schemaLocation="http://example.invalid/iso20022/head.001.001.03.xsd"/>
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                     schemaLocation="http://example.invalid/iso20022/pain.001.001.11.xsd"/>
          <xs:element name="BusinessMessage">
            <xs:complexType>
              <xs:sequence>
                <xs:element ref="h:AppHdr"/>
                <xs:element ref="p:Document"/>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private static byte[] BuildEnvelopeBytes(string fromBic = "BANKDEFFXXX", string amount = "125.50", string currency = "EUR", string? extraElementName = null)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Iso20022EnvelopeWriter(buffer))
        {
            writer.WriteEnvelopeStart();
            writer.WriteAppHdr(new Iso20022MessageHeader
            {
                NamespaceUri = Iso20022Constants.Head001V03Namespace,
                BizMsgIdr = "CAT-MSG-001",
                MsgDefIdr = "pain.001.001.11",
                BizSvc = "swift.cbprplus.02",
                RawCreationDateTime = "2025-05-01T10:15:30Z",
                FromBic = fromBic,
                ToBic = "BANKGB2LXXX",
                ElementId = "bah-cat",
            });
            writer.WriteDocumentStart("urn:iso:std:iso:20022:tech:xsd:pain.001.001.11", "doc-cat");
            writer.WriteStartElement("CstmrCdtTrfInitn");
            writer.WriteStartElement("PmtInf");
            writer.WriteStartElement("CdtTrfTxInf");
            writer.WriteSimpleElement("EndToEndId", "E2E-CAT-1");
            writer.WriteAmountElement("InstdAmt", amount, currency);
            if (extraElementName is not null)
                writer.WriteSimpleElement(extraElementName, "unexpected");
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteDocumentEnd();
            writer.WriteEnvelopeEnd();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static string CreateTempDirectory(string suffix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"stx-iso-cat-{suffix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteSchemaFixtureTree(string rootDir, string catalogRelativePath = "catalog.xml")
    {
        string catalogPath = Path.Combine(rootDir, catalogRelativePath);
        string catalogDir = Path.GetDirectoryName(catalogPath)!;
        string schemasDir = Path.Combine(catalogDir, "schemas");
        string partsDir = Path.Combine(schemasDir, "parts");
        Directory.CreateDirectory(partsDir);

        File.WriteAllText(catalogPath, CatalogXml, Encoding.UTF8);
        File.WriteAllText(Path.Combine(schemasDir, "envelope.xsd"), EnvelopeXsd, Encoding.UTF8);
        File.WriteAllText(Path.Combine(schemasDir, "head.001.001.03.xsd"), Head001Xsd, Encoding.UTF8);
        File.WriteAllText(Path.Combine(schemasDir, "pain.001.001.11.xsd"), Pain001Xsd, Encoding.UTF8);
        File.WriteAllText(Path.Combine(partsDir, "pain-tx.xsd"), PainTxPartXsd, Encoding.UTF8);
        File.WriteAllText(Path.Combine(schemasDir, "types.xsd"), TypesXsd, Encoding.UTF8);
    }

    private static void DeleteTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Test]
    public void CompileFromCatalogDirectory_and_CompileFromCatalog_validate_multifile_envelope_graph()
    {
        string tempRoot = CreateTempDirectory("dir");
        try
        {
            WriteSchemaFixtureTree(tempRoot);

            XmlCompiledSchema fromDir = Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(tempRoot, EnvelopeRootUri);
            XmlCatalog loadedCatalog = XmlCatalog.LoadFromDirectory(tempRoot, "catalog.xml");
            XmlCompiledSchema fromCatalog = Iso20022CatalogSchemaCompiler.CompileFromCatalog(loadedCatalog, tempRoot, EnvelopeRootUri);

            byte[] validEnvelope = BuildEnvelopeBytes();
            byte[] invalidBicEnvelope = BuildEnvelopeBytes(fromBic: "BAD");
            byte[] invalidExtraElementEnvelope = BuildEnvelopeBytes(extraElementName: "RogueField");

            foreach (XmlCompiledSchema schema in new[] { fromDir, fromCatalog })
            {
                Iso20022EnvelopeValidationResult ok = Iso20022EnvelopeReader.ValidateEnvelope(
                    validEnvelope,
                    new Iso20022EnvelopeValidationOptions { CompiledSchema = schema });
                ok.IsValid.ShouldBeTrue();
                ok.Diagnostics.ShouldBeEmpty();

                Iso20022EnvelopeValidationResult badBic = Iso20022EnvelopeReader.ValidateEnvelope(
                    invalidBicEnvelope,
                    new Iso20022EnvelopeValidationOptions { CompiledSchema = schema });
                badBic.IsValid.ShouldBeFalse();
                badBic.Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.SchemaValidationFailed).ShouldBeTrue();

                Iso20022EnvelopeValidationResult badExtra = Iso20022EnvelopeReader.ValidateEnvelope(
                    invalidExtraElementEnvelope,
                    new Iso20022EnvelopeValidationOptions { CompiledSchema = schema });
                badExtra.IsValid.ShouldBeFalse();
                badExtra.Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.SchemaValidationFailed).ShouldBeTrue();
            }
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Test]
    public void CompileFromCatalogDirectory_supports_custom_catalog_relative_path()
    {
        string tempRoot = CreateTempDirectory("custom-cat");
        try
        {
            WriteSchemaFixtureTree(tempRoot, "config/iso-catalog.xml");
            XmlCompiledSchema schema = Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(
                tempRoot,
                EnvelopeRootUri,
                catalogRelativePath: "config/iso-catalog.xml");

            Iso20022EnvelopeValidationResult result = Iso20022EnvelopeReader.ValidateEnvelope(
                BuildEnvelopeBytes(),
                new Iso20022EnvelopeValidationOptions { CompiledSchema = schema });
            result.IsValid.ShouldBeTrue();
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Test]
    public void CompileFromVirtualCatalog_validates_multifile_graph_with_zero_filesystem_access()
    {
        var virtualFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["schemas/envelope.xsd"] = Encoding.UTF8.GetBytes(EnvelopeXsd),
            ["schemas/head.001.001.03.xsd"] = Encoding.UTF8.GetBytes(Head001Xsd),
            ["schemas/pain.001.001.11.xsd"] = Encoding.UTF8.GetBytes(Pain001Xsd),
            ["schemas/parts/pain-tx.xsd"] = Encoding.UTF8.GetBytes(PainTxPartXsd),
            ["schemas/types.xsd"] = Encoding.UTF8.GetBytes(TypesXsd),
        };

        var requestedKeys = new List<string>();
        XmlCatalog catalog = XmlCatalog.Parse(CatalogXml);
        XmlCompiledSchema schema = Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
            catalog,
            key =>
            {
                requestedKeys.Add(key);
                return virtualFiles.TryGetValue(key, out byte[]? bytes) ? (ReadOnlyMemory<byte>?)bytes : null;
            },
            EnvelopeRootUri);

        requestedKeys.Contains("schemas/envelope.xsd", StringComparer.Ordinal).ShouldBeTrue();
        requestedKeys.Contains("schemas/head.001.001.03.xsd", StringComparer.Ordinal).ShouldBeTrue();
        requestedKeys.Contains("schemas/pain.001.001.11.xsd", StringComparer.Ordinal).ShouldBeTrue();
        requestedKeys.Contains("schemas/parts/pain-tx.xsd", StringComparer.Ordinal).ShouldBeTrue();
        requestedKeys.Contains("schemas/types.xsd", StringComparer.Ordinal).ShouldBeTrue();

        Iso20022EnvelopeValidationResult ok = Iso20022EnvelopeReader.ValidateEnvelope(
            BuildEnvelopeBytes(),
            new Iso20022EnvelopeValidationOptions { CompiledSchema = schema });
        ok.IsValid.ShouldBeTrue();

        Iso20022EnvelopeValidationResult bad = Iso20022EnvelopeReader.ValidateEnvelope(
            BuildEnvelopeBytes(fromBic: "BAD"),
            new Iso20022EnvelopeValidationOptions { CompiledSchema = schema });
        bad.IsValid.ShouldBeFalse();
        bad.Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.SchemaValidationFailed).ShouldBeTrue();
    }

    [Test]
    public void CompileFromCatalog_blocks_path_traversal_escaping_jail_directory()
    {
        string outerDir = CreateTempDirectory("outer");
        try
        {
            string jailDir = Path.Combine(outerDir, "jail");
            Directory.CreateDirectory(jailDir);
            string escapedFile = Path.Combine(outerDir, "secret.xsd");
            File.WriteAllText(escapedFile, TypesXsd, Encoding.UTF8);

            const string traversalCatalog = """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://example.invalid/iso20022/envelope.xsd" uri="../secret.xsd"/>
                </catalog>
                """;
            File.WriteAllText(Path.Combine(jailDir, "catalog.xml"), traversalCatalog, Encoding.UTF8);

            XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(jailDir, EnvelopeRootUri));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.PathTraversal);
        }
        finally
        {
            DeleteTempDirectory(outerDir);
        }
    }

    [Test]
    public void CompileFromVirtualCatalog_blocks_path_traversal_above_virtual_root()
    {
        const string traversalCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/iso20022/envelope.xsd" uri="schemas/../../escape.xsd"/>
            </catalog>
            """;
        XmlCatalog catalog = XmlCatalog.Parse(traversalCatalog);

        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                _ => Encoding.UTF8.GetBytes(TypesXsd),
                EnvelopeRootUri));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.PathTraversal);
    }

    [Test]
    public void CompileFromCatalog_blocks_symlink_escaping_jail_directory()
    {
        string outerDir = CreateTempDirectory("sym-outer");
        try
        {
            string jailDir = Path.Combine(outerDir, "jail");
            string schemasDir = Path.Combine(jailDir, "schemas");
            Directory.CreateDirectory(schemasDir);
            string outsideFile = Path.Combine(outerDir, "outside.xsd");
            File.WriteAllText(outsideFile, TypesXsd, Encoding.UTF8);

            string linkPath = Path.Combine(schemasDir, "escape-link.xsd");
            try
            {
                File.CreateSymbolicLink(linkPath, outsideFile);
            }
            catch (IOException) when (OperatingSystem.IsWindows())
            {
                return;
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
            {
                return;
            }

            const string symlinkCatalog = """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://example.invalid/iso20022/envelope.xsd" uri="schemas/escape-link.xsd"/>
                </catalog>
                """;
            File.WriteAllText(Path.Combine(jailDir, "catalog.xml"), symlinkCatalog, Encoding.UTF8);

            XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(jailDir, EnvelopeRootUri));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.SymlinkEscape);
        }
        finally
        {
            DeleteTempDirectory(outerDir);
        }
    }
    [TestCase("http://example.invalid/unmapped.xsd")]
    [TestCase("https://attacker.invalid/evil.xsd")]
    [TestCase("ftp://example.invalid/schema.xsd")]
    [TestCase(" https://evil.invalid/leading-space.xsd")]
    public void CompileFromVirtualCatalog_rejects_unmapped_network_schemes_with_zero_network_io(string unmappedUrl)
    {
        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                XmlCatalog.Empty,
                _ => null,
                unmappedUrl));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
    }
    [TestCase("file://remote/share/a.xsd")]
    [TestCase("//unc/share/a.xsd")]
    [TestCase("\\\\unc\\share\\a.xsd")]
    [TestCase("  file://remote/share/a.xsd")]
    public void CompileFromVirtualCatalog_rejects_unmapped_unc_and_remote_file_uris(string uncOrRemoteUri)
    {
        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                XmlCatalog.Empty,
                _ => null,
                uncOrRemoteUri));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.UncPathProhibited);
    }

    [Test]
    public void CompileFromVirtualCatalog_rejects_catalog_mapping_to_network_scheme()
    {
        const string badMappingCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="urn:iso:std:iso:20022:tech:xsd:head.001.001.03" uri="https://attacker.invalid/head.xsd"/>
            </catalog>
            """;
        XmlCatalog catalog = XmlCatalog.Parse(badMappingCatalog);

        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                _ => Encoding.UTF8.GetBytes(Head001Xsd),
                Iso20022Constants.Head001V03Namespace));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
    }

    [Test]
    public void CompileFromVirtualCatalog_fails_closed_for_missing_urn_and_respects_privacy_safe_diagnostics()
    {
        const string missingUrn = "urn:iso:std:iso:20022:tech:xsd:missing.001.001.01";
        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                XmlCatalog.Empty,
                _ => null,
                missingUrn,
                catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));

        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
        ex.CatalogUri.ShouldBeNull();
        ex.Message.ShouldNotContain(missingUrn,Shouldly.Case.Sensitive);

        XmlCatalogException networkEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                XmlCatalog.Empty,
                _ => null,
                "https://secret.internal.example/pain.xsd",
                catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));
        networkEx.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
        networkEx.CatalogUri.ShouldBeNull();
        networkEx.Message.ShouldNotContain("secret.internal.example",Shouldly.Case.Sensitive);

        XmlCatalog mappedMissingCatalog = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/iso20022/missing-file.xsd" uri="schemas/does-not-exist.xsd"/>
            </catalog>
            """);
        XmlCatalogException mappedMissingEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                mappedMissingCatalog,
                _ => null,
                "http://example.invalid/iso20022/missing-file.xsd",
                catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));
        mappedMissingEx.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
        mappedMissingEx.CatalogUri.ShouldBeNull();
        mappedMissingEx.Message.ShouldNotContain("missing-file.xsd",Shouldly.Case.Sensitive);

        string tempRoot = CreateTempDirectory("privacy");
        try
        {
            WriteSchemaFixtureTree(tempRoot);
            XmlCatalogException dirEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(
                    tempRoot,
                    "urn:iso:std:iso:20022:tech:xsd:missing-dir.001.001.01",
                    catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));
            dirEx.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
            dirEx.CatalogUri.ShouldBeNull();
            dirEx.Message.ShouldNotContain(tempRoot,Shouldly.Case.Sensitive);
            dirEx.Message.ShouldNotContain("missing-dir",Shouldly.Case.Sensitive);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Test]
    public void CompileFromVirtualCatalog_throws_XmlSchemaException_on_broken_xsd()
    {
        const string brokenXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:broken">
              <xs:element name="Broken" type="xs:doesNotExist"/>
            </xs:schema>
            """;
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="urn:broken" uri="broken.xsd"/>
            </catalog>
            """;
        XmlCatalog catalog = XmlCatalog.Parse(catalogXml);

        XmlSchemaException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                key => string.Equals(key, "broken.xsd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(brokenXsd) : null,
                "urn:broken"));
        ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.SchemaCompileError);

        XmlSchemaException privateEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                key => string.Equals(key, "broken.xsd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(brokenXsd) : null,
                "urn:broken",
                catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));
        privateEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.SchemaCompileError);
        privateEx.SchemaUri.ShouldBeNull();
    }

    [Test]
    public void CompileFromVirtualCatalog_does_not_mutate_caller_schema_options_and_preserves_limits()
    {
        var sentinelResolver = new DictionaryXmlSchemaResolver();
        var callerOptions = new XmlSchemaCompilationOptions
        {
            Resolver = sentinelResolver,
            MaxSchemaDocuments = 2,
        };

        var virtualFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["schemas/envelope.xsd"] = Encoding.UTF8.GetBytes(EnvelopeXsd),
            ["schemas/head.001.001.03.xsd"] = Encoding.UTF8.GetBytes(Head001Xsd),
            ["schemas/pain.001.001.11.xsd"] = Encoding.UTF8.GetBytes(Pain001Xsd),
            ["schemas/parts/pain-tx.xsd"] = Encoding.UTF8.GetBytes(PainTxPartXsd),
            ["schemas/types.xsd"] = Encoding.UTF8.GetBytes(TypesXsd),
        };

        XmlCatalog catalog = XmlCatalog.Parse(CatalogXml);
        XmlSchemaException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                key => virtualFiles.TryGetValue(key, out byte[]? bytes) ? (ReadOnlyMemory<byte>?)bytes : null,
                EnvelopeRootUri,
                schemaOptions: callerOptions));

        ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.LimitExceeded);
        callerOptions.Resolver.ShouldBeSameAs(sentinelResolver);
    }

    [Test]
    public void CompileFromCatalog_validates_required_arguments()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Iso20022CatalogSchemaCompiler.CompileFromCatalog(null!, "/tmp", EnvelopeRootUri));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(null!, _ => null, EnvelopeRootUri));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(XmlCatalog.Empty, null!, EnvelopeRootUri));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(string.Empty, EnvelopeRootUri));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory("/tmp", "   "));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Iso20022CatalogSchemaCompiler.CompileFromCatalog(XmlCatalog.Empty, "/tmp", "   "));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(XmlCatalog.Empty, _ => null, "   "));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void CompileFromVirtualCatalog_unlinked_delegateURI_and_nextCatalog_classify_mapped_missing_vs_unmapped(bool privacySafe)
    {
        const string rootCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <delegateURI uriStartString="http://example.invalid/iso20022/" catalog="catalogs/delegate-uri.xml"/>
              <delegateSystem systemIdStartString="http://sys.invalid/iso20022/" catalog="catalogs/delegate-sys.xml"/>
              <nextCatalog catalog="catalogs/next.xml"/>
            </catalog>
            """;
        const string delegateUriCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/iso20022/envelope.xsd" uri="../schemas/envelope.xsd"/>
              <uri name="http://example.invalid/iso20022/head.001.001.03.xsd" uri="../schemas/head.001.001.03.xsd"/>
              <uri name="http://example.invalid/iso20022/pain.001.001.11.xsd" uri="../schemas/pain.001.001.11.xsd"/>
              <rewriteURI uriStartString="http://example.invalid/iso20022/rewrite/" rewritePrefix="../schemas/parts/"/>
              <uri name="http://example.invalid/iso20022/types.xsd" uri="../schemas/types.xsd"/>
              <uri name="http://example.invalid/iso20022/missing-http.xsd" uri="../schemas/does-not-exist-http.xsd"/>
            </catalog>
            """;
        const string delegateSysCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="http://sys.invalid/iso20022/missing-sys.xsd" uri="../schemas/does-not-exist-sys.xsd"/>
            </catalog>
            """;
        const string nextCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="urn:iso:std:iso:20022:tech:xsd:missing-urn.001.001.01" uri="../schemas/does-not-exist-urn.xsd"/>
              <uri name="http://next.invalid/missing-next.xsd" uri="../schemas/does-not-exist-next.xsd"/>
            </catalog>
            """;

        var virtualFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["catalogs/delegate-uri.xml"] = Encoding.UTF8.GetBytes(delegateUriCatalogXml),
            ["catalogs/delegate-sys.xml"] = Encoding.UTF8.GetBytes(delegateSysCatalogXml),
            ["catalogs/next.xml"] = Encoding.UTF8.GetBytes(nextCatalogXml),
            ["schemas/envelope.xsd"] = Encoding.UTF8.GetBytes(EnvelopeXsd),
            ["schemas/head.001.001.03.xsd"] = Encoding.UTF8.GetBytes(Head001Xsd),
            ["schemas/pain.001.001.11.xsd"] = Encoding.UTF8.GetBytes(Pain001Xsd),
            ["schemas/parts/pain-tx.xsd"] = Encoding.UTF8.GetBytes(PainTxPartXsd),
            ["schemas/types.xsd"] = Encoding.UTF8.GetBytes(TypesXsd),
        };

        int envelopeFetchCount = 0;
        ReadOnlyMemory<byte>? Provider(string key)
        {
            if (string.Equals(key, "schemas/envelope.xsd", StringComparison.Ordinal))
                envelopeFetchCount++;
            return virtualFiles.TryGetValue(key, out ReadOnlyMemory<byte> bytes) ? (ReadOnlyMemory<byte>?)bytes : null;
        }

        XmlCatalog catalog = XmlCatalog.Parse(rootCatalogXml);
        var options = new XmlCatalogOptions { PrivacySafeDiagnostics = privacySafe };

        // (a) Valid schema resolution through unlinked delegateURI (single fetch for root schema)
        XmlCompiledSchema compiled = Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
            catalog,
            key => Provider(key),
            EnvelopeRootUri,
            catalogOptions: options);
        envelopeFetchCount.ShouldBe(1);

        Iso20022EnvelopeValidationResult ok = Iso20022EnvelopeReader.ValidateEnvelope(
            BuildEnvelopeBytes(),
            new Iso20022EnvelopeValidationOptions { CompiledSchema = compiled });
        ok.IsValid.ShouldBeTrue();

        // (b) Mapped-missing http:// & urn: URIs via unlinked delegateURI, delegateSystem, and nextCatalog
        string[] mappedMissingUris =
        [
            "http://example.invalid/iso20022/missing-http.xsd",
            "http://sys.invalid/iso20022/missing-sys.xsd",
            "urn:iso:std:iso:20022:tech:xsd:missing-urn.001.001.01",
            "http://next.invalid/missing-next.xsd",
        ];
        foreach (string missingUri in mappedMissingUris)
        {
            XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                    catalog,
                    key => Provider(key),
                    missingUri,
                    catalogOptions: options));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
            if (privacySafe)
            {
                ex.CatalogUri.ShouldBeNull();
                ex.Message.ShouldNotContain(missingUri,Shouldly.Case.Sensitive);
                ex.Message.ShouldNotContain("does-not-exist",Shouldly.Case.Sensitive);
            }
            else
            {
                ex.CatalogUri.ShouldBe(missingUri);
                ex.Message.ShouldContain("Catalog-mapped resource",Shouldly.Case.Sensitive);
                ex.Message.ShouldContain(missingUri,Shouldly.Case.Sensitive);
            }
        }

        // (c) Truly unmapped http:// URI (both matching delegateURI prefix with no child entry and completely unmatched)
        string[] unmappedHttpUris =
        [
            "http://example.invalid/iso20022/truly-unmapped.xsd",
            "https://unmapped.invalid/remote.xsd",
        ];
        foreach (string unmappedUri in unmappedHttpUris)
        {
            XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                    catalog,
                    key => Provider(key),
                    unmappedUri,
                    catalogOptions: options));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
            if (privacySafe)
            {
                ex.CatalogUri.ShouldBeNull();
                ex.Message.ShouldNotContain(unmappedUri,Shouldly.Case.Sensitive);
            }
            else
            {
                ex.CatalogUri.ShouldBe(unmappedUri);
                ex.Message.ShouldContain(unmappedUri,Shouldly.Case.Sensitive);
            }
        }
    }

    [Test]
    public void CompileFromVirtualCatalog_fails_closed_when_uri_entry_is_mapped_missing_even_if_system_entry_exists()
    {
        const string fallbackCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/iso20022/envelope.xsd" uri="schemas/missing-uri-target.xsd"/>
              <system systemId="http://example.invalid/iso20022/envelope.xsd" uri="schemas/envelope.xsd"/>
              <uri name="http://example.invalid/iso20022/head.001.001.03.xsd" uri="schemas/head.001.001.03.xsd"/>
              <system systemId="http://example.invalid/iso20022/pain.001.001.11.xsd" uri="schemas/pain.001.001.11.xsd"/>
              <rewriteURI uriStartString="http://example.invalid/iso20022/rewrite/" rewritePrefix="schemas/parts/"/>
              <uri name="http://example.invalid/iso20022/types.xsd" uri="schemas/types.xsd"/>
            </catalog>
            """;

        var virtualFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["schemas/envelope.xsd"] = Encoding.UTF8.GetBytes(EnvelopeXsd),
            ["schemas/head.001.001.03.xsd"] = Encoding.UTF8.GetBytes(Head001Xsd),
            ["schemas/pain.001.001.11.xsd"] = Encoding.UTF8.GetBytes(Pain001Xsd),
            ["schemas/parts/pain-tx.xsd"] = Encoding.UTF8.GetBytes(PainTxPartXsd),
            ["schemas/types.xsd"] = Encoding.UTF8.GetBytes(TypesXsd),
        };

        var requestedKeys = new List<string>();
        XmlCatalog catalog = XmlCatalog.Parse(fallbackCatalogXml);

        // Default (catalogOptions: null) is privacy-safe: omits CatalogUri and raw target URI.
        XmlCatalogException defaultEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                key =>
                {
                    requestedKeys.Add(key);
                    return virtualFiles.TryGetValue(key, out ReadOnlyMemory<byte> bytes) ? (ReadOnlyMemory<byte>?)bytes : null;
                },
                EnvelopeRootUri));

        defaultEx.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
        defaultEx.CatalogUri.ShouldBeNull();
        defaultEx.Message.ShouldNotContain(EnvelopeRootUri, Shouldly.Case.Sensitive);
        requestedKeys.ShouldBe(["schemas/missing-uri-target.xsd"]);

        requestedKeys.Clear();
        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                key =>
                {
                    requestedKeys.Add(key);
                    return virtualFiles.TryGetValue(key, out ReadOnlyMemory<byte> bytes) ? (ReadOnlyMemory<byte>?)bytes : null;
                },
                EnvelopeRootUri,
                catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = false }));

        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
        ex.CatalogUri.ShouldBe(EnvelopeRootUri);
        ex.Message.ShouldContain("Catalog-mapped resource", Shouldly.Case.Sensitive);
        requestedKeys.ShouldBe(["schemas/missing-uri-target.xsd"]);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void CompileFromCatalog_unlinked_delegateURI_and_nextCatalog_filesystem_and_privacy_safe_diagnostics(bool privacySafe)
    {
        string tempRoot = CreateTempDirectory("unlinked-fs");
        try
        {
            string catalogsDir = Path.Combine(tempRoot, "catalogs");
            string schemasDir = Path.Combine(tempRoot, "schemas");
            string partsDir = Path.Combine(schemasDir, "parts");
            Directory.CreateDirectory(catalogsDir);
            Directory.CreateDirectory(partsDir);

            File.WriteAllText(Path.Combine(catalogsDir, "delegate-uri.xml"), """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://example.invalid/iso20022/envelope.xsd" uri="../schemas/envelope.xsd"/>
                  <uri name="http://example.invalid/iso20022/head.001.001.03.xsd" uri="../schemas/head.001.001.03.xsd"/>
                  <uri name="http://example.invalid/iso20022/pain.001.001.11.xsd" uri="../schemas/pain.001.001.11.xsd"/>
                  <rewriteURI uriStartString="http://example.invalid/iso20022/rewrite/" rewritePrefix="../schemas/parts/"/>
                  <uri name="http://example.invalid/iso20022/types.xsd" uri="../schemas/types.xsd"/>
                  <uri name="http://example.invalid/iso20022/missing-fs.xsd" uri="../schemas/missing-fs.xsd"/>
                </catalog>
                """, Encoding.UTF8);
            File.WriteAllText(Path.Combine(catalogsDir, "next.xml"), """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="urn:iso:std:iso:20022:tech:xsd:missing-fs.001.001.01" uri="../schemas/missing-urn-fs.xsd"/>
                  <uri name="http://next.invalid/broken-fs.xsd" uri="../schemas/broken-fs.xsd"/>
                </catalog>
                """, Encoding.UTF8);
            File.WriteAllText(Path.Combine(schemasDir, "envelope.xsd"), EnvelopeXsd, Encoding.UTF8);
            File.WriteAllText(Path.Combine(schemasDir, "head.001.001.03.xsd"), Head001Xsd, Encoding.UTF8);
            File.WriteAllText(Path.Combine(schemasDir, "pain.001.001.11.xsd"), Pain001Xsd, Encoding.UTF8);
            File.WriteAllText(Path.Combine(partsDir, "pain-tx.xsd"), PainTxPartXsd, Encoding.UTF8);
            File.WriteAllText(Path.Combine(schemasDir, "types.xsd"), TypesXsd, Encoding.UTF8);
            File.WriteAllText(Path.Combine(schemasDir, "broken-fs.xsd"), "<notSchema/>", Encoding.UTF8);

            XmlCatalog root = XmlCatalog.Parse("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <delegateURI uriStartString="http://example.invalid/iso20022/" catalog="catalogs/delegate-uri.xml"/>
                  <nextCatalog catalog="catalogs/next.xml"/>
                </catalog>
                """);
            var options = new XmlCatalogOptions { PrivacySafeDiagnostics = privacySafe };

            XmlCompiledSchema compiled = Iso20022CatalogSchemaCompiler.CompileFromCatalog(
                root,
                tempRoot,
                EnvelopeRootUri,
                catalogOptions: options);
            Iso20022EnvelopeReader.ValidateEnvelope(
                BuildEnvelopeBytes(),
                new Iso20022EnvelopeValidationOptions { CompiledSchema = compiled }).IsValid.ShouldBeTrue();

            XmlCatalogException mappedHttpEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalog(
                    root,
                    tempRoot,
                    "http://example.invalid/iso20022/missing-fs.xsd",
                    catalogOptions: options));
            mappedHttpEx.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
            mappedHttpEx.Message.ShouldNotContain(tempRoot,Shouldly.Case.Sensitive);

            XmlCatalogException mappedUrnEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalog(
                    root,
                    tempRoot,
                    "urn:iso:std:iso:20022:tech:xsd:missing-fs.001.001.01",
                    catalogOptions: options));
            mappedUrnEx.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
            mappedUrnEx.Message.ShouldNotContain(tempRoot,Shouldly.Case.Sensitive);

            XmlCatalogException unmappedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalog(
                    root,
                    tempRoot,
                    "http://unmapped.invalid/missing.xsd",
                    catalogOptions: options));
            unmappedEx.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);

            XmlSchemaException brokenEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalog(
                    root,
                    tempRoot,
                    "http://next.invalid/broken-fs.xsd",
                    catalogOptions: options));
            brokenEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.SchemaCompileError);

            if (privacySafe)
            {
                mappedHttpEx.CatalogUri.ShouldBeNull();
                mappedHttpEx.Message.ShouldNotContain("missing-fs.xsd",Shouldly.Case.Sensitive);
                mappedUrnEx.CatalogUri.ShouldBeNull();
                mappedUrnEx.Message.ShouldNotContain("missing-fs.001.001.01",Shouldly.Case.Sensitive);
                unmappedEx.CatalogUri.ShouldBeNull();
                unmappedEx.Message.ShouldNotContain("unmapped.invalid",Shouldly.Case.Sensitive);
                brokenEx.SchemaUri.ShouldBeNull();
                brokenEx.Message.ShouldNotContain(tempRoot,Shouldly.Case.Sensitive);
            }
            else
            {
                mappedHttpEx.CatalogUri.ShouldBe("http://example.invalid/iso20022/missing-fs.xsd");
                mappedHttpEx.Message.ShouldContain("Catalog-mapped resource",Shouldly.Case.Sensitive);
                mappedUrnEx.CatalogUri.ShouldBe("urn:iso:std:iso:20022:tech:xsd:missing-fs.001.001.01");
                unmappedEx.CatalogUri.ShouldBe("http://unmapped.invalid/missing.xsd");
                brokenEx.SchemaUri.ShouldBe("http://next.invalid/broken-fs.xsd");
            }
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }
}
