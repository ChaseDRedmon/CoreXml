using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8XmlWriterS1bPerfTests
{
    private sealed class CountingBufferWriter : IBufferWriter<byte>
    {
        private readonly ArrayBufferWriter<byte> _inner = new();
        public int GetSpanCalls { get; private set; }
        public int AdvanceCalls { get; private set; }
        public ReadOnlySpan<byte> WrittenSpan => _inner.WrittenSpan;
        public string WrittenText => Encoding.UTF8.GetString(_inner.WrittenSpan);

        public void Reset()
        {
            _inner.Clear();
            GetSpanCalls = 0;
            AdvanceCalls = 0;
        }

        public void Advance(int count)
        {
            AdvanceCalls++;
            _inner.Advance(count);
        }

        public Memory<byte> GetMemory(int sizeHint = 0) => _inner.GetMemory(sizeHint);

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            GetSpanCalls++;
            return _inner.GetSpan(sizeHint);
        }
    }

    private sealed class UndersizedBufferWriter : IBufferWriter<byte>
    {
        private readonly byte[] _tiny = new byte[2];
        public void Advance(int count) { }
        public Memory<byte> GetMemory(int sizeHint = 0) => _tiny;
        public Span<byte> GetSpan(int sizeHint = 0) => _tiny;
    }

    [Test]
    [NonParallelizable]
    public void NonNamespace_AttributeUtf8_UpTo8Attrs_AllocatesZeroBytes()
    {
        var sink = new ArrayBufferWriter<byte>(4096);
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 16, maxDocumentBytes: 65536, namespaceMode: false);

        static void WriteBatch(Utf8XmlWriter w, ArrayBufferWriter<byte> s)
        {
            s.Clear();
            w.Reset();
            w.StartElementUtf8("root"u8);
            for (int i = 0; i < 16; i++)
            {
                w.StartElementUtf8("item"u8);
                w.AttributeUtf8("a0"u8, "v0"u8);
                w.AttributeUtf8("a1"u8, "v1"u8);
                w.AttributeUtf8("a2"u8, "v2"u8);
                w.AttributeUtf8("a3"u8, "v3"u8);
                w.AttributeUtf8("a4"u8, "v4"u8);
                w.AttributeUtf8("a5"u8, "v5"u8);
                w.AttributeUtf8("a6"u8, "v6"u8);
                w.AttributeUtf8("é7"u8, "w&7"u8);
                w.EndElement();
            }
            w.EndElement();
            w.Complete();
        }

        // Warm up arena, element list capacity, and Tier-1 JIT, retrying up to 5 windows
        // so one-time Debug/TieredCompilation stubs cannot flake while real per-call allocations fail every window.
        long minAllocated = long.MaxValue;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            for (int i = 0; i < 40; i++)
                WriteBatch(writer, sink);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int iter = 0; iter < 50; iter++)
                WriteBatch(writer, sink);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < minAllocated)
                minAllocated = allocated;
            if (minAllocated == 0)
                break;
        }

        minAllocated.ShouldBe(0);
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldContain("é7=\"w&amp;7\"", Shouldly.Case.Sensitive);
    }

    [Test]
    public void NonNamespace_DuplicateDetection_AllCombinations()
    {
        // UTF-8 + UTF-8 (ASCII)
        AssertDuplicate(w =>
        {
            w.AttributeUtf8("dup"u8, "1"u8);
            w.AttributeUtf8("dup"u8, "2"u8);
        });

        // UTF-8 + UTF-8 (non-ASCII)
        AssertDuplicate(w =>
        {
            w.AttributeUtf8("café"u8, "1"u8);
            w.AttributeUtf8("café"u8, "2"u8);
        });

        // string + UTF-8 (ASCII and non-ASCII)
        AssertDuplicate(w =>
        {
            w.Attribute("dup", "1");
            w.AttributeUtf8("dup"u8, "2"u8);
        });
        AssertDuplicate(w =>
        {
            w.Attribute("café", "1");
            w.AttributeUtf8("café"u8, "2"u8);
        });

        // UTF-8 + string (ASCII and non-ASCII)
        AssertDuplicate(w =>
        {
            w.AttributeUtf8("dup"u8, "1"u8);
            w.Attribute("dup", "2");
        });
        AssertDuplicate(w =>
        {
            w.AttributeUtf8("café"u8, "1"u8);
            w.Attribute("café", "2");
        });

        // XmlEncodedText + UTF-8 and UTF-8 + XmlEncodedText
        var enc = XmlEncodedText.EncodeName("encAttr");
        AssertDuplicate(w =>
        {
            w.AttributeUtf8(enc, "1"u8);
            w.AttributeUtf8("encAttr"u8, "2"u8);
        });
        AssertDuplicate(w =>
        {
            w.AttributeUtf8("encAttr"u8, "1"u8);
            w.AttributeUtf8(enc, "2"u8);
        });

        // Long (>256 B) non-ASCII mixed duplicate check (exercises rented buffer in cold helper).
        string longName = new string('é', 140); // 280 UTF-8 bytes
        byte[] longNameUtf8 = Encoding.UTF8.GetBytes(longName);
        AssertDuplicate(w =>
        {
            w.Attribute(longName, "1");
            w.AttributeUtf8(longNameUtf8, "2"u8);
        }, maxNameLength: 256);
        AssertDuplicate(w =>
        {
            w.AttributeUtf8(longNameUtf8, "1"u8);
            w.Attribute(longName, "2");
        }, maxNameLength: 256);
    }
    [TestCase(0)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(19)]
    public void NonNamespace_SpillPast8_DetectsDuplicatesAtIndex(int duplicateTargetIndex)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 32, maxDocumentBytes: 8192, namespaceMode: false);
        writer.StartElementUtf8("r"u8);
        for (int i = 0; i < 20; i++)
        {
            if (i % 2 == 0)
                writer.AttributeUtf8(Encoding.UTF8.GetBytes($"a{i}"), "v"u8);
            else
                writer.Attribute($"a{i}", "v");
        }

        byte[] dup = Encoding.UTF8.GetBytes($"a{duplicateTargetIndex}");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.AttributeUtf8(dup, "again"u8));

        // Reset after fault allows reusing the same names on a new document.
        sink.Clear();
        writer.Reset();
        writer.StartElementUtf8("r"u8);
        writer.AttributeUtf8(dup, "ok"u8);
        writer.EndElement();
        writer.Complete();
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe($"<r a{duplicateTargetIndex}=\"ok\"/>");
    }

    [Test]
    public void NonNamespace_SpillAt9th_Utf8ThenDuplicateStringAt8th_AndQuotaEnforcement()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 8192, namespaceMode: false);
        writer.StartElementUtf8("r"u8);
        for (int i = 0; i < 8; i++)
            writer.AttributeUtf8(Encoding.UTF8.GetBytes($"k{i}"), "v"u8);

        // Quota enforced before spill.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.AttributeUtf8("k8"u8, "v"u8));

        // Consecutive element resets small list and arena cleanly.
        var sink2 = new ArrayBufferWriter<byte>();
        using var writer2 = new Utf8XmlWriter(sink2, maxDepth: 8, maxNameLength: 64, maxAttributes: 16, maxDocumentBytes: 8192, namespaceMode: false);
        writer2.StartElementUtf8("r"u8);
        writer2.StartElementUtf8("c"u8);
        writer2.AttributeUtf8("k0"u8, "1"u8);
        writer2.EndElement();
        writer2.StartElementUtf8("c"u8);
        writer2.AttributeUtf8("k0"u8, "2"u8);
        writer2.AttributeUtf8("k1"u8, "3"u8);
        writer2.EndElement();
        writer2.EndElement();
        writer2.Complete();
        Encoding.UTF8.GetString(sink2.WrittenSpan).ShouldBe("<r><c k0=\"1\"/><c k0=\"2\" k1=\"3\"/></r>");

        // 8 UTF-8 attrs, then 9th is duplicate string of index 0.
        var sink3 = new ArrayBufferWriter<byte>();
        using var writer3 = new Utf8XmlWriter(sink3, maxDepth: 8, maxNameLength: 64, maxAttributes: 16, maxDocumentBytes: 8192, namespaceMode: false);
        writer3.StartElementUtf8("r"u8);
        for (int i = 0; i < 8; i++)
            writer3.AttributeUtf8(Encoding.UTF8.GetBytes($"k{i}"), "v"u8);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer3.Attribute("k0", "dup"));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void AttributeUtf8_XmlEncodedText_CoversValuesEscapingAndNonAscii(bool namespaceMode)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 16, maxDocumentBytes: 4096, namespaceMode);

        var emptyName = XmlEncodedText.EncodeName("empty");
        var escName = XmlEncodedText.EncodeName("esc");
        var uniName = XmlEncodedText.EncodeName("café");

        writer.StartElement("root");
        writer.AttributeUtf8(emptyName, ""u8);
        writer.AttributeUtf8(escName, "<>&\"\r\n\t"u8);
        writer.AttributeUtf8(uniName, "αβγ"u8);
        writer.EndElement();
        writer.Complete();

        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe(            "<root empty=\"\" esc=\"&lt;&gt;&amp;&quot;&#xD;&#xA;&#x9;\" café=\"αβγ\"/>");
    }

    [Test]
    public void AttributeUtf8_XmlEncodedText_NamespaceDeclarationsAndGuards()
    {
        // xmlns rejected on ns=false
        {
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024, namespaceMode: false);
            writer.StartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.AttributeUtf8(XmlEncodedText.EncodeName("xmlns"), "urn:x"u8));
        }
        // xmlns:p rejected on ns=false
        {
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024, namespaceMode: false);
            writer.StartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.AttributeUtf8(XmlEncodedText.EncodeQName("xmlns:p"), "urn:x"u8));
        }
        // xmlns and xmlns:p accepted on ns=true
        {
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024, namespaceMode: true);
            var defDecl = XmlEncodedText.EncodeName("xmlns");
            var pDecl = XmlEncodedText.EncodeQName("xmlns:p");
            var pAttr = XmlEncodedText.EncodeQName("p:k");
            writer.StartElement("root");
            writer.AttributeUtf8(defDecl, "urn:def"u8);
            writer.AttributeUtf8(pDecl, "urn:p"u8);
            writer.AttributeUtf8(pAttr, "v"u8);
            writer.EndElement();
            writer.Complete();
            Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<root xmlns=\"urn:def\" xmlns:p=\"urn:p\" p:k=\"v\"/>");
        }
        // default(XmlEncodedText) guard
        {
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024, namespaceMode: false);
            writer.StartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.AttributeUtf8(default(XmlEncodedText), "v"u8));
        }
        // maxNameLength guard
        {
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 3, maxAttributes: 8, maxDocumentBytes: 1024, namespaceMode: false);
            writer.StartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.AttributeUtf8(XmlEncodedText.EncodeName("abcd"), "v"u8));
        }
        // maxAttributes guard
        {
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 1, maxDocumentBytes: 1024, namespaceMode: true);
            writer.StartElement("r");
            writer.AttributeUtf8(XmlEncodedText.EncodeName("a"), "1"u8);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.AttributeUtf8(XmlEncodedText.EncodeName("b"), "2"u8));
        }
        // maxDocumentBytes guard
        {
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 8, namespaceMode: false);
            writer.StartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.AttributeUtf8(XmlEncodedText.EncodeName("a"), "123456"u8));
        }
        // maxPendingTagBytes guard
        {
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024,
                namespaceMode: true, lexicalMode: false, maxPendingTagBytes: 10);
            writer.StartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.AttributeUtf8(XmlEncodedText.EncodeName("attr"), "12345"u8));
        }
        // Fourth Edition rejects Fifth-only name (e.g. U+02C2 / U+037F / U+10000)
        {
            var fifthOnly = XmlEncodedText.EncodeName("\u037F");
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink, Xml10Edition.Fourth, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024);
            writer.StartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.AttributeUtf8(fifthOnly, "v"u8));
        }
        // XML 1.1 escapes restricted chars and NEL/LS
        {
            var sink = new ArrayBufferWriter<byte>();
            var options = new XmlWriterOptions
            {
                XmlVersion = XmlVersion.Xml11,
                NamespaceMode = true,
                MaxDepth = 8,
                MaxNameLength = 64,
                MaxAttributes = 8,
                MaxDocumentBytes = 1024,
            };
            using var writer = new Utf8XmlWriter(sink, options);
            writer.StartElement("r");
            writer.AttributeUtf8(XmlEncodedText.EncodeName("a"), new byte[] { 0x01, 0xC2, 0x85, 0xE2, 0x80, 0xA8 });
            writer.EndElement();
            writer.Complete();
            Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<r a=\"&#x1;&#x85;&#x2028;\"/>");
        }
        // Deferred automatic declarations ordering preserved
        {
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024,
                namespaceMode: true, lexicalMode: false, maxPendingTagBytes: 1024, deferAutomaticDeclarations: true);
            writer.StartElement("p:r");
            writer.AutomaticNamespaceDeclaration("xmlns:p", "urn:p");
            writer.AttributeUtf8(XmlEncodedText.EncodeName("a"), "1"u8);
            writer.EndElement();
            writer.Complete();
            Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<p:r a=\"1\" xmlns:p=\"urn:p\"/>");
        }
    }
    [TestCase(2)]
    [TestCase(4)]
    [TestCase(10)]
    public void NamespaceMode_MultipleUnprefixedRegularAttrs_FastPathPreservesInvariants(int attrCount)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 16, maxDocumentBytes: 4096, namespaceMode: true);
        writer.StartElement("root");
        writer.Attribute("xmlns", "urn:default");
        writer.StartElement("child");
        for (int i = 0; i < attrCount; i++)
            writer.AttributeUtf8(Encoding.UTF8.GetBytes($"a{i}"), Encoding.UTF8.GetBytes($"v{i}"));
        writer.EndElement();
        writer.EndElement();
        writer.Complete();

        var expected = new StringBuilder("<root xmlns=\"urn:default\"><child");
        for (int i = 0; i < attrCount; i++)
            expected.Append(CultureInfo.InvariantCulture, $" a{i}=\"v{i}\"");
        expected.Append("/></root>");
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe(expected.ToString());

        // Reserved xmlns element prefix still rejected even with unprefixed regular attributes.
        var sink2 = new ArrayBufferWriter<byte>();
        using var writer2 = new Utf8XmlWriter(sink2, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024, namespaceMode: true);
        writer2.StartElement("xmlns:bad");
        writer2.AttributeUtf8("a"u8, "1"u8);
        writer2.AttributeUtf8("b"u8, "2"u8);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => writer2.EndElement());

        // Prefixed attributes bound to same URI still catch duplicate expanded attribute.
        var sink3 = new ArrayBufferWriter<byte>();
        using var writer3 = new Utf8XmlWriter(sink3, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024, namespaceMode: true);
        writer3.StartElement("root");
        writer3.Attribute("xmlns:p1", "urn:same");
        writer3.Attribute("xmlns:p2", "urn:same");
        writer3.AttributeUtf8("p1:a"u8, "1"u8);
        writer3.AttributeUtf8("p2:a"u8, "2"u8);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => writer3.EndElement());
    }

    [Test]
    public void NamespaceMode_MixedUtf16AndUtf8_ColdComparisonWorksForLongNonAscii()
    {
        string longName = new string('é', 140); // 280 UTF-8 bytes
        byte[] longNameUtf8 = Encoding.UTF8.GetBytes(longName);

        var sink1 = new ArrayBufferWriter<byte>();
        using var w1 = new Utf8XmlWriter(sink1, maxDepth: 8, maxNameLength: 256, maxAttributes: 8, maxDocumentBytes: 4096, namespaceMode: true);
        w1.StartElement("r");
        w1.Attribute(longName, "1");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w1.AttributeUtf8(longNameUtf8, "2"u8));

        var sink2 = new ArrayBufferWriter<byte>();
        using var w2 = new Utf8XmlWriter(sink2, maxDepth: 8, maxNameLength: 256, maxAttributes: 8, maxDocumentBytes: 4096, namespaceMode: true);
        w2.StartElement("r");
        w2.AttributeUtf8(longNameUtf8, "1"u8);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w2.Attribute(longName, "2"));
    }
    [TestCase(1022)]
    [TestCase(1023)]
    [TestCase(1024)]
    public void WriteStartTagUtf8_Boundary1023_ExactOutputAndFusedCalls(int nameLen)
    {
        var sink = new CountingBufferWriter();
        byte[] name = Encoding.UTF8.GetBytes(new string('a', nameLen));
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 2048, maxAttributes: 8, maxDocumentBytes: 8192, namespaceMode: false);

        writer.StartElementUtf8(name);
        sink.GetSpanCalls.ShouldBe(nameLen <= 1023 ? 1 : 2);
        sink.WrittenText.ShouldBe("<" + new string('a', nameLen));

        writer.EndElement();
        writer.Complete();
        sink.WrittenText.ShouldBe("<" + new string('a', nameLen) + "/>");
    }
    [TestCase(1018,1,false,1)] // 4 + 1018 + 1 = 1023 (fused)
    [TestCase(1019,1,false,1)] // 4 + 1019 + 1 = 1024 (fused)
    [TestCase(1020,1,false,5)] // 4 + 1020 + 1 = 1025 (fallback)
    [TestCase(1015,1,true,1)]  // 4 + 1015 + 5 (&amp;) = 1024 (fused)
    [TestCase(1016,1,true,5)]  // 4 + 1016 + 5 (&amp;) = 1025 (fallback)
    public void NonNamespace_AttributeUtf8_FusedWriteBoundary1024(int nameLen, int plainTailLen, bool includeAmp, int expectedGetSpanCalls)
    {
        var sink = new CountingBufferWriter();
        byte[] name = Encoding.UTF8.GetBytes(new string('n', nameLen));
        string rawVal = (includeAmp ? "&" : "") + new string('v', includeAmp ? plainTailLen - 1 : plainTailLen);
        byte[] val = Encoding.UTF8.GetBytes(rawVal);

        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 2048, maxAttributes: 8, maxDocumentBytes: 8192, namespaceMode: false);
        writer.StartElementUtf8("r"u8);
        sink.Reset();

        writer.AttributeUtf8(name, val);
        sink.GetSpanCalls.ShouldBe(expectedGetSpanCalls);
        string expectedVal = rawVal.Replace("&", "&amp;", StringComparison.Ordinal);
        sink.WrittenText.ShouldBe($" {new string('n', nameLen)}=\"{expectedVal}\"");

        writer.EndElement();
        writer.Complete();
    }

    [Test]
    public void FusedPaths_RespectUndersizedSinkAndQuota()
    {
        using var w1 = new Utf8XmlWriter(new UndersizedBufferWriter(), maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w1.StartElementUtf8("root"u8));

        using var w2 = new Utf8XmlWriter(new UndersizedBufferWriter(), maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 1024);
        w2.StartElementUtf8("r"u8);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w2.AttributeUtf8("a"u8, "b"u8));

        var sink = new ArrayBufferWriter<byte>();
        using var w3 = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 5);
        w3.StartElementUtf8("r"u8); // 2 bytes
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w3.AttributeUtf8("a"u8, ""u8)); // needs 5 more bytes
    }
    [TestCase("a",true,true)]
    [TestCase("abc_123-x.y",true,true)]
    [TestCase("café",true,false)]
    [TestCase("日本語",true,false)]
    [TestCase("1abc",false,true)]
    [TestCase("a:b",false,true)]
    [TestCase("a!é",false,false)]
    [TestCase("é!a",false,false)]
    [TestCase("",false,true)]
    public void XmlNameCharacters_IsUtf8NCName_OutIsAsciiMatchesAsciiIsValid(string input, bool expectedValid, bool expectedAscii)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        bool valid = XmlNameCharacters.IsUtf8NCName(bytes, fourthEdition: false, out bool isAscii);
        valid.ShouldBe(expectedValid);
        isAscii.ShouldBe(expectedAscii);
        isAscii.ShouldBe(Ascii.IsValid(bytes));
    }
    [TestCase("p:local",true,1,true)]
    [TestCase("local",true,-1,true)]
    [TestCase("p:café",true,1,false)]
    [TestCase("é:local",true,2,false)]
    [TestCase(":local",false,-1,true)]
    [TestCase(":café",false,-1,false)]
    [TestCase("p:",false,-1,true)]
    [TestCase("é:",false,-1,false)]
    [TestCase("1:local",false,-1,true)]
    [TestCase("1:café",false,-1,false)]
    [TestCase("p:1",false,-1,true)]
    [TestCase("p:1é",false,-1,false)]
    [TestCase("é:1",false,-1,false)]
    public void XmlNameCharacters_TryValidateUtf8QName_OutIsAsciiMatchesAsciiIsValid(
        string input, bool expectedValid, int expectedColon, bool expectedAscii)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        bool valid = XmlNameCharacters.TryValidateUtf8QName(bytes, fourthEdition: false, out int colon, out bool isAscii);
        valid.ShouldBe(expectedValid);
        colon.ShouldBe(expectedColon);
        isAscii.ShouldBe(expectedAscii);
        isAscii.ShouldBe(Ascii.IsValid(bytes));
    }

    private static void AssertDuplicate(Action<Utf8XmlWriter> action, int maxNameLength = 64)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: maxNameLength, maxAttributes: 16, maxDocumentBytes: 8192, namespaceMode: false);
        writer.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => action(writer));
    }
}
