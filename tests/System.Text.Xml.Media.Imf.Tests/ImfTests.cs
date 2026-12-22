using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Media.Imf;
using Xunit;

namespace SystemTextXml.Media.Imf.Tests;

public sealed class ImfTests
{
    [Fact]
    public void ImfPackageReader_LoadsVolindexAssetMapPklCplOpl_AndVerifiesFixity()
    {
        string root = CreateTempDir();
        try
        {
            byte[] mxfBytes = new byte[128 * 1024];
            RandomNumberGenerator.Fill(mxfBytes);
            string mxfPath = Path.Combine(root, "video.mxf");
            File.WriteAllBytes(mxfPath, mxfBytes);
            string sha256B64 = Convert.ToBase64String(SHA256.HashData(mxfBytes));

            File.WriteAllText(Path.Combine(root, "VOLINDEX.xml"), """
                <VolumeIndex xmlns="http://www.smpte-ra.org/schemas/429-9/2007/AM">
                  <Index>1</Index>
                </VolumeIndex>
                """);

            File.WriteAllText(Path.Combine(root, "PKL_1.xml"), $"""
                <PackingList xmlns="http://www.smpte-ra.org/schemas/2067-2/2020/PKL">
                  <Id>urn:uuid:11111111-1111-1111-1111-111111111111</Id>
                  <IssueDate>2026-01-01T00:00:00Z</IssueDate>
                  <Issuer>STX Test</Issuer>
                  <Creator>STX</Creator>
                  <AssetList>
                    <Asset>
                      <Id>urn:uuid:22222222-2222-2222-2222-222222222222</Id>
                      <Hash>{sha256B64}</Hash>
                      <HashAlgorithm Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                      <Size>{mxfBytes.Length}</Size>
                      <Type>application/mxf</Type>
                      <OriginalFileName>video.mxf</OriginalFileName>
                    </Asset>
                  </AssetList>
                </PackingList>
                """);

            File.WriteAllText(Path.Combine(root, "CPL_1.xml"), """
                <CompositionPlaylist xmlns="http://www.smpte-ra.org/schemas/2067-3/2016">
                  <Id>urn:uuid:33333333-3333-3333-3333-333333333333</Id>
                  <IssueDate>2026-01-01T00:00:00Z</IssueDate>
                  <Issuer>STX Test</Issuer>
                  <Creator>STX</Creator>
                  <ContentTitle>Synthetic IMF</ContentTitle>
                  <EditRate>24 1</EditRate>
                  <SegmentList>
                    <Segment>
                      <Id>urn:uuid:44444444-4444-4444-4444-444444444444</Id>
                      <SequenceList>
                        <MainImageSequence>
                          <TrackId>urn:uuid:55555555-5555-5555-5555-555555555555</TrackId>
                          <ResourceList>
                            <Resource>
                              <Id>urn:uuid:66666666-6666-6666-6666-666666666666</Id>
                              <TrackFileId>urn:uuid:22222222-2222-2222-2222-222222222222</TrackFileId>
                              <IntrinsicDuration>240</IntrinsicDuration>
                              <EntryPoint>0</EntryPoint>
                              <SourceDuration>240</SourceDuration>
                            </Resource>
                          </ResourceList>
                        </MainImageSequence>
                      </SequenceList>
                    </Segment>
                  </SegmentList>
                </CompositionPlaylist>
                """);

            File.WriteAllText(Path.Combine(root, "OPL_1.xml"), """
                <OutputProfileList xmlns="http://www.smpte-ra.org/schemas/2067-100/2014">
                  <Id>urn:uuid:77777777-7777-7777-7777-777777777777</Id>
                  <CompositionPlaylistId>urn:uuid:33333333-3333-3333-3333-333333333333</CompositionPlaylistId>
                  <Issuer>STX Test</Issuer>
                  <Creator>STX</Creator>
                  <MacroList>
                    <Macro type="Scale"><Name>HDScale</Name><TargetHeight>1080</TargetHeight></Macro>
                  </MacroList>
                </OutputProfileList>
                """);

            File.WriteAllText(Path.Combine(root, "ASSETMAP.xml"), """
                <AssetMap xmlns="http://www.smpte-ra.org/schemas/429-9/2007/AM">
                  <Id>urn:uuid:00000000-0000-0000-0000-000000000000</Id>
                  <Creator>STX</Creator>
                  <VolumeCount>1</VolumeCount>
                  <Issuer>STX Test</Issuer>
                  <AssetList>
                    <Asset><Id>urn:uuid:11111111-1111-1111-1111-111111111111</Id><PackingList>true</PackingList><ChunkList><Chunk><Path>PKL_1.xml</Path></Chunk></ChunkList></Asset>
                    <Asset><Id>urn:uuid:22222222-2222-2222-2222-222222222222</Id><ChunkList><Chunk><Path>video.mxf</Path></Chunk></ChunkList></Asset>
                    <Asset><Id>urn:uuid:33333333-3333-3333-3333-333333333333</Id><ChunkList><Chunk><Path>CPL_1.xml</Path></Chunk></ChunkList></Asset>
                    <Asset><Id>urn:uuid:77777777-7777-7777-7777-777777777777</Id><ChunkList><Chunk><Path>OPL_1.xml</Path></Chunk></ChunkList></Asset>
                  </AssetList>
                </AssetMap>
                """);

            ImfPackage pkg = ImfPackageReader.ReadPackage(root);
            Assert.Equal(1, pkg.VolumeIndex.Index);
            Assert.Equal(4, pkg.AssetMap.Assets.Count);
            Assert.Single(pkg.PackingLists);
            Assert.Single(pkg.CompositionPlaylists);
            Assert.Equal("Synthetic IMF", pkg.CompositionPlaylists[0].ContentTitle);
            Assert.Single(pkg.OutputProfileLists);
            Assert.Equal("HDScale", pkg.OutputProfileLists[0].Macros[0].Name);

            ImfPackageVerificationReport report = ImfIntegrityVerifier.VerifyPackingList(root, pkg.AssetMap, pkg.PackingLists[0]);
            Assert.True(report.AllValid);
            Assert.False(report.UsedLegacyNonCryptographicHash);

            // Tamper file -> digest mismatch
            mxfBytes[0] ^= 0xFF;
            File.WriteAllBytes(mxfPath, mxfBytes);
            ImfPackageVerificationReport badReport = ImfIntegrityVerifier.VerifyPackingList(root, pkg.AssetMap, pkg.PackingLists[0]);
            Assert.False(badReport.AllValid);
            Assert.Equal("IMF_HASH_MISMATCH", badReport.Results[0].FailureReason);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ImfPackageReader_RejectsPathTraversalAndSymlinks()
    {
        string root = CreateTempDir();
        string outsideDir = CreateTempDir();
        try
        {
            string secretFile = Path.Combine(outsideDir, "secret.mxf");
            File.WriteAllText(secretFile, "secret");

            Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, "../secret.mxf"));
            Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, "sub/../../secret.mxf"));
            Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, "/etc/passwd"));
            Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, "a\\b.mxf"));
            Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, "file:///etc/passwd"));
            Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, "C:/secret.mxf"));

            // Symlink leaf file
            string linkPath = Path.Combine(root, "link.mxf");
            File.CreateSymbolicLink(linkPath, secretFile);
            Assert.Equal("IMF_SYMLINK_REJECTED",
                Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, "link.mxf")).ErrorCode);

            // Symlink intermediate directory
            string dirLink = Path.Combine(root, "linkeddir");
            Directory.CreateSymbolicLink(dirLink, outsideDir);
            Assert.Equal("IMF_SYMLINK_REJECTED",
                Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, "linkeddir/secret.mxf")).ErrorCode);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outsideDir, recursive: true);
        }
    }

    [Fact]
    public void ImfPackageReader_RejectsControlChars_Rfc3986Schemes_EncodedTraversal_AndAncestorSymlinks()
    {
        string tempParent = CreateTempDir();
        string root = Path.Combine(tempParent, "imp");
        string symRoot = Path.Combine(tempParent, "sym-imp");
        Directory.CreateDirectory(root);
        try
        {
            // All < 0x20 control characters and 0x7F rejected (not just '\0').
            foreach (string badCtrl in new[] { "a\0b.mxf", "a\tb.mxf", "a\rb.mxf", "a\nb.mxf", "a\u001fb.mxf", "a\u007fb.mxf" })
            {
                Assert.Equal("IMF_PATH_INVALID",
                    Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, badCtrl)).ErrorCode);
            }

            // RFC 3986 URI schemes rejected (not just "://" or "file:").
            foreach (string badScheme in new[] { "http:asset.mxf", "data:text/plain,x", "jar:file:///a.jar!/b.mxf", "ftp:a.mxf", "file:a.mxf" })
            {
                Assert.Equal("IMF_PATH_SCHEME_REJECTED",
                    Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, badScheme)).ErrorCode);
            }

            // Percent-encoded separators, traversal, and double-encoded forms rejected.
            foreach (string badEncoded in new[] { "a%2fb.mxf", "a%5cb.mxf", "%2e%2e/secret.mxf", "a%252fb.mxf" })
            {
                Assert.Equal("IMF_PATH_TRAVERSAL",
                    Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, badEncoded)).ErrorCode);
            }

            // Symlinked ancestor directory of root rejected (not just leaf root directory).
            Directory.CreateSymbolicLink(symRoot, root);
            string nestedUnderSym = Path.Combine(symRoot, "nested");
            Directory.CreateDirectory(nestedUnderSym);
            Assert.Equal("IMF_SYMLINK_REJECTED",
                Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(nestedUnderSym, "asset.mxf")).ErrorCode);
        }
        finally
        {
            Directory.Delete(tempParent, recursive: true);
        }
    }

    [Fact]
    public void ImfIntegrityVerifier_StreamsMultiMiBDummyAsset_WithConstantHeap_AndIsolatesLegacySha1()
    {
        const long sizeBytes = 32L * 1024 * 1024;
        using var dummy = new ZeroDummyStream(sizeBytes);

        // Warmup
        using (var w = new ZeroDummyStream(1024 * 1024))
            _ = ImfIntegrityVerifier.ComputeAssetDigest(w, ImfHashAlgorithm.Sha256);

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        ImfDigestResult result = ImfIntegrityVerifier.ComputeAssetDigest(dummy, ImfHashAlgorithm.Sha256, new ImfOptions { HashBufferBytes = 256 * 1024 });
        long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        Assert.Equal(sizeBytes, result.BytesHashed);
        Assert.Equal(32, result.Digest.Length);
        // O(1) heap: rented buffer is pooled, so allocation must be orders of magnitude smaller than 32 MiB.
        Assert.True(allocDelta < 1024 * 1024, $"Expected O(1) heap allocation (<1 MiB), observed {allocDelta} bytes.");

        // Legacy SHA-1 is strictly opt-in and isolated from default cryptographic checks.
        byte[] small = Encoding.UTF8.GetBytes("imf-legacy-bitrot-check");
#pragma warning disable CA5350 // Intentional test of isolated opt-in legacy non-cryptographic SHA-1 bit-rot check.
        string sha1B64 = Convert.ToBase64String(SHA1.HashData(small));
#pragma warning restore CA5350
        Assert.Throws<InvalidOperationException>(() =>
            ImfIntegrityVerifier.VerifyLegacySha1BitRotNonCryptographic(new MemoryStream(small), sha1B64, acknowledgeNonCryptographicUse: true));
        Assert.Throws<InvalidOperationException>(() =>
            ImfIntegrityVerifier.VerifyLegacySha1BitRotNonCryptographic(new MemoryStream(small), sha1B64, acknowledgeNonCryptographicUse: false, new ImfOptions { AllowLegacySha1BitRotCheck = true }));
        Assert.True(ImfIntegrityVerifier.VerifyLegacySha1BitRotNonCryptographic(
            new MemoryStream(small),
            sha1B64,
            acknowledgeNonCryptographicUse: true,
            new ImfOptions { AllowLegacySha1BitRotCheck = true }));
    }

    [Fact]
    public void SmpteSt4302TrustPolicy_VerifiesRsaSha256PklAndCpl_AndRejectsSha1AndEcdsa()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using RSA rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=stx-imf.example.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        var policy = new SmpteSt4302TrustPolicy([cert]);
        var creds = XmlSigningCredentials.FromCertificate(cert);

        byte[] pklXml = Encoding.UTF8.GetBytes("""
            <PackingList xmlns="http://www.smpte-ra.org/schemas/2067-2/2020/PKL">
              <Id>urn:uuid:aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa</Id>
              <Issuer>STX</Issuer>
              <Creator>STX</Creator>
              <AssetList/>
            </PackingList>
            """);
        byte[] signedPkl = XmlEnvelopedSignature.Sign(pklXml, XmlTargetSelector.ForWholeDocument(new XmlExpandedName("PackingList", "http://www.smpte-ra.org/schemas/2067-2/2020/PKL")), creds);

        using (ImfVerifiedDocument<ImfPackingList> verifiedPkl = SmpteSt4302TrustPolicy.VerifySignedPackingList(signedPkl, policy))
        {
            Assert.True(verifiedPkl.Document.HasXmlSignature);
            Assert.Equal("urn:uuid:aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", verifiedPkl.Document.Id);
            Assert.Equal(cert.GetCertHashString(HashAlgorithmName.SHA256), verifiedPkl.Selection.Signer.ThumbprintSha256);
        }

        byte[] cplXml = Encoding.UTF8.GetBytes("""
            <CompositionPlaylist xmlns="http://www.smpte-ra.org/schemas/2067-3/2016">
              <Id>urn:uuid:bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb</Id>
              <Issuer>STX</Issuer>
              <Creator>STX</Creator>
              <ContentTitle>Signed CPL</ContentTitle>
              <EditRate>24 1</EditRate>
              <SegmentList/>
            </CompositionPlaylist>
            """);
        byte[] signedCpl = XmlEnvelopedSignature.Sign(cplXml, XmlTargetSelector.ForWholeDocument(new XmlExpandedName("CompositionPlaylist", "http://www.smpte-ra.org/schemas/2067-3/2016")), creds);

        using (ImfVerifiedDocument<ImfCompositionPlaylist> verifiedCpl = SmpteSt4302TrustPolicy.VerifySignedCompositionPlaylist(signedCpl, policy))
        {
            Assert.Equal("Signed CPL", verifiedCpl.Document.ContentTitle);
        }

        // SHA-1 XMLDSig MUST fail closed.
        byte[] sha1Signed = Encoding.UTF8.GetBytes("""
            <PackingList xmlns="http://www.smpte-ra.org/schemas/2067-2/2020/PKL">
              <Id>urn:uuid:cccccccc-cccc-cccc-cccc-cccccccccccc</Id>
              <ds:Signature xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
                <ds:SignedInfo>
                  <ds:SignatureMethod Algorithm="http://www.w3.org/2000/09/xmldsig#rsa-sha1"/>
                  <ds:Reference URI=""><ds:DigestMethod Algorithm="http://www.w3.org/2000/09/xmldsig#sha1"/></ds:Reference>
                </ds:SignedInfo>
              </ds:Signature>
            </PackingList>
            """);
        XmlSecurityException sha1Ex = Assert.Throws<XmlSecurityException>(() => SmpteSt4302TrustPolicy.VerifySignedPackingList(sha1Signed, policy));
        Assert.Equal("IMF_ST4302_SHA1_XMLDSIG_REJECTED", sha1Ex.FailureCode);

        // ECDSA algorithm rejected by ST 430-2 RSA-SHA256+ trust policy.
        XmlTrustDecision ecDecision = policy.EvaluateSigner(cert, XmlSignatureAlgorithm.EcdsaSha256, 2048);
        Assert.False(ecDecision.IsTrusted);
        Assert.Equal("IMF_ST4302_ALGORITHM_REJECTED", ecDecision.DiagnosticCode);
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"stx-imf-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class ZeroDummyStream(long length) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => _position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = length - _position;
            if (remaining <= 0) return 0;
            int toRead = (int)Math.Min(count, remaining);
            buffer.AsSpan(offset, toRead).Clear();
            _position += toRead;
            return toRead;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void Regression_ExtensionElements_DanglingSymlink_PrefixConfusion_MultiChunk_AndDtd()
    {
        string root = CreateTempDir();
        string sibling = root + "2";
        Directory.CreateDirectory(sibling);
        try
        {
            // #2: Unknown extension elements inside AssetList must not truncate later PKL/ASSETMAP entries.
            byte[] pklXml = Encoding.UTF8.GetBytes("""
                <PackingList xmlns="http://www.smpte-ra.org/schemas/2067-2/2020/PKL">
                  <Id>urn:uuid:11111111-1111-1111-1111-111111111111</Id>
                  <AssetList>
                    <Asset><Id>urn:uuid:a1</Id><Hash>AAAA</Hash><Size>1</Size><Type>application/mxf</Type></Asset>
                    <VendorExt><Nested>ignore</Nested></VendorExt>
                    <Asset><Id>urn:uuid:a2</Id><Hash>BBBB</Hash><Size>2</Size><Type>application/mxf</Type></Asset>
                  </AssetList>
                </PackingList>
                """);
            ImfPackingList pkl = ImfPackageReader.ReadPackingList(pklXml);
            Assert.Equal(2, pkl.Assets.Count);
            Assert.Equal("urn:uuid:a2", pkl.Assets[1].Id);

            byte[] amXml = Encoding.UTF8.GetBytes("""
                <AssetMap xmlns="http://www.smpte-ra.org/schemas/429-9/2007/AM">
                  <Id>urn:uuid:00000000-0000-0000-0000-000000000000</Id>
                  <AssetList>
                    <Asset><Id>urn:uuid:a1</Id><ChunkList><Chunk><Path>c1.bin</Path></Chunk></ChunkList></Asset>
                    <Extension><Child/></Extension>
                    <Asset><Id>urn:uuid:a2</Id><ChunkList><Chunk><Path>c2.bin</Path></Chunk></ChunkList></Asset>
                  </AssetList>
                </AssetMap>
                """);
            ImfAssetMap am = ImfPackageReader.ReadAssetMap(amXml);
            Assert.Equal(2, am.Assets.Count);

            // #6 & #10: Dangling symlink rejected + sibling prefix confusion (/imp vs /imp2) rejected.
            string dangling = Path.Combine(root, "dangling.mxf");
            File.CreateSymbolicLink(dangling, Path.Combine(sibling, "does-not-exist.mxf"));
            Assert.Equal("IMF_SYMLINK_REJECTED",
                Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, "dangling.mxf")).ErrorCode);
            string siblingName = Path.GetFileName(sibling);
            Assert.Throws<ImfException>(() => ImfPackageReader.ResolveAssetPath(root, $"../{siblingName}/x.mxf"));

            // #7: Multi-chunk Offset/Length fixity hashing, malformed Base64, and SHA-1 size check.
            File.WriteAllBytes(Path.Combine(root, "chunk1.bin"), Encoding.ASCII.GetBytes("XXHELLO"));
            File.WriteAllBytes(Path.Combine(root, "chunk2.bin"), Encoding.ASCII.GetBytes("WORLDZZ"));
            byte[] expectedCombined = Encoding.ASCII.GetBytes("HELLOWORLD");
            string sha256B64 = Convert.ToBase64String(SHA256.HashData(expectedCombined));
            var multiMap = new ImfAssetMap("am", null, "c", 1, null, "i", [
                new ImfAssetEntry("multi", false, [new ImfChunk("chunk1.bin", 1, Offset: 2, Length: 5), new ImfChunk("chunk2.bin", 1, Offset: 0, Length: 5)]),
            ]);
            var multiPklAsset = new ImfPackingListAsset("multi", null, sha256B64, "http://www.w3.org/2001/04/xmlenc#sha256", 10, "application/octet-stream", null);
            ImfAssetVerificationResult multiOk = ImfIntegrityVerifier.VerifyPackingListAsset(root, multiMap, multiPklAsset);
            Assert.True(multiOk.IsValid);
            Assert.Equal(10, multiOk.BytesHashed);

            var badB64Asset = multiPklAsset with { HashBase64 = "!!!not-base64!!!" };
            Assert.Equal("IMF_INVALID_HASH_BASE64", ImfIntegrityVerifier.VerifyPackingListAsset(root, multiMap, badB64Asset).FailureReason);

