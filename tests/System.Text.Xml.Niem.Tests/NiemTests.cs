using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Xml.Niem;
using System.Text.Xml.Packaging.Zip;
using System.Text.Xml.Schema;
using Xunit;

namespace SystemTextXml.Niem.Tests;

public sealed class NiemTests
{
    private const string CatalogXml = """
        <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
          <uri name="http://example.invalid/niem/types.xsd" uri="xsd/types.xsd"/>
        </catalog>
        """;

    private const string TypesXsd60 = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:ct="https://docs.oasis-open.org/niemopen/ns/specification/conformanceTargets/6.0/"
                   targetNamespace="http://example.invalid/niem/types/6.0/"
                   ct:conformanceTargets="https://docs.oasis-open.org/niemopen/ns/specification/NDR/6.0/#ExtensionSchemaDocument"
                   elementFormDefault="qualified">
          <xs:complexType name="CaseSummaryType">
            <xs:sequence>
              <xs:element name="CaseId" type="xs:string"/>
            </xs:sequence>
          </xs:complexType>
        </xs:schema>
        """;

    private const string ExchangeXsd60 = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:ct="https://docs.oasis-open.org/niemopen/ns/specification/conformanceTargets/6.0/"
                   xmlns:t="http://example.invalid/niem/types/6.0/"
                   targetNamespace="http://example.invalid/niem/exchange/6.0/"
                   ct:conformanceTargets="https://docs.oasis-open.org/niemopen/ns/specification/NDR/6.0/#ExtensionSchemaDocument"
                   elementFormDefault="qualified">
          <xs:import namespace="http://example.invalid/niem/types/6.0/" schemaLocation="http://example.invalid/niem/types.xsd"/>
          <xs:element name="CaseExchange" type="t:CaseSummaryType"/>
        </xs:schema>
        """;

    [Fact]
    public void CtasValidator_AcceptsValidNiem52And60_AndRejectsViolations()
    {
        NiemValidationResult ok60 = NiemConformanceTargetValidator.ValidateSchema(TypesXsd60, NiemVersion.Niem60);
        Assert.True(ok60.IsValid, string.Join("; ", ok60.Diagnostics));
        Assert.Equal(NiemVersion.Niem60, ok60.Version);

        const string valid52 = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                       xmlns:ct="http://release.niem.gov/niem/conformanceTargets/3.0/"
                       targetNamespace="http://example.invalid/niem/ext/5.2/"
                       ct:conformanceTargets="http://reference.niem.gov/niem/specification/naming-and-design-rules/5.0/#ExtensionSchemaDocument"
                       elementFormDefault="qualified">
              <xs:complexType name="PersonExtType"><xs:sequence/></xs:complexType>
            </xs:schema>
            """;
        Assert.True(NiemConformanceTargetValidator.ValidateSchema(valid52, NiemVersion.Niem52).IsValid);

        const string mismatch = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                       xmlns:ct="https://docs.oasis-open.org/niemopen/ns/specification/conformanceTargets/6.0/"
                       targetNamespace="http://example.invalid/niem/bad/"
                       ct:conformanceTargets="http://reference.niem.gov/niem/specification/naming-and-design-rules/5.0/#ExtensionSchemaDocument"
                       elementFormDefault="qualified">
              <xs:complexType name="BadName"><xs:all/></xs:complexType>
              <xs:element name="Inline"><xs:complexType><xs:sequence/></xs:complexType></xs:element>
              <xs:redefine schemaLocation="other.xsd"/>
            </xs:schema>
            """;
        NiemValidationResult bad = NiemConformanceTargetValidator.ValidateSchema(mismatch);
        Assert.False(bad.IsValid);
        Assert.Contains(bad.Diagnostics, d => string.Equals(d.Code, "CTAS-VERSION-MISMATCH", StringComparison.Ordinal));
        Assert.Contains(bad.Diagnostics, d => string.Equals(d.Code, "NDR-TYPE-SUFFIX", StringComparison.Ordinal));
        Assert.Contains(bad.Diagnostics, d => string.Equals(d.Code, "NDR-NO-XS-ALL", StringComparison.Ordinal));
        Assert.Contains(bad.Diagnostics, d => string.Equals(d.Code, "NDR-NO-ANON-TYPE", StringComparison.Ordinal));
        Assert.Contains(bad.Diagnostics, d => string.Equals(d.Code, "NDR-NO-REDEFINE", StringComparison.Ordinal));
    }

