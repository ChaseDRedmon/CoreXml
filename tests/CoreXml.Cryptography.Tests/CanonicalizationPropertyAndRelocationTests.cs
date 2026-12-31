using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

[TestFixture]
public sealed class CanonicalizationPropertyAndRelocationTests
{
    private static readonly XmlCanonicalizationAlgorithm[] AllSixAlgorithms =
    [
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments,
    ];

    private static readonly string[] PrefixPool = ["a", "b", "c", "p", "q", "\u03B1"];
    private static readonly string[] UriPool =
    [
        "urn:ns:alpha",
        "urn:ns:beta",
        "urn:ns:\uE000",
        "urn:ns:\U00010000",
        "urn:oasis:names:tc:SAML:2.0:assertion",
    ];

    private static readonly string[][] PrefixListProfiles =
    [
        [],
        ["#default"],
        ["a", "q"],
        ["#default", "p", "xml", "unbound"],
    ];

    [Test]
    public void StructuredNamespaceTrees_AllSixAlgorithms_IdempotencyInfosetAndCanonicalSyntaxInvariants()
    {
        var rng = new Random(Seed: 0x0C14_1506);

        for (int i = 0; i < 60; i++)
        {
            byte[] docUtf8 = GenerateStructuredTree(rng, maxDepth: rng.Next(2, 5));

            foreach (XmlCanonicalizationAlgorithm alg in AllSixAlgorithms)
            {
                bool isExclusive = alg is XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments
                    or XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments;
                bool includeComments = alg is XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments
                    or XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments
                    or XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments;

                string[][] profiles = isExclusive ? PrefixListProfiles : [[]];
                foreach (string[] prefixList in profiles)
                {
                    var opts = new XmlCanonicalizationOptions
                    {
                        Algorithm = alg,
                        InclusiveNamespacePrefixes = prefixList,
                    };

                    byte[] pass1 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(docUtf8, opts);
                    byte[] pass2 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(pass1, opts);
                    pass2.ShouldBe(pass1, $"C14N was not idempotent on tree {i}, alg={alg}, prefixes=[{string.Join(',', prefixList)}].");

                    VerifyCanonicalSyntaxAndInfoset(pass1, includeComments, $"tree={i} alg={alg}");
                }
            }
        }
    }