#pragma warning disable CA5350 // Intentional test of legacy SHA-1 size check enforcement.
            string sha1B64 = Convert.ToBase64String(SHA1.HashData(expectedCombined));
#pragma warning restore CA5350
            var sha1WrongSize = new ImfPackingListAsset("multi", null, sha1B64, "http://www.w3.org/2000/09/xmldsig#sha1", 99, "application/octet-stream", null);
            ImfAssetVerificationResult sha1SizeRes = ImfIntegrityVerifier.VerifyPackingListAsset(root, multiMap, sha1WrongSize, new ImfOptions { AllowLegacySha1BitRotCheck = true });
            Assert.False(sha1SizeRes.IsValid);
            Assert.Equal("IMF_SIZE_MISMATCH", sha1SizeRes.FailureReason);

            // #9 & #10: DTD/XXE refused with ImfException (IMF_MALFORMED_XML).
            byte[] dtdXml = Encoding.UTF8.GetBytes("<!DOCTYPE PackingList [<!ENTITY e \"x\">]><PackingList/>");
            Assert.Equal("IMF_MALFORMED_XML", Assert.Throws<ImfException>(() => ImfPackageReader.ReadPackingList(dtdXml)).ErrorCode);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(sibling, recursive: true);
        }
    }

    [Fact]
    public void IssueDate_UsesStrictXsdRulesAndNormalizesToUtc()
    {
        var expectedUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 10, TimeSpan.Zero);
        foreach (string valid in new[]
        {
            "2026-01-01T00:00:10Z",
            "2026-01-01T02:00:10+02:00",
            "2026-01-01T00:00:10",
            " 2026-01-01T00:00:10Z ",
        })
        {
            byte[] xml = Encoding.UTF8.GetBytes($"<PackingList xmlns=\"http://www.smpte-ra.org/schemas/2067-2/2020/PKL\"><Id>urn:uuid:1</Id><IssueDate>{valid}</IssueDate><AssetList/></PackingList>");
            ImfPackingList pkl = ImfPackageReader.ReadPackingList(xml);
            Assert.Equal(expectedUtc, pkl.IssueDate);
            Assert.Equal(TimeSpan.Zero, pkl.IssueDate!.Value.Offset);
        }

        byte[] fracXml = Encoding.UTF8.GetBytes("<PackingList xmlns=\"http://www.smpte-ra.org/schemas/2067-2/2020/PKL\"><Id>urn:uuid:1</Id><IssueDate>2026-01-01T00:00:10.1234567Z</IssueDate><AssetList/></PackingList>");
        Assert.Equal(expectedUtc.AddTicks(1234567), ImfPackageReader.ReadPackingList(fracXml).IssueDate);

        // Zoneless boundary timestamps succeed deterministically regardless of host timezone.
        foreach ((string boundary, DateTimeOffset expectedBoundary) in new[]
        {
            ("0001-01-01T00:00:00", new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("9999-12-31T23:59:59", new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero)),
        })
        {
            byte[] xml = Encoding.UTF8.GetBytes($"<PackingList xmlns=\"http://www.smpte-ra.org/schemas/2067-2/2020/PKL\"><Id>urn:uuid:1</Id><IssueDate>{boundary}</IssueDate><AssetList/></PackingList>");
            ImfPackingList pkl = ImfPackageReader.ReadPackingList(xml);
            Assert.Equal(expectedBoundary, pkl.IssueDate);
            Assert.Equal(TimeSpan.Zero, pkl.IssueDate!.Value.Offset);
        }

        foreach (string bad in new[]
        {
            "2024/01/02 12:00:00",
            "Jan 2, 2024",
            "2024-01-02 12:00:00",
            "2024-01-02 12:00:00Z",
            "02/01/2024",
            "Mon, 02 Jan 2024 12:00:00 GMT",
            "\u00A02026-01-01T00:00:10Z",
            "2026-01-01T00:00:10Z\u00A0",
            "2026-01-01T00:00:10+00:60",
            "2026-01-01T00:00:10+12:99",
            "2026-01-01T00:00:10+14:01",
        })
        {
            byte[] xml = Encoding.UTF8.GetBytes($"<PackingList xmlns=\"http://www.smpte-ra.org/schemas/2067-2/2020/PKL\"><Id>urn:uuid:1</Id><IssueDate>{bad}</IssueDate><AssetList/></PackingList>");
            Assert.Null(ImfPackageReader.ReadPackingList(xml).IssueDate);
        }
    }

    [Fact]
    public void LegacySha1Annotations_And_StrictClassicalTrustPolicy()
    {
        MethodInfo legacyMethod = typeof(ImfIntegrityVerifier).GetMethod(nameof(ImfIntegrityVerifier.VerifyLegacySha1BitRotNonCryptographic), BindingFlags.Public | BindingFlags.Static)!;
        XmlAlgorithmLifecycleAttribute? methodAttr = legacyMethod.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>();
        Assert.NotNull(methodAttr);
        Assert.Equal(XmlCryptoLifecycleStage.Evicted, methodAttr!.Stage);
        Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, methodAttr.SecurityTier);

        PropertyInfo legacyProp = typeof(ImfOptions).GetProperty(nameof(ImfOptions.AllowLegacySha1BitRotCheck), BindingFlags.Public | BindingFlags.Instance)!;
        XmlAlgorithmLifecycleAttribute? propAttr = legacyProp.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>();
        Assert.NotNull(propAttr);
        Assert.Equal(XmlCryptoLifecycleStage.Evicted, propAttr!.Stage);
        Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, propAttr.SecurityTier);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        using RSA rsa2048 = RSA.Create(2048);
        var req2048 = new CertificateRequest("CN=imf-rsa2048", rsa2048, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req2048.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert2048 = req2048.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using RSA rsa3072 = RSA.Create(3072);
        var req3072 = new CertificateRequest("CN=imf-rsa3072", rsa3072, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        req3072.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert3072 = req3072.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        Assert.Throws<ArgumentOutOfRangeException>(() => SmpteSt4302TrustPolicy.CreateStrictClassical([cert3072], minimumRsaKeySizeBits: 2048));
        Assert.Throws<ArgumentOutOfRangeException>(() => SmpteSt4302TrustPolicy.CreateStrictClassical(new PinnedCertificateTrustPolicy([cert3072]), minimumRsaKeySizeBits: 2048));

        SmpteSt4302TrustPolicy strictCertPolicy = SmpteSt4302TrustPolicy.CreateStrictClassical([cert2048, cert3072]);
        Assert.Equal(3072, strictCertPolicy.MinimumRsaKeySizeBits);

        var capturingInner = new CapturingTrustPolicy();
        SmpteSt4302TrustPolicy strictWrapped = SmpteSt4302TrustPolicy.CreateStrictClassical(capturingInner);
        Assert.Equal(3072, strictWrapped.MinimumRsaKeySizeBits);

        // Verify StrictClassical forwards P-384/P-521 only (no P-256) and 3072 minimum RSA bits.
        var evalCtx = new XmlSignerEvaluationContext(
            cert3072,
            XmlSecurityAlgorithmUris.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlKeyConstraintPolicy.Default,
            XmlCryptoProviderSet.Empty);
        Assert.True(strictWrapped.EvaluateSigner(evalCtx).IsTrusted);
        Assert.NotNull(capturingInner.LastConstraints);
        Assert.Equal(3072, capturingInner.LastConstraints!.MinimumRsaKeySizeBits);
        Assert.False(capturingInner.LastConstraints.IsEcCurveAllowed(XmlEcCurve.NistP256));
        Assert.True(capturingInner.LastConstraints.IsEcCurveAllowed(XmlEcCurve.NistP384));

        // P-256-only constraint intersection fails closed.
        var p256OnlyCtx = new XmlSignerEvaluationContext(
            cert3072,
            XmlSecurityAlgorithmUris.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha384,
            new XmlKeyConstraintPolicy(3072, [XmlEcCurve.NistP256]),
            XmlCryptoProviderSet.Empty);
        XmlTrustDecision curveReject = strictWrapped.EvaluateSigner(p256OnlyCtx);
        Assert.False(curveReject.IsTrusted);
        Assert.Equal("IMF_ST4302_KEY_CURVE_MISMATCH", curveReject.DiagnosticCode);

        // RSA-2048 rejected by VerifySignedPackingList under CreateStrictClassical.
        byte[] pklXml = Encoding.UTF8.GetBytes("""
            <PackingList xmlns="http://www.smpte-ra.org/schemas/2067-2/2020/PKL">
              <Id>urn:uuid:dddddddd-dddd-dddd-dddd-dddddddddddd</Id>
              <Issuer>STX</Issuer>
              <Creator>STX</Creator>
              <AssetList/>
            </PackingList>
            """);
        var pklTarget = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("PackingList", "http://www.smpte-ra.org/schemas/2067-2/2020/PKL"));
        byte[] signed2048 = XmlEnvelopedSignature.Sign(pklXml, pklTarget, XmlSigningCredentials.FromCertificate(cert2048));
        Assert.Throws<XmlSecurityException>(() => SmpteSt4302TrustPolicy.VerifySignedPackingList(signed2048, strictCertPolicy));

        byte[] signed3072 = XmlEnvelopedSignature.Sign(
            pklXml,
            pklTarget,
            XmlSigningCredentials.FromCertificate(cert3072),
            new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedRsaPssSha384ExcC14nV1 });
        using ImfVerifiedDocument<ImfPackingList> verified3072 = SmpteSt4302TrustPolicy.VerifySignedPackingList(
            signed3072,
            strictCertPolicy,
            new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 });
        Assert.True(verified3072.Document.HasXmlSignature);
    }

    private sealed class CapturingTrustPolicy : IXmlSignerTrustPolicy
    {
        public XmlKeyConstraintPolicy? LastConstraints { get; private set; }
        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint) => [];
        public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits) =>
            XmlTrustDecision.Untrusted("UNUSED");
        public XmlTrustDecision EvaluateSigner(XmlSignerEvaluationContext context)
        {
            LastConstraints = context.KeyConstraints;
            return XmlTrustDecision.Trusted(new XmlVerifiedSigner(
                context.VerifiedCertificate.Subject,
                "AABBCCDD",
                new DateTimeOffset(context.VerifiedCertificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
                new DateTimeOffset(context.VerifiedCertificate.NotAfter.ToUniversalTime(), TimeSpan.Zero)));
        }
    }
}
