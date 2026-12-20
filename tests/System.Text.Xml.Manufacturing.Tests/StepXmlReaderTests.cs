using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Xml.Manufacturing;
using System.Text.Xml.Packaging.Zip;
using Xunit;

namespace SystemTextXml.Manufacturing.Tests;

public sealed class StepXmlReaderTests
{
    [Fact]
    public void ReadStpx_spills_to_disk_resolves_entities_and_deletes_spill_files_on_dispose()
    {
        string spillDir = Path.Combine(Path.GetTempPath(), "stx-step-spill-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            var sb = new StringBuilder();
            sb.Append("<uos xmlns=\"urn:example:step-xml-synthetic\">");
            sb.Append("<header><name>wing-rib</name><author>eng</author><unknownExt><nested>skip</nested></unknownExt><organization>Aero</organization></header>");
            sb.Append("<data>");
            for (int i = 1; i <= 50; i++)
            {
                string nextRef = i < 50 ? $"<child ref=\"id{i + 1}\"/>" : string.Empty;
                sb.Append(CultureInfo.InvariantCulture, $"<product id=\"id{i}\">{nextRef}</product>");
            }

            sb.Append("</data></uos>");
            byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());

            using (var ms = new MemoryStream(utf8))
            using (StepXmlIndex index = StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions
            {
                InMemoryRefThreshold = 10,
                SpillDirectory = spillDir,
            }))
            {
                Assert.Equal(50, index.EntityCount);
                Assert.Equal(49, index.ReferenceCount);
                Assert.Equal("urn:example:step-xml-synthetic", index.UosNamespaceUri);
                Assert.NotNull(index.Header);
                Assert.Equal("wing-rib", index.Header!.Name);
                Assert.Equal("Aero", index.Header.Organization);
                Assert.True(index.HasSpilled);
                Assert.True(index.SpillBytesWritten > 0);
                Assert.True(index.SpillFileCount > 0);
                Assert.NotEmpty(Directory.EnumerateFileSystemEntries(spillDir));

                Assert.True(index.TryGetEntity("id1", out StepEntityInfo? first));
                Assert.Equal("product", first!.EntityType);
                Assert.Single(first.References);
                Assert.Equal("id2", first.References[0]);
                Assert.True(index.TryGetEntity("id50", out StepEntityInfo? last));
                Assert.Empty(last!.References);

                StepGraphTraversalResult traversal = index.TraverseReferences("id1", maxDepth: 64, maxVisits: 100);
                Assert.Equal(50, traversal.NodesVisited);
                Assert.Equal(49, traversal.EdgesTraversed);
                Assert.Equal(49, traversal.MaxDepthReached);
            }