    [Fact]
    public void NiemIepdReader_OfflineZip_CompilesViaCatalogAndValidatesInstances()
    {
        using var zipStream = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(zipStream, leaveOpen: true))
        {
            writer.AddEntry("xml-catalog.xml", Encoding.UTF8.GetBytes(CatalogXml));
            writer.AddEntry("xsd/types.xsd", Encoding.UTF8.GetBytes(TypesXsd60));
            writer.AddEntry("xsd/exchange.xsd", Encoding.UTF8.GetBytes(ExchangeXsd60));
        }

        zipStream.Position = 0;
        NiemIepdPackage pkg = NiemIepdReader.ReadFromZip(zipStream);
        Assert.Equal(NiemVersion.Niem60, pkg.Version);
        Assert.True(pkg.ValidateAllSchemas(NiemVersion.Niem60).IsValid);

        const string validInstance = "<CaseExchange xmlns=\"http://example.invalid/niem/exchange/6.0/\"><CaseId xmlns=\"http://example.invalid/niem/types/6.0/\">CASE-1</CaseId></CaseExchange>";
        XmlSchemaValidationResult instOk = pkg.ValidateInstance("xsd/exchange.xsd", Encoding.UTF8.GetBytes(validInstance));
        Assert.True(instOk.IsValid, string.Join("; ", instOk.Diagnostics));

