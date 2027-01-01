using System.Buffers;
using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class NamespaceInheritedWriter1498Tests
{
    [Test]
    public void WriteInheritedDeclarations_MultiDepth_DeclarationOrderAndShadowing()
    {
        using var resolver = new Utf8XmlNamespaceResolver();
        resolver.PushScope(); // depth 1
        resolver.Declare(""u8, "urn:default:outer"u8);
        resolver.Declare("a"u8, "urn:a:v1"u8);
        resolver.Declare("b"u8, "urn:b:v1"u8);

        resolver.PushScope(); // depth 2
        resolver.Declare("a"u8, "urn:a:v2"u8); // shadows outer a
        resolver.Declare("c"u8, "urn:c&<v>\"1\t\r\n"u8);

        resolver.PushScope(); // depth 3 (target)
        resolver.Declare("b"u8, "urn:b:local"u8); // locally declared -> omitted from inherited

        var buf = new ArrayBufferWriter<byte>();
        int count = resolver.WriteInheritedDeclarations(buf, targetDepth: 3);

        count.ShouldBe(3);
        Encoding.UTF8.GetString(buf.WrittenSpan).ShouldBe(
            " xmlns=\"urn:default:outer\" xmlns:a=\"urn:a:v2\" xmlns:c=\"urn:c&amp;&lt;v&gt;&quot;1&#x9;&#xD;&#xA;\"");

        // targetDepth <= 1 writes nothing
        buf.Clear();
        resolver.WriteInheritedDeclarations(buf, targetDepth: 1).ShouldBe(0);
        buf.WrittenCount.ShouldBe(0);
    }

    [Test]
    public void WriteInheritedDeclarations_NestedDefaultUndeclaration_ShadowsOuterDefault()
    {
        using var resolver = new Utf8XmlNamespaceResolver();
        resolver.PushScope(); // depth 1
        resolver.Declare(""u8, "urn:outer"u8);
        resolver.Declare("p"u8, "urn:p"u8);

        resolver.PushScope(); // depth 2: undeclares default namespace
        resolver.Declare(""u8, ""u8);

        resolver.PushScope(); // depth 3 (target)

        var buf = new ArrayBufferWriter<byte>();
        int count = resolver.WriteInheritedDeclarations(buf, targetDepth: 3);

        count.ShouldBe(1);
        Encoding.UTF8.GetString(buf.WrittenSpan).ShouldBe(" xmlns:p=\"urn:p\"");
    }

    [Test]
    public void WriteInheritedDeclarations_Over64AncestorBindings_UsesPooledFallbackCleanly()
    {
        using var resolver = new Utf8XmlNamespaceResolver();
        resolver.PushScope(); // depth 1
        for (int i = 0; i < 80; i++)
            resolver.Declare($"p{i}", $"urn:ns:{i}");
        resolver.PushScope(); // depth 2 (target)
        resolver.Declare("p0", "urn:local:0");

        var buf = new ArrayBufferWriter<byte>();
        int count = resolver.WriteInheritedDeclarations(buf, targetDepth: 2);
        count.ShouldBe(79);
        string text = Encoding.UTF8.GetString(buf.WrittenSpan);
        text.ShouldNotContain("xmlns:p0=");
        text.ShouldContain(" xmlns:p1=\"urn:ns:1\"");
        text.ShouldContain(" xmlns:p79=\"urn:ns:79\"");
    }

    [Test]
    public void WriteDeclaration_And_WriteAttributeFragment_ValidateEscapingLargeValuesAndRejectInvalidInputs()
    {
        var buf = new ArrayBufferWriter<byte>();
        Utf8XmlNamespaceResolver.WriteDeclaration(buf, ""u8, "urn:def"u8);
        Utf8XmlNamespaceResolver.WriteDeclaration(buf, "ns".AsSpan(), "urn:a&b".AsSpan());
        Utf8XmlWriter.WriteAttributeFragment(buf, "xml".AsSpan(), "lang".AsSpan(), "en-US".AsSpan());
        Utf8XmlWriter.WriteAttributeFragment(buf, "".AsSpan(), "id".AsSpan(), "v\"1".AsSpan());
        Utf8XmlWriter.WriteAttributeFragment(buf, "x:y"u8, "ok"u8);

        Encoding.UTF8.GetString(buf.WrittenSpan).ShouldBe(
            " xmlns=\"urn:def\" xmlns:ns=\"urn:a&amp;b\" xml:lang=\"en-US\" id=\"v&quot;1\" x:y=\"ok\"");

        // Large > 1024 B streaming fragment path
        string largeVal = new string('a', 1500) + "&" + new string('b', 1500);
        buf.Clear();
        Utf8XmlWriter.WriteAttributeFragment(buf, "xml".AsSpan(), "base".AsSpan(), largeVal.AsSpan());
        Encoding.UTF8.GetString(buf.WrittenSpan).ShouldBe(
            " xml:base=\"" + new string('a', 1500) + "&amp;" + new string('b', 1500) + "\"");

        // Invalid names, reserved namespace misuse, invalid XML control char, and unpaired surrogate fail closed
        Should.Throw<ArgumentException>(() => Utf8XmlNamespaceResolver.WriteDeclaration(buf, "xmlns"u8, "urn:bad"u8));
        Should.Throw<ArgumentException>(() => Utf8XmlNamespaceResolver.WriteDeclaration(buf, "bad name"u8, "urn:bad"u8));
        Should.Throw<ArgumentException>(() => Utf8XmlNamespaceResolver.WriteDeclaration(buf, "p"u8, ""u8));
        Should.Throw<ArgumentException>(() => Utf8XmlWriter.WriteAttributeFragment(buf, "bad:name:2"u8, "v"u8));
        Should.Throw<ArgumentException>(() => Utf8XmlWriter.WriteAttributeFragment(buf, "k"u8, [0x01]));
        Should.Throw<ArgumentException>(() => Utf8XmlWriter.WriteAttributeFragment(buf, "".AsSpan(), "k".AsSpan(), "bad\uD800".AsSpan()));
        Should.Throw<ArgumentException>(() => Utf8XmlNamespaceResolver.WriteDeclaration(buf, "p".AsSpan(), "urn:\uD800".AsSpan()));

        // Disposed guard
        var disposed = new Utf8XmlNamespaceResolver();
        disposed.Dispose();
        Should.Throw<ObjectDisposedException>(() => disposed.WriteInheritedDeclarations(buf, targetDepth: 2));
    }

    [Test]
    public void WriteInheritedDeclarations_Xml11PrefixUndeclaration_And_DescendantExclusion_And_Guards()
    {
        // XML 1.1 prefix undeclaration shadows outer prefix without emitting xmlns:p=""
        using (var xml11 = new Utf8XmlNamespaceResolver(maxBindings: 64, XmlVersion.Xml11))
        {
            xml11.PushScope(); // depth 1
            xml11.Declare("p"u8, "urn:outer"u8);
            xml11.PushScope(); // depth 2
            xml11.Declare("p"u8, ""u8);
            xml11.PushScope(); // depth 3 (target)

            var buf = new ArrayBufferWriter<byte>();
            xml11.WriteInheritedDeclarations(buf, targetDepth: 3).ShouldBe(0);
            buf.WrittenCount.ShouldBe(0);
        }

        // Descendant bindings (Depth > targetDepth) must NOT shadow ancestor bindings for targetDepth
        using (var resolver = new Utf8XmlNamespaceResolver())
        {
            resolver.PushScope(); // depth 1
            resolver.Declare("p"u8, "urn:outer"u8);
            resolver.Declare(""u8, "urn:def:outer"u8);
            resolver.PushScope(); // depth 2 (target — declares neither p nor default)
            resolver.PushScope(); // depth 3 (child — declares both p and default)
            resolver.Declare("p"u8, "urn:child"u8);
            resolver.Declare(""u8, "urn:def:child"u8);

            var buf = new ArrayBufferWriter<byte>();
            int count = resolver.WriteInheritedDeclarations(buf, targetDepth: 2);
            count.ShouldBe(2);
            Encoding.UTF8.GetString(buf.WrittenSpan).ShouldBe(" xmlns:p=\"urn:outer\" xmlns=\"urn:def:outer\"");

            // Argument guards
            Should.Throw<ArgumentNullException>(() => resolver.WriteInheritedDeclarations(null!, targetDepth: 2));
            Should.Throw<ArgumentOutOfRangeException>(() => resolver.WriteInheritedDeclarations(buf, targetDepth: 0));
            Should.Throw<ArgumentOutOfRangeException>(() => resolver.WriteInheritedDeclarations(buf, targetDepth: -1));
        }
    }

    [Test]
    public void WriteDeclaration_And_WriteAttributeFragment_SecurityEdgeCases_ChunkBoundaries_And_UndersizedSink()
    {
        var buf = new ArrayBufferWriter<byte>();

        // Valid default undeclaration and valid xml namespace declaration
        Utf8XmlNamespaceResolver.WriteDeclaration(buf, ""u8, ""u8);
        Utf8XmlNamespaceResolver.WriteDeclaration(buf, "xml"u8, "http://www.w3.org/XML/1998/namespace"u8);
        Encoding.UTF8.GetString(buf.WrittenSpan).ShouldBe(" xmlns=\"\" xmlns:xml=\"http://www.w3.org/XML/1998/namespace\"");

        // Invalid reserved namespace declarations fail closed
        Should.Throw<ArgumentException>(() => Utf8XmlNamespaceResolver.WriteDeclaration(buf, "xml"u8, "urn:wrong"u8));
        Should.Throw<ArgumentException>(() => Utf8XmlNamespaceResolver.WriteDeclaration(buf, "foo"u8, "http://www.w3.org/XML/1998/namespace"u8));
        Should.Throw<ArgumentException>(() => Utf8XmlNamespaceResolver.WriteDeclaration(buf, ""u8, "http://www.w3.org/2000/xmlns/"u8));

        // Invalid QNames
        foreach (string badName in new[] { "", ":a", "a:", "a b", "a=b", "a\"b", "a<b", "a>b" })
            Should.Throw<ArgumentException>(() => Utf8XmlWriter.WriteAttributeFragment(buf, Encoding.UTF8.GetBytes(badName), "v"u8));

        // Invalid XML characters and malformed UTF-8
        Should.Throw<ArgumentException>(() => Utf8XmlWriter.WriteAttributeFragment(buf, "k"u8, [0x00]));
        Should.Throw<ArgumentException>(() => Utf8XmlWriter.WriteAttributeFragment(buf, "k"u8, [0xEF, 0xBF, 0xBE])); // U+FFFE
        Should.Throw<ArgumentException>(() => Utf8XmlWriter.WriteAttributeFragment(buf, "k"u8, [0xEF, 0xBF, 0xBF])); // U+FFFF
        Should.Throw<ArgumentException>(() => Utf8XmlWriter.WriteAttributeFragment(buf, "k"u8, [0xE2, 0x82])); // truncated UTF-8

        // > 128-byte prefix exercises rented name buffer path
        string longPrefix = "p" + new string('x', 160);
        buf.Clear();
        Utf8XmlNamespaceResolver.WriteDeclaration(buf, longPrefix.AsSpan(), "urn:long".AsSpan());
        Encoding.UTF8.GetString(buf.WrittenSpan).ShouldBe($" xmlns:{longPrefix}=\"urn:long\"");

        // > 4096-byte multi-byte UTF-8 value straddling the 4096-byte chunk boundary never splits a UTF-8 scalar across Advance()
        // 4095 ASCII 'a' + 3-byte '中' (bytes 4095..4097) + tail 'z'
        string multiByteStraddle = new string('a', 4095) + "中" + new string('z', 200);
        var chunkVerifier = new Exact4096ChunkingWriter();
        Utf8XmlWriter.WriteAttributeFragment(chunkVerifier, "xml".AsSpan(), "lang".AsSpan(), multiByteStraddle.AsSpan());
        chunkVerifier.AllChunksValidUtf8.ShouldBeTrue();
        chunkVerifier.GetFullString().ShouldBe($" xml:lang=\"{multiByteStraddle}\"");

        // Faulty undersized IBufferWriter<byte> fails closed immediately with InvalidOperationException (no infinite loop)
        var undersized = new UndersizedBufferWriter();
        byte[] largeAscii = new byte[2048];
        Array.Fill(largeAscii, (byte)'a');
        Should.Throw<InvalidOperationException>(() => Utf8XmlWriter.WriteAttributeFragment(undersized, "k"u8, "v"u8));
        Should.Throw<InvalidOperationException>(() => Utf8XmlWriter.WriteAttributeFragment(undersized, "k"u8, largeAscii));
    }

    private sealed class Exact4096ChunkingWriter : IBufferWriter<byte>
    {
        private readonly List<byte> _output = [];
        private readonly byte[] _buf = new byte[4096];
        private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        public bool AllChunksValidUtf8 { get; private set; } = true;

        public void Advance(int count)
        {
            if (count > 0)
            {
                try { _ = s_strictUtf8.GetCharCount(_buf, 0, count); }
                catch (DecoderFallbackException) { AllChunksValidUtf8 = false; }
                _output.AddRange(_buf.AsSpan(0, count));
            }
        }

        public Memory<byte> GetMemory(int sizeHint = 0) => _buf.AsMemory(0, Math.Max(sizeHint, 4096));
        public Span<byte> GetSpan(int sizeHint = 0) => _buf.AsSpan(0, Math.Max(sizeHint, 4096));
        public string GetFullString() => Encoding.UTF8.GetString(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_output));
    }

    private sealed class UndersizedBufferWriter : IBufferWriter<byte>
    {
        public void Advance(int count) { }
        public Memory<byte> GetMemory(int sizeHint = 0) => Memory<byte>.Empty;
        public Span<byte> GetSpan(int sizeHint = 0) => Span<byte>.Empty;
    }
}