            // Deterministic spill cleanup verified on Dispose()!
            Assert.Empty(Directory.EnumerateFileSystemEntries(spillDir));
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }
    }

    [Fact]
    public void ReadStpx_supports_part28_direct_children_and_rejects_duplicates_cycles_and_diamonds()
    {
        // Duplicate ID across spilled buckets
        string spillDir = Path.Combine(Path.GetTempPath(), "stx-step-dup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            const string dupXml = """
                <uos>
                  <part id="p1"/><part id="p2"/><part id="p3"/><part id="p4"/><part id="p1"/>
                </uos>
                """;
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(dupXml));
            ManufacturingException dupEx = Assert.Throws<ManufacturingException>(() =>
                StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions { InMemoryRefThreshold = 2, SpillDirectory = spillDir }));
            Assert.Equal(ManufacturingFailureKind.DuplicateElement, dupEx.FailureKind);
            Assert.DoesNotContain(spillDir, dupEx.Message, StringComparison.Ordinal);
            Assert.Null(dupEx.InnerException);
            Assert.Empty(Directory.EnumerateFileSystemEntries(spillDir));
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }

        // Cycle detection
        const string cycleXml = "<uos><node id=\"a\"><r ref=\"b\"/></node><node id=\"b\"><r ref=\"a\"/></node></uos>";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(cycleXml)))
        using (StepXmlIndex idx = StepXmlReader.ReadStpx(ms))
        {
            ManufacturingException cycleEx = Assert.Throws<ManufacturingException>(() => idx.TraverseReferences("a"));
            Assert.Equal(ManufacturingFailureKind.CyclicReferenceDetected, cycleEx.FailureKind);
        }

        // Diamond-DAG visit amplification guard (2^14 paths through 15 layers)
        var diamond = new StringBuilder("<uos>");
        for (int i = 0; i < 14; i++)
            diamond.Append(CultureInfo.InvariantCulture, $"<n id=\"L{i}A\"><r ref=\"L{i + 1}A\"/><r ref=\"L{i + 1}B\"/></n><n id=\"L{i}B\"><r ref=\"L{i + 1}A\"/><r ref=\"L{i + 1}B\"/></n>");
        diamond.Append("<n id=\"L14A\"/><n id=\"L14B\"/></uos>");
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(diamond.ToString())))
        using (StepXmlIndex idx = StepXmlReader.ReadStpx(ms))
        {
            ManufacturingException ampEx = Assert.Throws<ManufacturingException>(() => idx.TraverseReferences("L0A", maxDepth: 32, maxVisits: 200));
            Assert.Equal(ManufacturingFailureKind.GraphAmplificationLimitExceeded, ampEx.FailureKind);
        }

        // Depth cap
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<uos><n id=\"a\"><r ref=\"b\"/></n><n id=\"b\"><r ref=\"c\"/></n><n id=\"c\"/></uos>")))
        using (StepXmlIndex idx = StepXmlReader.ReadStpx(ms))
        {
            ManufacturingException depthEx = Assert.Throws<ManufacturingException>(() => idx.TraverseReferences("a", maxDepth: 1));
            Assert.Equal(ManufacturingFailureKind.GraphAmplificationLimitExceeded, depthEx.FailureKind);
        }

        // DTD/XXE refused with privacy-safe message
        const string secretUrl = "https://evil.example.invalid/itar.dtd";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes($"<!DOCTYPE uos SYSTEM \"{secretUrl}\"><uos/>")))
        {
            ManufacturingException dtdEx = Assert.Throws<ManufacturingException>(() => StepXmlReader.ReadStpx(ms));
            Assert.Equal(ManufacturingFailureKind.DtdProhibited, dtdEx.FailureKind);
            Assert.DoesNotContain(secretUrl, dtdEx.Message, StringComparison.Ordinal);
            Assert.Null(dtdEx.InnerException);
        }
    }

    [Fact]
    public void ReadStpxz_reads_valid_archive_and_rejects_zip_bomb_zip_slip_duplicate_and_multiple_entries()
    {
        // Valid .stpxz
        using (var okStream = new MemoryStream())
        {
            using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(okStream, leaveOpen: true))
                w.AddEntry("model.stpx", Encoding.UTF8.GetBytes("<uos><part id=\"p1\"/></uos>"));
            okStream.Position = 0;
            using StepXmlIndex idx = StepXmlReader.ReadStpxz(okStream);
            Assert.Equal(1, idx.EntityCount);
            Assert.True(idx.TryGetEntity("p1", out _));
        }

        // ZIP bomb (compression ratio exceeded)
        using (var bombStream = new MemoryStream())
        {
            using (var zip = new ZipArchive(bombStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                ZipArchiveEntry e = zip.CreateEntry("bomb.stpx", CompressionLevel.SmallestSize);
                using Stream es = e.Open();
                byte[] zeros = new byte[1024 * 1024];
                es.Write(zeros, 0, zeros.Length);
            }

            bombStream.Position = 0;
            ManufacturingException bombEx = Assert.Throws<ManufacturingException>(() =>
                StepXmlReader.ReadStpxz(bombStream, new StepXmlReaderOptions
                {
                    ZipLimits = new XmlZipPackageLimits { MaxCompressionRatio = 5.0, MaxEntryBytes = 2 * 1024 * 1024, MaxTotalBytes = 4 * 1024 * 1024 },
                }));
            Assert.Equal(ManufacturingFailureKind.InvalidPackage, bombEx.FailureKind);
            Assert.Null(bombEx.InnerException);
        }

        // Zip-slip entry rejected
        using (var slipStream = new MemoryStream())
        {
            using (var zip = new ZipArchive(slipStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                ZipArchiveEntry e = zip.CreateEntry("../escape_itar.stpx");
                using Stream es = e.Open();
                es.Write("<uos/>"u8);
            }

            slipStream.Position = 0;
            ManufacturingException slipEx = Assert.Throws<ManufacturingException>(() => StepXmlReader.ReadStpxz(slipStream));
            Assert.Equal(ManufacturingFailureKind.InvalidPackage, slipEx.FailureKind);
            Assert.DoesNotContain("escape_itar", slipEx.Message, StringComparison.Ordinal);
            Assert.Null(slipEx.InnerException);
        }

        // Duplicate entry rejected
        using (var dupEntryStream = new MemoryStream())
        {
            using (var zip = new ZipArchive(dupEntryStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (Stream s1 = zip.CreateEntry("model.stpx").Open()) s1.Write("<uos/>"u8);
                using (Stream s2 = zip.CreateEntry("model.stpx").Open()) s2.Write("<uos/>"u8);
            }

            dupEntryStream.Position = 0;
            ManufacturingException dupEx = Assert.Throws<ManufacturingException>(() => StepXmlReader.ReadStpxz(dupEntryStream));
            Assert.Equal(ManufacturingFailureKind.InvalidPackage, dupEx.FailureKind);
        }

        // Multiple .stpx entries rejected
        using (var multiStream = new MemoryStream())
        {
            using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(multiStream, leaveOpen: true))
            {
                w.AddEntry("a.stpx", "<uos/>"u8);
                w.AddEntry("b.stpx", "<uos/>"u8);
            }

            multiStream.Position = 0;
            ManufacturingException multiEx = Assert.Throws<ManufacturingException>(() => StepXmlReader.ReadStpxz(multiStream));
            Assert.Equal(ManufacturingFailureKind.DuplicateElement, multiEx.FailureKind);
        }
    }

    [Fact]
    public void ReadStpx_prefixed_uos_duplicate_data_header_empty_id_ref_cap_and_spill_dir_guards()
    {
        // Prefixed root <s:uos xmlns:s="..."> captures UosNamespaceUri
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<s:uos xmlns:s=\"urn:example:ap242\"><s:header><s:name>p</s:name></s:header><s:data><s:part id=\"x1\"/></s:data></s:uos>")))
        using (StepXmlIndex idx = StepXmlReader.ReadStpx(ms))
        {
            Assert.Equal("urn:example:ap242", idx.UosNamespaceUri);
            Assert.Equal(1, idx.EntityCount);
        }

        // Duplicate <data> rejected
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<uos><data><part id=\"a\"/></data><data><part id=\"b\"/></data></uos>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => StepXmlReader.ReadStpx(ms));
            Assert.Equal(ManufacturingFailureKind.DuplicateElement, ex.FailureKind);
        }

        // Duplicate header field rejected
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<uos><header><name>a</name><name>b</name></header></uos>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => StepXmlReader.ReadStpx(ms));
            Assert.Equal(ManufacturingFailureKind.DuplicateElement, ex.FailureKind);
        }

        // Empty id="" rejected
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<uos><part id=\"\"/></uos>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => StepXmlReader.ReadStpx(ms));
            Assert.Equal(ManufacturingFailureKind.MissingRequiredContent, ex.FailureKind);
        }

        // Per-entity ref cap enforced
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<uos><part id=\"p\"><r ref=\"a\"/><r ref=\"b\"/><r ref=\"c\"/></part></uos>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions { MaxReferencesPerEntity = 2 }));
            Assert.Equal(ManufacturingFailureKind.LimitExceeded, ex.FailureKind);
        }

        // Spill directory traversal (sym/../other) and symlink ancestor rejected BEFORE Path.GetFullPath
        string tempRoot = Path.Combine(Path.GetTempPath(), "stx-spill-guard-" + Guid.NewGuid().ToString("N"));
        string realDir = Path.Combine(tempRoot, "real");
        string symDir = Path.Combine(tempRoot, "sym");
        Directory.CreateDirectory(realDir);
        try
        {
            string travSpill = Path.Combine(symDir, "..", "other");
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<uos><p id=\"1\"/><p id=\"2\"/><p id=\"3\"/></uos>")))
            {
                ManufacturingException ex = Assert.Throws<ManufacturingException>(() =>
                    StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions { InMemoryRefThreshold = 1, SpillDirectory = travSpill }));
                Assert.Equal(ManufacturingFailureKind.PathTraversalBlocked, ex.FailureKind);
                Assert.DoesNotContain(tempRoot, ex.Message, StringComparison.Ordinal);
                Assert.Null(ex.InnerException);
            }

            bool symCreated = false;
            try
            {
                Directory.CreateSymbolicLink(symDir, realDir);
                symCreated = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // Skip symlink ancestor check on restricted OS configurations.
            }

            if (symCreated)
            {
                string childUnderSym = Path.Combine(symDir, "nested");
                using var ms = new MemoryStream(Encoding.UTF8.GetBytes("<uos><p id=\"1\"/><p id=\"2\"/><p id=\"3\"/></uos>"));
                ManufacturingException ex = Assert.Throws<ManufacturingException>(() =>
                    StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions { InMemoryRefThreshold = 1, SpillDirectory = childUnderSym }));
                Assert.Equal(ManufacturingFailureKind.PathTraversalBlocked, ex.FailureKind);
                Assert.DoesNotContain(tempRoot, ex.Message, StringComparison.Ordinal);
                Assert.Null(ex.InnerException);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
