using System.Buffers;
using System.Text;
using System.Text.Xml.Catalogs;
using System.Text.Xml.Iso20022;
using System.Text.Xml.Schema;
using Xunit;

namespace SystemTextXml.Iso20022.Tests;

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

    [Fact]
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
                Assert.True(ok.IsValid);
                Assert.Empty(ok.Diagnostics);

                Iso20022EnvelopeValidationResult badBic = Iso20022EnvelopeReader.ValidateEnvelope(
                    invalidBicEnvelope,
                    new Iso20022EnvelopeValidationOptions { CompiledSchema = schema });
                Assert.False(badBic.IsValid);
                Assert.Contains(badBic.Diagnostics, d => d.ErrorCode == Iso20022ErrorCode.SchemaValidationFailed);

                Iso20022EnvelopeValidationResult badExtra = Iso20022EnvelopeReader.ValidateEnvelope(
                    invalidExtraElementEnvelope,
                    new Iso20022EnvelopeValidationOptions { CompiledSchema = schema });
                Assert.False(badExtra.IsValid);
                Assert.Contains(badExtra.Diagnostics, d => d.ErrorCode == Iso20022ErrorCode.SchemaValidationFailed);
            }
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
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
            Assert.True(result.IsValid);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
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

        Assert.Contains("schemas/envelope.xsd", requestedKeys, StringComparer.Ordinal);
        Assert.Contains("schemas/head.001.001.03.xsd", requestedKeys, StringComparer.Ordinal);
        Assert.Contains("schemas/pain.001.001.11.xsd", requestedKeys, StringComparer.Ordinal);
        Assert.Contains("schemas/parts/pain-tx.xsd", requestedKeys, StringComparer.Ordinal);
        Assert.Contains("schemas/types.xsd", requestedKeys, StringComparer.Ordinal);

        Iso20022EnvelopeValidationResult ok = Iso20022EnvelopeReader.ValidateEnvelope(
            BuildEnvelopeBytes(),
            new Iso20022EnvelopeValidationOptions { CompiledSchema = schema });
        Assert.True(ok.IsValid);

        Iso20022EnvelopeValidationResult bad = Iso20022EnvelopeReader.ValidateEnvelope(
            BuildEnvelopeBytes(fromBic: "BAD"),
            new Iso20022EnvelopeValidationOptions { CompiledSchema = schema });
        Assert.False(bad.IsValid);
        Assert.Contains(bad.Diagnostics, d => d.ErrorCode == Iso20022ErrorCode.SchemaValidationFailed);
    }

    [Fact]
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

            XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(jailDir, EnvelopeRootUri));
            Assert.Equal(XmlCatalogFailureKind.PathTraversal, ex.FailureKind);
        }
        finally
        {
            DeleteTempDirectory(outerDir);
        }
    }

    [Fact]
    public void CompileFromVirtualCatalog_blocks_path_traversal_above_virtual_root()
    {
        const string traversalCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/iso20022/envelope.xsd" uri="schemas/../../escape.xsd"/>
            </catalog>
            """;
        XmlCatalog catalog = XmlCatalog.Parse(traversalCatalog);

        XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                _ => Encoding.UTF8.GetBytes(TypesXsd),
                EnvelopeRootUri));
        Assert.Equal(XmlCatalogFailureKind.PathTraversal, ex.FailureKind);
    }

    [Fact]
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

            XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(jailDir, EnvelopeRootUri));
            Assert.Equal(XmlCatalogFailureKind.SymlinkEscape, ex.FailureKind);
        }
        finally
        {
            DeleteTempDirectory(outerDir);
        }
    }

    [Theory]
    [InlineData("http://example.invalid/unmapped.xsd")]
    [InlineData("https://attacker.invalid/evil.xsd")]
    [InlineData("ftp://example.invalid/schema.xsd")]
    [InlineData(" https://evil.invalid/leading-space.xsd")]
    public void CompileFromVirtualCatalog_rejects_unmapped_network_schemes_with_zero_network_io(string unmappedUrl)
    {
        XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                XmlCatalog.Empty,
                _ => null,
                unmappedUrl));
        Assert.Equal(XmlCatalogFailureKind.NetworkSchemeProhibited, ex.FailureKind);
    }

    [Theory]
    [InlineData("file://remote/share/a.xsd")]
    [InlineData("//unc/share/a.xsd")]
    [InlineData("\\\\unc\\share\\a.xsd")]
    [InlineData("  file://remote/share/a.xsd")]
    public void CompileFromVirtualCatalog_rejects_unmapped_unc_and_remote_file_uris(string uncOrRemoteUri)
    {
        XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                XmlCatalog.Empty,
                _ => null,
                uncOrRemoteUri));
        Assert.Equal(XmlCatalogFailureKind.UncPathProhibited, ex.FailureKind);
    }

    [Fact]
    public void CompileFromVirtualCatalog_rejects_catalog_mapping_to_network_scheme()
    {
        const string badMappingCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="urn:iso:std:iso:20022:tech:xsd:head.001.001.03" uri="https://attacker.invalid/head.xsd"/>
            </catalog>
            """;
        XmlCatalog catalog = XmlCatalog.Parse(badMappingCatalog);

        XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                _ => Encoding.UTF8.GetBytes(Head001Xsd),
                Iso20022Constants.Head001V03Namespace));
        Assert.Equal(XmlCatalogFailureKind.NetworkSchemeProhibited, ex.FailureKind);
    }

    [Fact]
    public void CompileFromVirtualCatalog_fails_closed_for_missing_urn_and_respects_privacy_safe_diagnostics()
    {
        const string missingUrn = "urn:iso:std:iso:20022:tech:xsd:missing.001.001.01";
        XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                XmlCatalog.Empty,
                _ => null,
                missingUrn,
                catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));

        Assert.Equal(XmlCatalogFailureKind.ResourceNotFound, ex.FailureKind);
        Assert.Null(ex.CatalogUri);
        Assert.DoesNotContain(missingUrn, ex.Message, StringComparison.Ordinal);

        XmlCatalogException networkEx = Assert.Throws<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                XmlCatalog.Empty,
                _ => null,
                "https://secret.internal.example/pain.xsd",
                catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));
        Assert.Equal(XmlCatalogFailureKind.NetworkSchemeProhibited, networkEx.FailureKind);
        Assert.Null(networkEx.CatalogUri);
        Assert.DoesNotContain("secret.internal.example", networkEx.Message, StringComparison.Ordinal);

        XmlCatalog mappedMissingCatalog = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/iso20022/missing-file.xsd" uri="schemas/does-not-exist.xsd"/>
            </catalog>
            """);
        XmlCatalogException mappedMissingEx = Assert.Throws<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                mappedMissingCatalog,
                _ => null,
                "http://example.invalid/iso20022/missing-file.xsd",
                catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));
        Assert.Equal(XmlCatalogFailureKind.ResourceNotFound, mappedMissingEx.FailureKind);
        Assert.Null(mappedMissingEx.CatalogUri);
        Assert.DoesNotContain("missing-file.xsd", mappedMissingEx.Message, StringComparison.Ordinal);

        string tempRoot = CreateTempDirectory("privacy");
        try
        {
            WriteSchemaFixtureTree(tempRoot);
            XmlCatalogException dirEx = Assert.Throws<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(
                    tempRoot,
                    "urn:iso:std:iso:20022:tech:xsd:missing-dir.001.001.01",
                    catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));
            Assert.Equal(XmlCatalogFailureKind.ResourceNotFound, dirEx.FailureKind);
            Assert.Null(dirEx.CatalogUri);
            Assert.DoesNotContain(tempRoot, dirEx.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("missing-dir", dirEx.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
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

        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                key => string.Equals(key, "broken.xsd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(brokenXsd) : null,
                "urn:broken"));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, ex.ErrorCode);

        XmlSchemaException privateEx = Assert.Throws<XmlSchemaException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                key => string.Equals(key, "broken.xsd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(brokenXsd) : null,
                "urn:broken",
                catalogOptions: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, privateEx.ErrorCode);
        Assert.Null(privateEx.SchemaUri);
    }

    [Fact]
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
        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                key => virtualFiles.TryGetValue(key, out byte[]? bytes) ? (ReadOnlyMemory<byte>?)bytes : null,
                EnvelopeRootUri,
                schemaOptions: callerOptions));

        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, ex.ErrorCode);
        Assert.Same(sentinelResolver, callerOptions.Resolver);
    }

    [Fact]
    public void CompileFromCatalog_validates_required_arguments()
    {
        Assert.Throws<ArgumentNullException>(() => Iso20022CatalogSchemaCompiler.CompileFromCatalog(null!, "/tmp", EnvelopeRootUri));
        Assert.Throws<ArgumentNullException>(() => Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(null!, _ => null, EnvelopeRootUri));
        Assert.Throws<ArgumentNullException>(() => Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(XmlCatalog.Empty, null!, EnvelopeRootUri));
        Assert.Throws<ArgumentException>(() => Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory(string.Empty, EnvelopeRootUri));
        Assert.Throws<ArgumentException>(() => Iso20022CatalogSchemaCompiler.CompileFromCatalogDirectory("/tmp", "   "));
        Assert.Throws<ArgumentException>(() => Iso20022CatalogSchemaCompiler.CompileFromCatalog(XmlCatalog.Empty, "/tmp", "   "));
        Assert.Throws<ArgumentException>(() => Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(XmlCatalog.Empty, _ => null, "   "));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        Assert.Equal(1, envelopeFetchCount);

        Iso20022EnvelopeValidationResult ok = Iso20022EnvelopeReader.ValidateEnvelope(
            BuildEnvelopeBytes(),
            new Iso20022EnvelopeValidationOptions { CompiledSchema = compiled });
        Assert.True(ok.IsValid);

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
            XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                    catalog,
                    key => Provider(key),
                    missingUri,
                    catalogOptions: options));
            Assert.Equal(XmlCatalogFailureKind.ResourceNotFound, ex.FailureKind);
            if (privacySafe)
            {
                Assert.Null(ex.CatalogUri);
                Assert.DoesNotContain(missingUri, ex.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("does-not-exist", ex.Message, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal(missingUri, ex.CatalogUri);
                Assert.Contains("Catalog-mapped resource", ex.Message, StringComparison.Ordinal);
                Assert.Contains(missingUri, ex.Message, StringComparison.Ordinal);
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
            XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                    catalog,
                    key => Provider(key),
                    unmappedUri,
                    catalogOptions: options));
            Assert.Equal(XmlCatalogFailureKind.NetworkSchemeProhibited, ex.FailureKind);
            if (privacySafe)
            {
                Assert.Null(ex.CatalogUri);
                Assert.DoesNotContain(unmappedUri, ex.Message, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal(unmappedUri, ex.CatalogUri);
                Assert.Contains(unmappedUri, ex.Message, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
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
        XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
            Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
                catalog,
                key =>
                {
                    requestedKeys.Add(key);
                    return virtualFiles.TryGetValue(key, out ReadOnlyMemory<byte> bytes) ? (ReadOnlyMemory<byte>?)bytes : null;
                },
                EnvelopeRootUri));

        Assert.Equal(XmlCatalogFailureKind.ResourceNotFound, ex.FailureKind);
        Assert.Equal(EnvelopeRootUri, ex.CatalogUri);
        Assert.Contains("Catalog-mapped resource", ex.Message, StringComparison.Ordinal);
        Assert.Equal(["schemas/missing-uri-target.xsd"], requestedKeys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
            Assert.True(Iso20022EnvelopeReader.ValidateEnvelope(
                BuildEnvelopeBytes(),
                new Iso20022EnvelopeValidationOptions { CompiledSchema = compiled }).IsValid);

            XmlCatalogException mappedHttpEx = Assert.Throws<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalog(
                    root,
                    tempRoot,
                    "http://example.invalid/iso20022/missing-fs.xsd",
                    catalogOptions: options));
            Assert.Equal(XmlCatalogFailureKind.ResourceNotFound, mappedHttpEx.FailureKind);
            Assert.DoesNotContain(tempRoot, mappedHttpEx.Message, StringComparison.Ordinal);

            XmlCatalogException mappedUrnEx = Assert.Throws<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalog(
                    root,
                    tempRoot,
                    "urn:iso:std:iso:20022:tech:xsd:missing-fs.001.001.01",
                    catalogOptions: options));
            Assert.Equal(XmlCatalogFailureKind.ResourceNotFound, mappedUrnEx.FailureKind);
            Assert.DoesNotContain(tempRoot, mappedUrnEx.Message, StringComparison.Ordinal);

            XmlCatalogException unmappedEx = Assert.Throws<XmlCatalogException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalog(
                    root,
                    tempRoot,
                    "http://unmapped.invalid/missing.xsd",
                    catalogOptions: options));
            Assert.Equal(XmlCatalogFailureKind.NetworkSchemeProhibited, unmappedEx.FailureKind);

            XmlSchemaException brokenEx = Assert.Throws<XmlSchemaException>(() =>
                Iso20022CatalogSchemaCompiler.CompileFromCatalog(
                    root,
                    tempRoot,
                    "http://next.invalid/broken-fs.xsd",
                    catalogOptions: options));
            Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, brokenEx.ErrorCode);

            if (privacySafe)
            {
                Assert.Null(mappedHttpEx.CatalogUri);
                Assert.DoesNotContain("missing-fs.xsd", mappedHttpEx.Message, StringComparison.Ordinal);
                Assert.Null(mappedUrnEx.CatalogUri);
                Assert.DoesNotContain("missing-fs.001.001.01", mappedUrnEx.Message, StringComparison.Ordinal);
                Assert.Null(unmappedEx.CatalogUri);
                Assert.DoesNotContain("unmapped.invalid", unmappedEx.Message, StringComparison.Ordinal);
                Assert.Null(brokenEx.SchemaUri);
                Assert.DoesNotContain(tempRoot, brokenEx.Message, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal("http://example.invalid/iso20022/missing-fs.xsd", mappedHttpEx.CatalogUri);
                Assert.Contains("Catalog-mapped resource", mappedHttpEx.Message, StringComparison.Ordinal);
                Assert.Equal("urn:iso:std:iso:20022:tech:xsd:missing-fs.001.001.01", mappedUrnEx.CatalogUri);
                Assert.Equal("http://unmapped.invalid/missing.xsd", unmappedEx.CatalogUri);
                Assert.Equal("http://next.invalid/broken-fs.xsd", brokenEx.SchemaUri);
            }
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }
}