    [Test]
    public void SubtreeRelocationInvariance_ExclusiveC14n_InvariantAcrossDistinctEnvelopesAndPrefixLists()
    {
        var rng = new Random(Seed: 0x50B7_1506);
        var targetName = new XmlExpandedName("Target", "urn:target:ns");

        for (int i = 0; i < 40; i++)
        {
            bool includeSig = (i % 3) == 0;
            string innerSubtree = BuildRelocatableSubtree(rng, i, includeSig);

            string env1 =
                $"<!-- prolog1 --><?pi1 a?><e1:OuterA xmlns:e1=\"urn:env:one\" xmlns:unused=\"urn:unused:one\" xmlns:shared=\"urn:shared\" xml:lang=\"en\" xml:space=\"preserve\">" +
                $"<e1:Wrap><e1:Sibling/>{innerSubtree}</e1:Wrap></e1:OuterA>";

            string env2 =
                $"<?pi2 b?><e2:RootB xmlns:e2=\"urn:env:two\" xmlns:unused=\"urn:unused:two\" xmlns:extra=\"urn:extra\" xmlns:shared=\"urn:shared\" xml:lang=\"fr\">" +
                $"{innerSubtree}<e2:After/></e2:RootB><!-- epilog2 -->";

            byte[] bytes1 = Encoding.UTF8.GetBytes(env1);
            byte[] bytes2 = Encoding.UTF8.GetBytes(env2);

            var selector1 = XmlTargetSelector.ForIdentifiedElement(
                targetName,
                XmlIdAttributeRule.Id,
                [new XmlExpandedName("OuterA", "urn:env:one"), new XmlExpandedName("Wrap", "urn:env:one")]);
            var selector2 = XmlTargetSelector.ForIdentifiedElement(
                targetName,
                XmlIdAttributeRule.Id,
                [new XmlExpandedName("RootB", "urn:env:two")]);

            // Empty PrefixList and agreed PrefixList ["shared"] MUST be byte-for-byte & digest invariant across E1 vs E2.
            foreach (string[] agreedList in new[] { Array.Empty<string>(), ["shared"] })
            {
                var opts1 = new XmlCanonicalizationOptions
                {
                    Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                    TargetSelector = selector1,
                    InclusiveNamespacePrefixes = agreedList,
                    ExcludeEnvelopedSignature = includeSig,
                };
                var opts2 = new XmlCanonicalizationOptions
                {
                    Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                    TargetSelector = selector2,
                    InclusiveNamespacePrefixes = agreedList,
                    ExcludeEnvelopedSignature = includeSig,
                };

                byte[] c1 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(bytes1, opts1);
                byte[] c2 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(bytes2, opts2);
                c2.ShouldBe(c1, $"Relocated Exc-C14N diverged on case {i} with agreed prefixes.");

                // Idempotency of canonicalized subtree
                Utf8Canonicalizer.CanonicalizeToUtf8Bytes(c1, new XmlCanonicalizationOptions
                {
                    Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                    InclusiveNamespacePrefixes = agreedList,
                }).ShouldBe(c1);

                foreach (XmlDigestAlgorithm digestAlg in new[] { XmlDigestAlgorithm.Sha256, XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512 })
                {
                    Utf8Canonicalizer.ComputeDigest(bytes1, digestAlg, opts1)
                        .ShouldBe(Utf8Canonicalizer.ComputeDigest(bytes2, digestAlg, opts2));
                }
            }

            // Adding differing outer unused prefix "unused" to InclusiveNamespacePrefixes MUST force non-invariance.
            var diffOpts1 = new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                TargetSelector = selector1,
                InclusiveNamespacePrefixes = ["unused"],
                ExcludeEnvelopedSignature = includeSig,
            };
            var diffOpts2 = new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                TargetSelector = selector2,
                InclusiveNamespacePrefixes = ["unused"],
                ExcludeEnvelopedSignature = includeSig,
            };
            byte[] d1 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(bytes1, diffOpts1);
            byte[] d2 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(bytes2, diffOpts2);
            d1.ShouldNotBe(d2, $"Expected differing outer prefix 'unused' in PrefixList to differentiate E1 vs E2 on case {i}.");
        }
    }

    [Test]
    public void SubtreeRelocation_DefaultNamespaceResetAndHashDefault_ExhaustiveMatrix()
    {
        foreach (bool prefixedRoot in new[] { false, true })
        foreach (bool outerDefaultBound in new[] { false, true })
        foreach (bool rootResetsDefault in new[] { false, true })
        foreach (bool includeHashDefault in new[] { false, true })
        {
            string outerXmlns = outerDefaultBound ? " xmlns=\"urn:outer:def\"" : string.Empty;
            string rootTag = prefixedRoot ? "p:Sub" : "Sub";
            string rootNsDecl = prefixedRoot ? " xmlns:p=\"urn:sub:p\"" : string.Empty;
            string rootReset = rootResetsDefault ? " xmlns=\"\"" : string.Empty;

            string xml =
                $"<Outer{outerXmlns}><p:Mid xmlns:p=\"urn:sub:p\" xmlns=\"\">" +
                $"<{rootTag}{rootNsDecl}{rootReset} Id=\"t1\"><Inner/></{rootTag}>" +
                "</p:Mid></Outer>";

            string targetNs = prefixedRoot
                ? "urn:sub:p"
                : string.Empty; // <p:Mid xmlns=""> clears outer default unless overridden

            string outerNs = outerDefaultBound ? "urn:outer:def" : string.Empty;
            var opts = new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                TargetSelector = XmlTargetSelector.ForIdentifiedElement(
                    new XmlExpandedName("Sub", targetNs),
                    XmlIdAttributeRule.Id,
                    [new XmlExpandedName("Outer", outerNs), new XmlExpandedName("Mid", "urn:sub:p")]),
                InclusiveNamespacePrefixes = includeHashDefault ? ["#default"] : [],
            };

            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            byte[] canon = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, opts);
            byte[] canon2 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(canon, new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                InclusiveNamespacePrefixes = includeHashDefault ? ["#default"] : [],
            });
            canon2.ShouldBe(canon);

            // In all cases, rendered default namespace on <Sub> is empty (from <p:Mid xmlns="">), so no redundant xmlns="" is emitted on root.
            string text = Encoding.UTF8.GetString(canon);
            text.ShouldNotContain("xmlns=\"\"", Case.Sensitive);
        }
    }

    [Test]
    public void SubtreeRelocation_InclusiveC14n10VsC14n11_ContrastiveInheritanceAndXmlBaseEquivalence()
    {
        // 1. Equivalent multi-hop xml:base chains preserve C14N 1.1 invariance while differing under C14N 1.0.
        const string chainA =
            "<a xml:base=\"http://example.org/dir/sub/\">" +
            "  <b xml:base=\"../other/\">" +
            "    <Target Id=\"t1\" xml:base=\"item.xml\">ok</Target>" +
            "  </b>" +
            "</a>";
        const string chainB =
            "<a xml:base=\"http://example.org/dir/other/\">" +
            "  <Target Id=\"t1\" xml:base=\"item.xml\">ok</Target>" +
            "</a>";

        var selChainA = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Target", string.Empty),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("a", string.Empty), new XmlExpandedName("b", string.Empty)]);
        var selChainB = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Target", string.Empty),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("a", string.Empty)]);
        var c14n10A = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments, TargetSelector = selChainA };
        var c14n10B = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments, TargetSelector = selChainB };
        var c14n11A = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments, TargetSelector = selChainA };
        var c14n11B = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments, TargetSelector = selChainB };

        string a11 = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(chainA), c14n11A));
        string b11 = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(chainB), c14n11B));
        a11.ShouldBe(b11);
        a11.ShouldContain("xml:base=\"http://example.org/dir/other/item.xml\"", Case.Sensitive);

        string a10 = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(chainA), c14n10A));
        string b10 = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(chainB), c14n10B));
        a10.ShouldBe(b10); // On <Target xml:base="item.xml">, C14N 1.0 keeps literal xml:base="item.xml" without resolution.
        a10.ShouldContain("xml:base=\"item.xml\"", Case.Sensitive);

        // 2. Ancestor xml:id / xml:custom is inherited in C14N 1.0 (breaks invariance) but NOT inherited in C14N 1.1.
        const string withXmlId = "<Outer xml:id=\"outer-id\" xml:lang=\"en\"><Target Id=\"t1\" xml:lang=\"\">v</Target></Outer>";
        const string withoutXmlId = "<Outer xml:lang=\"en\"><Target Id=\"t1\" xml:lang=\"\">v</Target></Outer>";
        var outerSel = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Target", string.Empty),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Outer", string.Empty)]);
        var c14n10 = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments, TargetSelector = outerSel };
        var c14n11 = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments, TargetSelector = outerSel };

        string id10A = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(withXmlId), c14n10));
        string id10B = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(withoutXmlId), c14n10));
        string.Equals(id10A, id10B, StringComparison.Ordinal).ShouldBeFalse();
        id10A.ShouldContain("xml:id=\"outer-id\"", Case.Sensitive);

        string id11A = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(withXmlId), c14n11));
        string id11B = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(withoutXmlId), c14n11));
        id11A.ShouldBe(id11B);
        id11A.ShouldNotContain("xml:id=", Case.Sensitive);
        id11A.ShouldContain("xml:lang=\"\"", Case.Sensitive);

        // 3. InclusiveC14n10WithComments MUST reject InclusiveNamespacePrefixes fail-closed.
        var badOpts = new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments,
            InclusiveNamespacePrefixes = ["p"],
        };
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            Utf8Canonicalizer.CanonicalizeToUtf8Bytes("<doc/>"u8, badOpts))
            .FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
    }

    [Test]
    public void SupplementaryUnicodeSorting_BmpAboveSurrogatesSortsBeforeSupplementaryPlane()
    {
        const string bmpA = "\uF900";
        const string bmpB = "\uFF21";
        const string suppA = "\U00010000";
        const string suppB = "\U00010400";

        string xml =
            $"<root xmlns:{suppB}=\"urn:u:\U00010400\" xmlns:{suppA}=\"urn:u:\U00010000\" xmlns:{bmpB}=\"urn:u:\uFF21\" xmlns:{bmpA}=\"urn:u:\uE000\" " +
            $"{suppB}:a=\"1\" {suppA}:a=\"2\" {bmpB}:a=\"3\" {bmpA}:a=\"4\" " +
            $"attr{suppB}=\"5\" attr{suppA}=\"6\" attr{bmpB}=\"7\" attr{bmpA}=\"8\"/>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        foreach (XmlCanonicalizationAlgorithm alg in new[]
        {
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        })
        {
            var opts = new XmlCanonicalizationOptions { Algorithm = alg };
            byte[] spanOut = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, opts);
            byte[] seqOut = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(BuildFragmentedWithEmpties(utf8, 1), opts);
            seqOut.ShouldBe(spanOut);

            string text = Encoding.UTF8.GetString(spanOut);
            int idxBmpNs = text.IndexOf($"xmlns:{bmpA}=", StringComparison.Ordinal);
            int idxBmpBNs = text.IndexOf($"xmlns:{bmpB}=", StringComparison.Ordinal);
            int idxSuppANs = text.IndexOf($"xmlns:{suppA}=", StringComparison.Ordinal);
            int idxSuppBNs = text.IndexOf($"xmlns:{suppB}=", StringComparison.Ordinal);
            (idxBmpNs > 0 && idxBmpNs < idxBmpBNs && idxBmpBNs < idxSuppANs && idxSuppANs < idxSuppBNs).ShouldBeTrue(
                $"Expected BMP > U+DFFF prefixes before supplementary plane prefixes in {alg}: {text}");

            int idxAttrBmpA = text.IndexOf($"attr{bmpA}=", StringComparison.Ordinal);
            int idxAttrBmpB = text.IndexOf($"attr{bmpB}=", StringComparison.Ordinal);
            int idxAttrSuppA = text.IndexOf($"attr{suppA}=", StringComparison.Ordinal);
            int idxAttrSuppB = text.IndexOf($"attr{suppB}=", StringComparison.Ordinal);
            (idxAttrBmpA > 0 && idxAttrBmpA < idxAttrBmpB && idxAttrBmpB < idxAttrSuppA && idxAttrSuppA < idxAttrSuppB).ShouldBeTrue();
        }
    }

    [Test]
    public void FragmentedReadOnlySequenceWithEmptySegments_AllSixAlgorithmsAndLongXmlDecl_MatchesSpanExactly()
    {
        // Bug #1 regression: >256-byte whitespace-padded XML 1.0 declaration across 1-byte + empty segments
        string longDeclXml = "<?xml version" + new string(' ', 260) + "=\"1.0\" encoding=\"utf-8\"?><!-- c --><doc a=\"1\" b=\"2\"><child/></doc>";
        byte[] longDeclBytes = Encoding.UTF8.GetBytes(longDeclXml);

        foreach (XmlCanonicalizationAlgorithm alg in AllSixAlgorithms)
        {
            var opts = new XmlCanonicalizationOptions { Algorithm = alg };
            byte[] expected = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(longDeclBytes, opts);
            Encoding.UTF8.GetString(expected).ShouldContain("<doc a=\"1\" b=\"2\"><child></child></doc>", Case.Sensitive);

            foreach (int chunkSize in new[] { 1, 2, 3, 7 })
            {
                ReadOnlySequence<byte> seq = BuildFragmentedWithEmpties(longDeclBytes, chunkSize);
                byte[] actual = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(seq, opts);
                actual.ShouldBe(expected, $"Long XML decl diverged for alg={alg}, chunkSize={chunkSize}.");
            }
        }

        // Negative control: >256-byte whitespace-padded XML 1.1 declaration must still fail closed on multi-segment sequence.
        byte[] badDeclBytes = Encoding.UTF8.GetBytes("<?xml version" + new string(' ', 260) + "=\"1.1\"?><doc/>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            Utf8Canonicalizer.CanonicalizeToUtf8Bytes(BuildFragmentedWithEmpties(badDeclBytes, 1)));
    }

    [Test]
    public void DigestAndBufferWriterParity_Sha256Sha384Sha512_Including4KiBChunkBoundaries()
    {
        foreach (int targetSize in new[] { 4095, 4096, 4097, 8192, 9000 })
        {
            string pad = new('A', Math.Max(1, targetSize - 40));
            byte[] xml = Encoding.UTF8.GetBytes($"<root xmlns:p=\"urn:p\" p:k=\"v\"><!-- c -->{pad}</root>");
            ReadOnlySequence<byte> seq = BuildFragmentedWithEmpties(xml, 13);

            foreach (XmlCanonicalizationAlgorithm alg in AllSixAlgorithms)
            {
                var opts = new XmlCanonicalizationOptions { Algorithm = alg };
                byte[] expectedBytes = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(xml, opts);

                var tinySpanWriter = new SmallChunkBufferWriter(maxChunkSize: 17);
                Utf8Canonicalizer.Canonicalize(xml, tinySpanWriter, opts).ShouldBe(expectedBytes.Length);
                tinySpanWriter.ToArray().ShouldBe(expectedBytes);

                var tinySeqWriter = new SmallChunkBufferWriter(maxChunkSize: 19);
                Utf8Canonicalizer.Canonicalize(seq, tinySeqWriter, opts).ShouldBe(expectedBytes.Length);
                tinySeqWriter.ToArray().ShouldBe(expectedBytes);

                foreach (XmlDigestAlgorithm digestAlg in new[] { XmlDigestAlgorithm.Sha256, XmlDigestAlgorithm.Sha384, XmlDigestAlgorithm.Sha512 })
                {
                    byte[] expectedHash = digestAlg switch
                    {
                        XmlDigestAlgorithm.Sha256 => SHA256.HashData(expectedBytes),
                        XmlDigestAlgorithm.Sha384 => SHA384.HashData(expectedBytes),
                        XmlDigestAlgorithm.Sha512 => SHA512.HashData(expectedBytes),
                        _ => throw new InvalidOperationException("Unexpected digest algorithm."),
                    };

                    Utf8Canonicalizer.ComputeDigest(xml, digestAlg, opts).ShouldBe(expectedHash);
                    Utf8Canonicalizer.ComputeDigest(seq, digestAlg, opts).ShouldBe(expectedHash);

                    byte[] stackDest = new byte[64];
                    int writtenSpan = Utf8Canonicalizer.ComputeDigest(xml, digestAlg, stackDest, opts);
                    stackDest[..writtenSpan].ShouldBe(expectedHash);

                    int writtenSeq = Utf8Canonicalizer.ComputeDigest(seq, digestAlg, stackDest, opts);
                    stackDest[..writtenSeq].ShouldBe(expectedHash);
                }
            }
        }
    }

    [Test]
    public void ExcludeEnvelopedSignature_DirectChildOmitted_NestedPreserved_AcrossAllSixAlgorithms()
    {
        const string xml =
            "<Root xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">" +
            "<ds:Signature Id=\"direct\"><ds:SignedInfo/></ds:Signature>" +
            "<Child><ds:Signature Id=\"nested\"><ds:SignedInfo/></ds:Signature></Child>" +
            "</Root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        foreach (XmlCanonicalizationAlgorithm alg in AllSixAlgorithms)
        {
            var opts = new XmlCanonicalizationOptions
            {
                Algorithm = alg,
                ExcludeEnvelopedSignature = true,
            };
            string canon = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, opts));
            canon.ShouldNotContain("Id=\"direct\"", Case.Sensitive);
            canon.ShouldContain("Id=\"nested\"", Case.Sensitive);
        }
    }

    [Test]
    public void Utf8ByteArena_HighWaterMark_MonotonicAcrossRewindAndShrinkingEscapeGrowth()
    {
        // Bug #2 regression: EnsureCapacity on growth after Rewind(0) must NOT clobber _highWater downward.
        using var arena = new Utf8ByteArena(initialCapacity: 256, maxBytes: 65_536);

        byte[] first = new byte[3500];
        first.AsSpan().Fill((byte)'X');
        _ = arena.Append(first);
        arena.HighWaterMark.ShouldBe(3500);

        arena.Rewind(0);
        arena.HighWaterMark.ShouldBe(3500);

        // Append an entity-heavy attribute whose raw length (> 4096) triggers EnsureCapacity growth,
        // while its unescaped length (~1000) is strictly less than previous HighWaterMark (3500).
        string entityHeavy = "<e a=\"" + string.Concat(Enumerable.Repeat("&amp;", 900)) + "\"/>"; // raw len = 4500 > 4096, unescaped = 900 < 3500
        byte[] xmlBytes = Encoding.UTF8.GetBytes(entityHeavy);
        var reader = new Utf8XmlReader(xmlBytes);
        reader.Read().ShouldBeTrue(); // StartElement
        reader.Read().ShouldBeTrue(); // Attribute
        reader.TokenType.ShouldBe(XmlTokenType.Attribute);

        ArenaSlice slice = arena.AppendNormalizedValue(ref reader);
        slice.Length.ShouldBe(900);
        arena.HighWaterMark.ShouldBe(3500, "Utf8ByteArena.HighWaterMark must remain monotonic across buffer growth after rewind.");
    }

    // --- Deterministic tree generator, Infoset oracle, and helpers ---

    private static byte[] GenerateStructuredTree(Random rng, int maxDepth)
    {
        var sb = new StringBuilder(1024);
        if (rng.Next(2) == 0)
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        if (rng.Next(2) == 0)
            sb.Append("<!-- prolog comment -->\n");
        if (rng.Next(2) == 0)
            sb.Append("<?pi-pre data?>\n");

        WriteNode(sb, rng, depth: 0, maxDepth);

        if (rng.Next(2) == 0)
            sb.Append("\n<!-- epilog comment -->");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static void WriteNode(StringBuilder sb, Random rng, int depth, int maxDepth)
    {
        string? elemPrefix = rng.Next(3) == 0 ? null : PrefixPool[rng.Next(PrefixPool.Length)];
        string tag = elemPrefix is null ? $"e{depth}" : $"{elemPrefix}:e{depth}";
        sb.Append('<').Append(tag);

        if (rng.Next(2) == 0)
        {
            string defUri = rng.Next(3) == 0 ? string.Empty : UriPool[rng.Next(UriPool.Length)];
            sb.Append(" xmlns=\"").Append(defUri).Append('"');
        }

        var bound = new HashSet<string>(StringComparer.Ordinal);
        if (elemPrefix is not null)
        {
            bound.Add(elemPrefix);
            sb.Append(" xmlns:").Append(elemPrefix).Append("=\"").Append(UriPool[rng.Next(UriPool.Length)]).Append('"');
        }

        int extra = rng.Next(1, 4);
        for (int i = 0; i < extra; i++)
        {
            string p = PrefixPool[rng.Next(PrefixPool.Length)];
            if (bound.Add(p))
                sb.Append(" xmlns:").Append(p).Append("=\"").Append(UriPool[rng.Next(UriPool.Length)]).Append('"');
        }

        // Unsorted attributes + xml:* attributes
        sb.Append(" z='v&#xD;1' a=\"&lt;&amp;&gt;\"");
        if (rng.Next(3) == 0)
            sb.Append(rng.Next(2) == 0 ? " xml:lang=\"en\"" : " xml:lang=\"\"");
        if (rng.Next(4) == 0)
            sb.Append(" xml:space=\"preserve\"");
        if (rng.Next(4) == 0)
            sb.Append(" xml:base=\"sub/\"");
        if (bound.Count > 0)
        {
            string ap = bound.First();
            sb.Append(' ').Append(ap).Append(":k=\"d").Append(depth).Append('"');
        }

        if (depth >= maxDepth && rng.Next(2) == 0)
        {
            sb.Append("/>");
            return;
        }

        sb.Append('>');
        sb.Append("txt &amp; &lt;l1\r\nl2");
        if (rng.Next(3) == 0)
            sb.Append("<![CDATA[raw<>&]]>");
        if (rng.Next(3) == 0)
            sb.Append("<!-- c").Append(depth).Append(" -->");
        if (rng.Next(4) == 0)
            sb.Append("<?pi-in d").Append(depth).Append("?>");

        if (depth < maxDepth)
        {
            int childCount = rng.Next(1, 3);
            for (int c = 0; c < childCount; c++)
                WriteNode(sb, rng, depth + 1, maxDepth);
        }

        sb.Append("</").Append(tag).Append('>');
    }

    private static string BuildRelocatableSubtree(Random rng, int index, bool includeDirectSignature)
    {
        string p = PrefixPool[rng.Next(PrefixPool.Length)];
        string uri = UriPool[rng.Next(UriPool.Length)];
        var sb = new StringBuilder(256);
        sb.Append(CultureInfo.InvariantCulture, $"<t:Target xmlns:t=\"urn:target:ns\" xmlns:{p}=\"{uri}\" Id=\"id-{index}\" z=\"2\" a=\"1\">");
        if (includeDirectSignature)
            sb.Append("<ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:SignedInfo/></ds:Signature>");
        sb.Append(CultureInfo.InvariantCulture, $"<{p}:Item {p}:v=\"{index}\">payload-{index}\r\n&amp;ok</{p}:Item>");
        sb.Append("<Empty/></t:Target>");
        return sb.ToString();
    }

    private static void VerifyCanonicalSyntaxAndInfoset(byte[] canonicalUtf8, bool includeComments, string label)
    {
        // Canonical XML never uses self-closing tags ('/>') and never contains raw '\r'.
        canonicalUtf8.AsSpan().IndexOf("/>"u8).ShouldBe(-1, $"Canonical XML contained '/>' ({label}).");
        canonicalUtf8.AsSpan().IndexOf((byte)'\r').ShouldBe(-1, $"Canonical XML contained raw CR ({label}).");

        using var nsResolver = new Utf8XmlNamespaceResolver();
        var reader = new Utf8XmlReader(canonicalUtf8);
        bool inStartTag = false;
        bool sawNonNsAttr = false;
        string? prevNsPrefix = null;
        (byte[] NsUri, byte[] Local)? prevAttrKey = null;

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case XmlTokenType.StartElement:
                    nsResolver.PushScope();
                    inStartTag = true;
                    sawNonNsAttr = false;
                    prevNsPrefix = null;
                    prevAttrKey = null;
                    break;

                case XmlTokenType.Attribute:
                    inStartTag.ShouldBeTrue();
                    string attrName = Encoding.UTF8.GetString(reader.NameSpan);
                    if (string.Equals(attrName, "xmlns", StringComparison.Ordinal) || attrName.StartsWith("xmlns:", StringComparison.Ordinal))
                    {
                        sawNonNsAttr.ShouldBeFalse($"Namespace declaration '{attrName}' appeared after regular attribute ({label}).");
                        string prefix = string.Equals(attrName, "xmlns", StringComparison.Ordinal) ? string.Empty : attrName["xmlns:".Length..];
                        if (prevNsPrefix is not null)
                        {
                            Encoding.UTF8.GetBytes(prevNsPrefix).AsSpan()
                                .SequenceCompareTo(Encoding.UTF8.GetBytes(prefix))
                                .ShouldBeLessThan(0, $"Unsorted namespace declarations '{prevNsPrefix}' vs '{prefix}' ({label}).");
                        }
                        prevNsPrefix = prefix;
                        nsResolver.Declare(prefix, reader.GetString());
                    }
                    else
                    {
                        sawNonNsAttr = true;
                        byte[] nsUriBytes;
                        if (reader.PrefixSpan.IsEmpty)
                        {
                            nsUriBytes = [];
                        }
                        else
                        {
                            nsResolver.TryLookupNamespace(reader.PrefixSpan, isAttribute: true, out ReadOnlySpan<byte> uri).ShouldBeTrue();
                            nsUriBytes = uri.ToArray();
                        }
                        byte[] localBytes = reader.LocalNameSpan.ToArray();
                        if (prevAttrKey is { } prev)
                        {
                            int nsCmp = prev.NsUri.AsSpan().SequenceCompareTo(nsUriBytes);
                            int cmp = nsCmp != 0 ? nsCmp : prev.Local.AsSpan().SequenceCompareTo(localBytes);
                            cmp.ShouldBeLessThan(0, $"Unsorted canonical attributes ({label}).");
                        }
                        prevAttrKey = (nsUriBytes, localBytes);
                    }
                    break;

                case XmlTokenType.EndElement:
                    nsResolver.PopScope();
                    inStartTag = false;
                    break;

                case XmlTokenType.Comment:
                    includeComments.ShouldBeTrue($"Unexpected comment in WithoutComments canonical output ({label}).");
                    break;

                case XmlTokenType.XmlDeclaration:
                case XmlTokenType.CData:
                    Assert.Fail($"Canonical XML must not contain {reader.TokenType} ({label}).");
                    break;
            }
        }
    }

    private static ReadOnlySequence<byte> BuildFragmentedWithEmpties(byte[] data, int chunkSize)
    {
        var first = new SeqSegment(ReadOnlyMemory<byte>.Empty); // leading empty segment
        SeqSegment current = first;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            current = current.Append(data.AsMemory(offset, len));
            current = current.Append(ReadOnlyMemory<byte>.Empty); // interleaved & trailing empty segments
        }
        return new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
    }

    private sealed class SeqSegment : ReadOnlySequenceSegment<byte>
    {
        public SeqSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public SeqSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new SeqSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    private sealed class SmallChunkBufferWriter(int maxChunkSize) : IBufferWriter<byte>
    {
        private readonly List<byte> _written = [];
        private byte[] _scratch = new byte[maxChunkSize];

        public void Advance(int count)
        {
            for (int i = 0; i < count; i++)
                _written.Add(_scratch[i]);
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            int size = Math.Max(maxChunkSize, sizeHint);
            if (_scratch.Length < size)
                _scratch = new byte[size];
            return _scratch.AsMemory(0, Math.Max(1, Math.Min(size, Math.Max(maxChunkSize, sizeHint))));
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

        public byte[] ToArray() => [.. _written];
    }
}