        const string badInstance = "<CaseExchange xmlns=\"http://example.invalid/niem/exchange/6.0/\"><Wrong/></CaseExchange>";
        Assert.False(pkg.ValidateInstance("xsd/exchange.xsd", Encoding.UTF8.GetBytes(badInstance)).IsValid);
    }

    [Fact]
    public void NiemIepdReader_Directory_ValidAndRejectsDanglingSymlinkAndSiblingEscape()
    {
        string tempParent = Path.Combine(Path.GetTempPath(), $"stx-niem-{Guid.NewGuid():N}");
        string iepdDir = Path.Combine(tempParent, "iepd");
        string siblingDir = Path.Combine(tempParent, "iepd2");
        Directory.CreateDirectory(Path.Combine(iepdDir, "xsd"));
        Directory.CreateDirectory(siblingDir);

        try
        {
            File.WriteAllText(Path.Combine(iepdDir, "xml-catalog.xml"), CatalogXml);
            File.WriteAllText(Path.Combine(iepdDir, "xsd", "types.xsd"), TypesXsd60);
            File.WriteAllText(Path.Combine(iepdDir, "xsd", "exchange.xsd"), ExchangeXsd60);
            File.WriteAllText(Path.Combine(siblingDir, "secret.xsd"), TypesXsd60);

            NiemIepdPackage pkg = NiemIepdReader.ReadFromDirectory(iepdDir);
            Assert.True(pkg.ValidateAllSchemas(NiemVersion.Niem60).IsValid);

            string dangling = Path.Combine(iepdDir, "xsd", "dangling.xsd");
            File.CreateSymbolicLink(dangling, Path.Combine(siblingDir, "does-not-exist.xsd"));
            Assert.Throws<UnauthorizedAccessException>(() => NiemIepdReader.ReadFromDirectory(iepdDir));
            File.Delete(dangling);

            string escape = Path.Combine(iepdDir, "xsd", "escape.xsd");
            File.CreateSymbolicLink(escape, Path.Combine(siblingDir, "secret.xsd"));
            Assert.Throws<UnauthorizedAccessException>(() => NiemIepdReader.ReadFromDirectory(iepdDir));
            File.Delete(escape);

            // Symlink ancestor directory and link/../real_dir collapse bypass attempts must be refused before GetFullPath.
            string symDir = Path.Combine(tempParent, "sym_iepd");
            Directory.CreateSymbolicLink(symDir, iepdDir);
            Assert.Throws<UnauthorizedAccessException>(() => NiemIepdReader.ReadFromDirectory(Path.Combine(symDir, "xsd")));
            Assert.Throws<UnauthorizedAccessException>(() => NiemIepdReader.ReadFromDirectory(Path.Combine(symDir, "..", "iepd")));

            // Ambiguous dual catalog files must be rejected.
            File.WriteAllText(Path.Combine(iepdDir, "catalog.xml"), CatalogXml);
            Assert.Throws<InvalidDataException>(() => NiemIepdReader.ReadFromDirectory(iepdDir));
        }
        finally
        {
            Directory.Delete(tempParent, recursive: true);
        }
    }

    [Fact]
    public void NiemIepdReader_ReadFromDirectory_FailsClosedOnVanishedEntriesAndDanglingSymlinks()
    {
        string tempParent = Path.Combine(Path.GetTempPath(), $"stx-niem-toctou-{Guid.NewGuid():N}");
        string iepdDir = Path.Combine(tempParent, "iepd");
        string subDir = Path.Combine(iepdDir, "xsd");
        string siblingDir = Path.Combine(tempParent, "iepd2");
        Directory.CreateDirectory(subDir);
        Directory.CreateDirectory(siblingDir);

        try
        {
            string catalogFile = Path.Combine(iepdDir, "xml-catalog.xml");
            string typesFile = Path.Combine(subDir, "types.xsd");
            string secretFile = Path.Combine(siblingDir, "secret.xsd");
            File.WriteAllText(catalogFile, CatalogXml);
            File.WriteAllText(typesFile, TypesXsd60);
            File.WriteAllText(secretFile, TypesXsd60);

            // Missing non-symlink root directory throws DirectoryNotFoundException.
            Assert.Throws<DirectoryNotFoundException>(() => NiemIepdReader.ReadFromDirectory(Path.Combine(tempParent, "missing-root")));

            // Dangling directory symlink inside the IEPD fails closed with UnauthorizedAccessException.
            string danglingDir = Path.Combine(iepdDir, "dangling-sub");
            Directory.CreateSymbolicLink(danglingDir, Path.Combine(siblingDir, "nonexistent-dir"));
            Assert.Throws<UnauthorizedAccessException>(() => NiemIepdReader.ReadFromDirectory(iepdDir));
            DeleteDirectorySymlink(danglingDir);

            // 1. Enumerated file vanishes before inspection -> fails closed with UnauthorizedAccessException.
            Assert.Throws<UnauthorizedAccessException>(() => InvokeReadFromDirectoryCore(
                iepdDir,
                beforeInspectEntry: fsi =>
                {
                    if (string.Equals(fsi.Name, "types.xsd", StringComparison.Ordinal) && File.Exists(typesFile))
                        File.Delete(typesFile);
                }));
            File.WriteAllText(typesFile, TypesXsd60);

            // 2. Enumerated file vanishes after inspection and right before open -> fails closed with UnauthorizedAccessException.
            Assert.Throws<UnauthorizedAccessException>(() => InvokeReadFromDirectoryCore(
                iepdDir,
                beforeOpenFile: path =>
                {
                    if (path.EndsWith("types.xsd", StringComparison.Ordinal) && File.Exists(typesFile))
                        File.Delete(typesFile);
                }));
            File.WriteAllText(typesFile, TypesXsd60);

            // 3. Enumerated file is swapped for a symlink before inspection -> fails closed with UnauthorizedAccessException.
            Assert.Throws<UnauthorizedAccessException>(() => InvokeReadFromDirectoryCore(
                iepdDir,
                beforeInspectEntry: fsi =>
                {
                    if (string.Equals(fsi.Name, "types.xsd", StringComparison.Ordinal) && File.Exists(typesFile))
                    {
                        File.Delete(typesFile);
                        File.CreateSymbolicLink(typesFile, secretFile);
                    }
                }));
            File.Delete(typesFile);
            File.WriteAllText(typesFile, TypesXsd60);

            // 4. Enumerated subdirectory vanishes before inspection -> fails closed with UnauthorizedAccessException.
            Assert.Throws<UnauthorizedAccessException>(() => InvokeReadFromDirectoryCore(
                iepdDir,
                beforeInspectEntry: fsi =>
                {
                    if (string.Equals(fsi.Name, "xsd", StringComparison.Ordinal) && Directory.Exists(subDir))
                        Directory.Delete(subDir, recursive: true);
                }));
            Directory.CreateDirectory(subDir);
            File.WriteAllText(typesFile, TypesXsd60);

            // 5. Queued subdirectory vanishes between enqueue and enumeration -> fails closed with UnauthorizedAccessException.
            Assert.Throws<UnauthorizedAccessException>(() => InvokeReadFromDirectoryCore(
                iepdDir,
                beforeEnumerateDirectory: dir =>
                {
                    if (string.Equals(dir.Name, "xsd", StringComparison.Ordinal) && Directory.Exists(subDir))
                        Directory.Delete(subDir, recursive: true);
                }));
            Directory.CreateDirectory(subDir);
            File.WriteAllText(typesFile, TypesXsd60);

            // 6. Queued subdirectory is swapped for a symlink between enqueue and enumeration -> fails closed with UnauthorizedAccessException.
            Assert.Throws<UnauthorizedAccessException>(() => InvokeReadFromDirectoryCore(
                iepdDir,
                beforeEnumerateDirectory: dir =>
                {
                    if (string.Equals(dir.Name, "xsd", StringComparison.Ordinal) && Directory.Exists(subDir))
                    {
                        Directory.Delete(subDir, recursive: true);
                        Directory.CreateSymbolicLink(subDir, siblingDir);
                    }
                }));
            DeleteDirectorySymlink(subDir);
            Directory.CreateDirectory(subDir);
            File.WriteAllText(typesFile, TypesXsd60);

            // Restored clean directory still loads successfully.
            NiemIepdPackage ok = NiemIepdReader.ReadFromDirectory(iepdDir);
            Assert.Single(ok.SchemaPaths);
        }
        finally
        {
            if (Directory.Exists(tempParent))
                Directory.Delete(tempParent, recursive: true);
        }
    }

    private static void DeleteDirectorySymlink(string path)
    {
        if (OperatingSystem.IsWindows())
            Directory.Delete(path);
        else
            File.Delete(path);
    }

    private static NiemIepdPackage InvokeReadFromDirectoryCore(
        string rootDirectory,
        NiemIepdOptions? options = null,
        Action<DirectoryInfo>? beforeEnumerateDirectory = null,
        Action<FileSystemInfo>? beforeInspectEntry = null,
        Action<string>? beforeOpenFile = null)
    {
        MethodInfo core = typeof(NiemIepdReader).GetMethod(
            "ReadFromDirectoryCore",
            BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("NiemIepdReader.ReadFromDirectoryCore was not found.");
        try
        {
            return (NiemIepdPackage)core.Invoke(null, [rootDirectory, options, beforeEnumerateDirectory, beforeInspectEntry, beforeOpenFile])!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    [Fact]
    public void NiemIepdReader_ZipRejectsTraversalAndBomb()
    {
        using var slipZip = new MemoryStream();
        using (var rawZip = new ZipArchive(slipZip, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry e = rawZip.CreateEntry("../escape.xsd");
            using Stream s = e.Open();
            s.Write("<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"/>"u8);
        }

        slipZip.Position = 0;
        Assert.ThrowsAny<Exception>(() => NiemIepdReader.ReadFromZip(slipZip));

        using var bombZip = new MemoryStream();
        using (var rawBomb = new ZipArchive(bombZip, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry e = rawBomb.CreateEntry("xsd/big.xsd", CompressionLevel.SmallestSize);
            using Stream s = e.Open();
            s.Write(new byte[256 * 1024]);
        }

        bombZip.Position = 0;
        Assert.ThrowsAny<Exception>(() => NiemIepdReader.ReadFromZip(bombZip, new NiemIepdOptions { MaxCompressionRatio = 5.0 }));
    }

    [Fact]
    public void Niem_RefusesDtdAndXxe()
    {
        const string xxe = "<!DOCTYPE schema [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\">&e;</xs:schema>";
        NiemValidationResult res = NiemConformanceTargetValidator.ValidateSchema(xxe);
        Assert.False(res.IsValid);
        Assert.Contains(res.Diagnostics, d => string.Equals(d.Code, "NIEM-DTD-PROHIBITED", StringComparison.Ordinal));
    }

    [Fact]
    public void NiemIepdPackage_CompileSchema_UsesSystemFallbackOnlyWhenUriNotMapped()
    {
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/niem/types.xsd" uri="xsd/types.xsd"/>
              <system systemId="http://example.invalid/niem/sys-only.xsd" uri="xsd/types.xsd"/>
              <uri name="http://example.invalid/niem/broken.xsd" uri="xsd/missing.xsd"/>
              <system systemId="http://example.invalid/niem/broken.xsd" uri="xsd/types.xsd"/>
            </catalog>
            """;

        using var zipStream = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(zipStream, leaveOpen: true))
        {
            writer.AddEntry("xml-catalog.xml", Encoding.UTF8.GetBytes(catalogXml));
            writer.AddEntry("xsd/types.xsd", Encoding.UTF8.GetBytes(TypesXsd60));
        }

        zipStream.Position = 0;
        NiemIepdPackage pkg = NiemIepdReader.ReadFromZip(zipStream);

        // NotMapped URI falls through to <system>
        XmlCompiledSchema sysSchema = pkg.CompileSchema("http://example.invalid/niem/sys-only.xsd");
        Assert.NotNull(sysSchema);

        // MappedNotFound URI fails closed without falling through to <system>
        Assert.Throws<FileNotFoundException>(() => pkg.CompileSchema("http://example.invalid/niem/broken.xsd"));
    }

    [Fact]
    public void NiemIepdReader_ReadFromDirectory_EnforcesExactMaxBytesBoundaryAndZeroByteAtCap()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "stx-niem-cap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] schemaBytes = Encoding.UTF8.GetBytes(TypesXsd60);
            File.WriteAllBytes(Path.Combine(tempDir, "types.xsd"), schemaBytes);
            File.WriteAllBytes(Path.Combine(tempDir, "empty.xml"), []);

            NiemIepdPackage exact = NiemIepdReader.ReadFromDirectory(tempDir, new NiemIepdOptions
            {
                MaxSchemaBytes = schemaBytes.Length,
                MaxTotalBytes = schemaBytes.Length,
            });
            Assert.Single(exact.SchemaPaths);
            Assert.Single(exact.SamplePaths);

            Assert.Throws<InvalidDataException>(() => NiemIepdReader.ReadFromDirectory(tempDir, new NiemIepdOptions
            {
                MaxSchemaBytes = schemaBytes.Length - 1,
                MaxTotalBytes = schemaBytes.Length,
            }));

            Assert.Throws<InvalidDataException>(() => NiemIepdReader.ReadFromDirectory(tempDir, new NiemIepdOptions
            {
                MaxSchemaBytes = schemaBytes.Length,
                MaxTotalBytes = schemaBytes.Length - 1,
            }));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
