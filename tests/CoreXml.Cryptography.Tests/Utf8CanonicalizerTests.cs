using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

/// <summary>
/// W3C Exclusive C14N 1.0, Inclusive C14N 1.0, fragmented ReadOnlySequence, quota,
/// and independent Python lxml C14N equivalence tests for #684 and #305.
/// </summary>
public sealed class Utf8CanonicalizerTests
{
    [Test]
    public void ExclusiveC14n10_PrologEpilogPisCommentsEmptyElementsEscapingAndLineEndings()
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<?pi-before   hello ?>\r\n" +
            "<?pi-empty   ?>\r\n" +
            "<!-- comment before -->\r\n" +
            "<doc a='1 &amp; 2' b=\"x>y\" c=\"&#x9;&#xA;&#xD;\t\r\n \">\r\n" +
            "  <empty/>\r\n" +
            "  <text>a&lt;b&gt;c&amp;d&#xD;\r\n<![CDATA[1<2&3>4\r\n5]]></text>\r\n" +
            "  <!-- inner comment -->\r\n" +
            "  <?pi-in   data ?>\r\n" +
            "</doc>\r\n" +
            "<!-- comment after -->\r\n" +
            "<?pi-after   bye ?>\r\n";

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        // Without comments (default)
        string excNoComments = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8));
        const string expectedNoComments =
            "<?pi-before hello ?>\n" +
            "<?pi-empty?>\n" +
            "<doc a=\"1 &amp; 2\" b=\"x>y\" c=\"&#x9;&#xA;&#xD;   \">\n" +
            "  <empty></empty>\n" +
            "  <text>a&lt;b&gt;c&amp;d&#xD;\n1&lt;2&amp;3&gt;4\n5</text>\n" +
            "  \n" +
            "  <?pi-in data ?>\n" +
            "</doc>\n" +
            "<?pi-after bye ?>";
        excNoComments.ShouldBe(expectedNoComments);

        // With comments
        var withCommentsOpts = new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments,
        };
        string excWithComments = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, withCommentsOpts));
        excWithComments.ShouldContain("<!-- comment before -->\n<doc",Shouldly.Case.Sensitive);
        excWithComments.ShouldContain("<!-- inner comment -->",Shouldly.Case.Sensitive);
        excWithComments.ShouldContain("</doc>\n<!-- comment after -->\n<?pi-after bye ?>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void ExclusiveC14n10_AttributeAndNamespaceSorting_IncludingSupplementaryUnicode()
    {
        // U+E000 / U+F900 / U+FF21 (BMP > U+DFFF) sort BEFORE U+10000 (supplementary plane) in Unicode code point order & UTF-8 byte order.
        const string bmpPrefix = "\uF900";
        const string suppPrefix = "\U00010000";
        const string bmpUri = "urn:ns:\uE000";
        const string suppUri = "urn:ns:\U00010000";
        string xml =
            $"<root xmlns:{suppPrefix}=\"{suppUri}\" xmlns:{bmpPrefix}=\"{bmpUri}\" xmlns:z=\"urn:z\" xmlns:a=\"urn:a\" xmlns=\"urn:default\" " +
            $"{suppPrefix}:k=\"s1\" {bmpPrefix}:k=\"b1\" z:k=\"1\" a:k=\"2\" local\U00010000=\"s2\" local\uFF21=\"b2\" localB=\"3\" localA=\"4\" z:a=\"5\"/>";

        string canon = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(xml)));
        string expected =
            $"<root xmlns=\"urn:default\" xmlns:a=\"urn:a\" xmlns:z=\"urn:z\" xmlns:{bmpPrefix}=\"{bmpUri}\" xmlns:{suppPrefix}=\"{suppUri}\" " +
            $"localA=\"4\" localB=\"3\" local\uFF21=\"b2\" local\U00010000=\"s2\" a:k=\"2\" {bmpPrefix}:k=\"b1\" {suppPrefix}:k=\"s1\" z:a=\"5\" z:k=\"1\"></root>";
        canon.ShouldBe(expected);
    }

    [Test]
    public void ExclusiveC14n10_ShadowedPrefixesUnusedDeclarationsDefaultResetAndPrefixList()
    {
        // W3C Exclusive C14N 1.0 tricky case: prefixed child resets default namespace (not visibly utilized on child),
        // then unprefixed grandchild MUST emit xmlns="" because output ancestor rendered xmlns="urn:outer-def".
        const string xml =
            "<outer xmlns=\"urn:outer-def\" xmlns:p=\"urn:p1\" xmlns:unused=\"urn:unused\" xmlns:q=\"urn:q\">" +
            "  <p:mid xmlns=\"\" xmlns:p=\"urn:p2\">" +
            "    <inner><p:leaf/></inner>" +
            "  </p:mid>" +
            "  <p:sibling/>" +
            "</outer>";

        string canon = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(xml)));
        const string expected =
            "<outer xmlns=\"urn:outer-def\">" +
            "  <p:mid xmlns:p=\"urn:p2\">" +
            "    <inner xmlns=\"\"><p:leaf></p:leaf></inner>" +
            "  </p:mid>" +
            "  <p:sibling xmlns:p=\"urn:p1\"></p:sibling>" +
            "</outer>";
        canon.ShouldBe(expected);

        // With InclusiveNamespaces PrefixList = ["q", "#default"]:
        var prefixListOpts = new XmlCanonicalizationOptions
        {
            InclusiveNamespacePrefixes = ["q", "#default"],
        };
        string canonPrefixList = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(xml), prefixListOpts));
        canonPrefixList.ShouldContain("<outer xmlns=\"urn:outer-def\" xmlns:q=\"urn:q\">",Shouldly.Case.Sensitive);
        canonPrefixList.ShouldContain("<p:mid xmlns=\"\" xmlns:p=\"urn:p2\">",Shouldly.Case.Sensitive);
        canonPrefixList.ShouldNotContain("urn:unused",Shouldly.Case.Sensitive);
    }

    [Test]
    public void InclusiveC14n10_Vs_ExclusiveC14n10_SubtreeXmlAttributeInheritanceAndUnusedNamespaces()
    {
        const string xml =
            "<env:Envelope xmlns:env=\"urn:env\" xmlns:unused=\"urn:unused\" xml:lang=\"en-US\" xml:space=\"preserve\">" +
            "  <env:Body>" +
            "    <Item Id=\"t1\" xml:lang=\"fr-FR\">hello</Item>" +
            "  </env:Body>" +
            "</env:Envelope>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Item", string.Empty),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", "urn:env"), new XmlExpandedName("Body", "urn:env")]);

        // Exclusive C14N 1.0: does NOT inherit ancestor xml:space or unused namespaces.
        var excOpts = new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            TargetSelector = selector,
        };
        string exc = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(xml), excOpts));
        exc.ShouldBe("<Item Id=\"t1\" xml:lang=\"fr-FR\">hello</Item>");

        // Inclusive C14N 1.0: DOES emit in-scope namespaces AND inherits ancestor xml:space (while keeping closer xml:lang="fr-FR").
        var incOpts = new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
            TargetSelector = selector,
        };
        string inc = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(Encoding.UTF8.GetBytes(xml), incOpts));
        inc.ShouldBe("<Item xmlns:env=\"urn:env\" xmlns:unused=\"urn:unused\" Id=\"t1\" xml:lang=\"fr-FR\" xml:space=\"preserve\">hello</Item>");
    }

    [Test]
    public void UnsupportedProfiles_InclusivePrefixListOnInclusiveC14n_FailClosed()
    {
        byte[] sample = Encoding.UTF8.GetBytes("<doc/>");

        foreach (XmlCanonicalizationAlgorithm alg in new[]
        {
            XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments,
        })
        {
            var invalidPrefixList = new XmlCanonicalizationOptions
            {
                Algorithm = alg,
                InclusiveNamespacePrefixes = ["p"],
            };
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => Utf8Canonicalizer.CanonicalizeToUtf8Bytes(sample, invalidPrefixList)).FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        }
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(7)]
    [TestCase(64)]
    public void FragmentedReadOnlySequence_SplitsMarkupUnicodeAndNamespaces_ProducesIdenticalBytesAndDigest(int chunkSize)
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<?pi   Zoë ?>\r\n" +
            "<ns:Root xmlns:ns=\"urn:example:unicode/Zoë\" xmlns:ext=\"urn:ext\" a=\"1 &amp; &#x9;&#xA;&#xD;\" ext:k=\"李😀\">" +
            "  <ns:Body>Zoë &amp; 李 😀\r\n<![CDATA[a<b&c>d\r\n]]>  </ns:Body>" +
            "  <ns:Empty/>" +
            "  <!-- comment with 李 -->" +
            "</ns:Root>";

        byte[] contiguous = Encoding.UTF8.GetBytes(xml);
        ReadOnlySequence<byte> fragmented = BuildFragmentedSequence(contiguous, chunkSize);

        byte[] expectedBytes = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(contiguous);
        byte[] actualBytes = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(fragmented);
        actualBytes.ShouldBe(expectedBytes);

        byte[] expectedDigest = Utf8Canonicalizer.ComputeDigest(contiguous, XmlDigestAlgorithm.Sha256);
        byte[] actualDigest = Utf8Canonicalizer.ComputeDigest(fragmented, XmlDigestAlgorithm.Sha256);
        actualDigest.ShouldBe(expectedDigest);
        actualDigest.ShouldBe(SHA256.HashData(expectedBytes));
    }

    [Test]
    public void Quotas_DepthAttributesNamespacesCanonicalExpansionAndDtd_FailClosed()
    {
        byte[] deep = Encoding.UTF8.GetBytes("<a><b><c/></b></a>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => Utf8Canonicalizer.ComputeDigest(deep, XmlDigestAlgorithm.Sha256,
                new XmlCanonicalizationOptions { Limits = new XmlSecurityLimits { MaxDepth = 2 } })).FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        byte[] wideAttrs = Encoding.UTF8.GetBytes("<a x=\"1\" y=\"2\" z=\"3\"/>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => Utf8Canonicalizer.ComputeDigest(wideAttrs, XmlDigestAlgorithm.Sha256,
                new XmlCanonicalizationOptions { Limits = new XmlSecurityLimits { MaxAttributesPerElement = 2 } })).FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        byte[] manyNs = Encoding.UTF8.GetBytes("<a xmlns:p1=\"urn:1\" xmlns:p2=\"urn:2\" xmlns:p3=\"urn:3\"/>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => Utf8Canonicalizer.ComputeDigest(manyNs, XmlDigestAlgorithm.Sha256,
                new XmlCanonicalizationOptions { Limits = new XmlSecurityLimits { MaxNamespaceBindings = 2 } })).FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        // Self-closing tag expansion (<longname/> -> <longname></longname>) exceeds MaxExpandedCanonicalBytes
        byte[] expand = Encoding.UTF8.GetBytes("<longname/>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => Utf8Canonicalizer.ComputeDigest(expand, XmlDigestAlgorithm.Sha256,
                new XmlCanonicalizationOptions { Limits = new XmlSecurityLimits { MaxExpandedCanonicalBytes = 15 } })).FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        byte[] dtd = Encoding.UTF8.GetBytes("<!DOCTYPE a [<!ENTITY x 'y'>]><a>&x;</a>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => Utf8Canonicalizer.ComputeDigest(dtd, XmlDigestAlgorithm.Sha256)).FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
    }

    [Test]
    public void Utf8ByteArena_TracksHighWaterMarkAcrossRewind_AndInvalidKeyNameFailsClosed()
    {
        var arena = new Utf8ByteArena(256, 4096);
        try
        {
            int mark = arena.Mark();
            _ = arena.Append("sensitive-saml-token-attribute"u8);
            arena.HighWaterMark.ShouldBe(30);
            arena.Rewind(mark);
            arena.HighWaterMark.ShouldBe(30);
        }
        finally
        {
            arena.Dispose();
            arena.HighWaterMark.ShouldBe(0);
        }

        using var rsa = RSA.Create(2048);
        var invalidKeyNameOpts = new XmlSigningOptions { KeyName = "bad\0key" };
        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Sign(
                Encoding.UTF8.GetBytes("<doc/>"),
                XmlTargetSelector.WholeDocument,
                XmlSigningCredentials.FromRsa(rsa),
                invalidKeyNameOpts));
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
    }

    [LxmlInteropFact]
    public void IndependentLxmlOracle_ByteForByteAndDigestEquivalence_AcrossW3cExclusiveAndInclusiveCases()
    {
        string python = SignXmlInteropTests.TryProbeSignXmlPython(out _)
            ?? throw new FileNotFoundException("Python lxml runtime not found.");

        (string Name, string Xml, XmlCanonicalizationAlgorithm Alg, string[]? PrefixList, bool Subtree)[] cases =
        [
            (
                "w3c-exc-c14n-moved-subtree",
                "<n0:pdu xmlns:n0=\"http://a.example\" xmlns:n1=\"http://b.example\" xmlns:n2=\"http://c.example\">" +
                "<n1:elem1 Id=\"target1\" xmlns:n3=\"http://d.example\">" +
                "<n2:elem2 b=\"2\" a=\"1\" n3:z=\"3\">text &amp; &lt;more&gt;&#xD;\r\n</n2:elem2>" +
                "<n1:empty/>" +
                "</n1:elem1>" +
                "</n0:pdu>",
                XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                null,
                true
            ),
            (
                "w3c-exc-c14n-prefix-list",
                "<n0:pdu xmlns:n0=\"http://a.example\" xmlns:n1=\"http://b.example\" xmlns:n2=\"http://c.example\">" +
                "<n1:elem1 Id=\"target1\" xmlns:n3=\"http://d.example\">" +
                "<n2:elem2 b=\"2\" a=\"1\">hello</n2:elem2>" +
                "</n1:elem1>" +
                "</n0:pdu>",
                XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                ["n0", "n3"],
                true
            ),
            (
                "w3c-exc-c14n-default-reset-and-shadowing",
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<?pi-top   v1 ?>" +
                "<!-- top comment -->" +
                "<outer xmlns=\"urn:outer\" xmlns:p=\"urn:p1\" xmlns:unused=\"urn:u\">" +
                "<p:mid xmlns=\"\" xmlns:p=\"urn:p2\"><inner><p:leaf a=\"&#x9;&#xA;&#xD;\" b=\"x>y\"/></inner></p:mid>" +
                "<p:sib/>" +
                "</outer>" +
                "<?pi-bot v2?>",
                XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                null,
                false
            ),
            (
                "w3c-exc-c14n-with-comments",
                "<!-- c1 --><root xmlns=\"urn:r\" xmlns:u=\"urn:u\"><!-- c2 --><child/></root><!-- c3 -->",
                XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments,
                null,
                false
            ),
            (
                "w3c-inclusive-c14n10-whole-doc",
                "<?pi a?><root xmlns:b=\"urn:b\" xmlns:a=\"urn:a\" xmlns=\"urn:d\" b:x=\"1\" a:x=\"2\" y=\"3\" x=\"4\"><child/></root>",
                XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
                null,
                false
            ),
            (
                "w3c-inclusive-c14n10-subtree-namespaces",
                "<env:Envelope xmlns:env=\"urn:env\" xmlns:u=\"urn:u\">" +
                "<env:Body><Item Id=\"target1\" xml:lang=\"en\">value</Item></env:Body>" +
                "</env:Envelope>",
                XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
                null,
                true
            ),
        ];

        var prepared = new List<(string Name, byte[] StxBytes, byte[] StxDigest)>(cases.Length);
        var batchOps = new List<object>(cases.Length);
        foreach ((string name, string xml, XmlCanonicalizationAlgorithm alg, string[]? prefixList, bool subtree) in cases)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            XmlTargetSelector? selector = null;
            if (subtree)
            {
                if (xml.Contains("n1:elem1", StringComparison.Ordinal))
                {
                    selector = XmlTargetSelector.ForIdentifiedElement(
                        new XmlExpandedName("elem1", "http://b.example"),
                        XmlIdAttributeRule.Id,
                        [new XmlExpandedName("pdu", "http://a.example")]);
                }
                else
                {
                    selector = XmlTargetSelector.ForIdentifiedElement(
                        new XmlExpandedName("Item", string.Empty),
                        XmlIdAttributeRule.Id,
                        [new XmlExpandedName("Envelope", "urn:env"), new XmlExpandedName("Body", "urn:env")]);
                }
            }

            var opts = new XmlCanonicalizationOptions
            {
                Algorithm = alg,
                InclusiveNamespacePrefixes = prefixList ?? [],
                TargetSelector = selector,
            };

            byte[] stxBytes = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, opts);
            byte[] stxDigest = Utf8Canonicalizer.ComputeDigest(utf8, XmlDigestAlgorithm.Sha256, opts);
            prepared.Add((name, stxBytes, stxDigest));
            batchOps.Add(new
            {
                xml = Convert.ToBase64String(utf8),
                exclusive = alg != XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
                withComments = alg == XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments,
                prefixes = prefixList,
                targetId = subtree ? "target1" : string.Empty,
            });
        }

        byte[][] allLxmlBytes = RunLxmlC14nBatch(python, batchOps);
        for (int i = 0; i < prepared.Count; i++)
        {
            (string name, byte[] stxBytes, byte[] stxDigest) = prepared[i];
            byte[] lxmlBytes = allLxmlBytes[i];

            stxBytes.AsSpan().SequenceEqual(lxmlBytes).ShouldBeTrue(                $"Mismatch on case '{name}':\nSTX : {Encoding.UTF8.GetString(stxBytes)}\nLXML: {Encoding.UTF8.GetString(lxmlBytes)}");
            stxDigest.ShouldBe(SHA256.HashData(lxmlBytes));
        }
    }

    private static byte[][] RunLxmlC14nBatch(string python, List<object> operations)
    {
        const string script = """
import base64, json, sys
from lxml import etree

parser = etree.XMLParser(resolve_entities=False, no_network=True, remove_comments=False)
ops = json.load(sys.stdin)
results = []
for item in ops:
    raw = base64.b64decode(item["xml"])
    exclusive = bool(item["exclusive"])
    with_comments = bool(item["withComments"])
    prefixes = item["prefixes"] or None
    target_id = item["targetId"]
    root = etree.fromstring(raw, parser=parser)
    tree = root.getroottree()
    if target_id:
        matches = root.xpath(f"//*[@Id='{target_id}']")
        assert len(matches) == 1
        canonical = etree.tostring(matches[0], method="c14n", exclusive=exclusive, with_comments=with_comments, inclusive_ns_prefixes=prefixes)
    else:
        canonical = etree.tostring(tree, method="c14n", exclusive=exclusive, with_comments=with_comments, inclusive_ns_prefixes=prefixes)
    results.append(base64.b64encode(canonical).decode("ascii"))

json.dump(results, sys.stdout)
""";

        string stdinText = JsonSerializer.Serialize(operations);
        var psi = new ProcessStartInfo
        {
            FileName = python,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(script);

        using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Python lxml oracle.");
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        proc.StandardInput.Write(stdinText);
        proc.StandardInput.Close();
        if (!proc.WaitForExit(30_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("Python lxml oracle timed out after 30 seconds.");
        }
        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"Python lxml oracle failed (exit {proc.ExitCode}): {stderr}");
        string[] encoded = JsonSerializer.Deserialize<string[]>(stdout)
            ?? throw new InvalidOperationException("Python lxml oracle returned null JSON.");
        encoded.Length.ShouldBe(operations.Count);
        return Array.ConvertAll(encoded, Convert.FromBase64String);
    }

    private static ReadOnlySequence<byte> BuildFragmentedSequence(byte[] data, int chunkSize)
    {
        if (data.Length <= chunkSize)
            return new ReadOnlySequence<byte>(data);

        ChunkSegment? first = null;
        ChunkSegment? current = null;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            byte[] slice = data.AsSpan(offset, len).ToArray();
            var seg = new ChunkSegment(slice);
            if (first is null)
                first = seg;
            else
                current!.SetNext(seg);
            current = seg;
        }
        return new ReadOnlySequence<byte>(first!, 0, current!, current!.Memory.Length);
    }

    private sealed class ChunkSegment : ReadOnlySequenceSegment<byte>
    {
        public ChunkSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public void SetNext(ChunkSegment next)
        {
            next.RunningIndex = RunningIndex + Memory.Length;
            Next = next;
        }
    }

    private sealed class LxmlInteropFactAttribute : TestAttribute, IApplyToTest
    {
        public new void ApplyToTest(Test test)
        {
            base.ApplyToTest(test);
            string? py = SignXmlInteropTests.TryProbeSignXmlPython(out bool explicitEnv);
            if (!explicitEnv && py is null)
            {
                test.RunState = RunState.Ignored;
                test.Properties.Set(PropertyNames.SkipReason, "Python lxml/SignXML interop runtime not provisioned (set STX_SIGNXML_PYTHON to require).");
            }
        }
    }
}
