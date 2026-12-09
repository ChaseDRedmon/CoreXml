using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;
using W = System.Text.Xml.Utf8XmlWriter;

namespace SystemTextXml.Tests;

public sealed class Utf8NamespaceUriIdentityTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private static W Writer(ArrayBufferWriter<byte> sink) => new(sink, 16, 64, 64, 1_000_000, namespaceMode: true);
    private static string Copy(string value) => new(value.ToCharArray());

    [Fact]
    public void Internal_binding_representative_lasts_until_last_declaration_and_no_longer()
    {
        var scope = new System.Text.Xml.Utf8XmlNamespaceScope();
        string first = Copy("urn:test"), alias = Copy(first), next = Copy(first);
        scope.Push("a:r", [new("xmlns:a", first), new("xmlns:b", alias)]);
        scope.Push("c:e", [new("xmlns:c", alias)]);
        Assert.Same(first, scope.ElementNamespace);
        scope.Pop();
        Assert.Throws<FormatException>(() => scope.Push("e", [new("xmlns:c", alias), new("c:v", "1"), new("b:v", "2")]));
        Assert.Same(first, scope.AttributeNamespace("b:v"));
        scope.Pop();
        // A leaked count from the child, failed push or alias would resurrect first.
        scope.Push("x:r", [new("xmlns:x", next)]);
        Assert.Same(next, scope.ElementNamespace);
        scope.Pop();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Equal_separately_allocated_uris_reject_duplicate_expanded_attributes(bool inherited)
    {
        string first = Copy("urn:identity:é"), second = Copy(first);
        Assert.Equal(first, second);
        Assert.NotSame(first, second);
        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("r"); writer.Attribute("xmlns:p", first);
        if (inherited) { writer.Text(""); writer.StartElement("c"); }
        writer.Attribute("xmlns:q", second);
        writer.Attribute("p:a", "1"); writer.Attribute("q:a", "2");
        string committed = inherited ? "<r xmlns:p=\"" + first + "\">" : "";
        Assert.Throws<FormatException>(() => writer.EndElement());
        Assert.Equal(committed, Encoding.UTF8.GetString(sink.WrittenSpan));
        Assert.Equal((long)Encoding.UTF8.GetByteCount(committed), writer.BytesWritten);
        Assert.Throws<InvalidOperationException>(() => writer.Complete());

        string xml = inherited
            ? $"<r xmlns:p='{first}'><c xmlns:q='{second}' p:a='1' q:a='2'/></r>"
            : $"<r xmlns:p='{first}' xmlns:q='{second}' p:a='1' q:a='2'/>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R(namespaceAware: true);
            Assert.Throws<FormatException>(() =>
            {
                reader.Feed(bytes.AsSpan(0, split), false, out _);
                reader.Feed(bytes.AsSpan(split), true, out _);
            });
            Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty, true, out _));
        }
        using var native = XmlReader.Create(new StringReader(xml));
        Assert.Throws<XmlException>(() => { while (native.Read()) { } });
    }

    [Fact]
    public void Shadow_reset_restore_and_empty_siblings_preserve_actual_namespace_events()
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("r"); writer.Attribute("xmlns", "urn:default"); writer.Attribute("xmlns:p", Copy("urn:outer"));
        writer.StartElement("c"); writer.Attribute("xmlns", ""); writer.Attribute("xmlns:p", Copy("urn:inner"));
        writer.Attribute("xmlns:q", Copy("urn:outer"));
        writer.Attribute("p:a", "1"); writer.Attribute("q:a", "2"); writer.Attribute("a", "3");
        writer.Attribute("xml:lang", "en");
        writer.StartElement("p:x"); writer.EndElement(); writer.EndElement();
        writer.StartElement("p:empty"); writer.Attribute("xmlns", ""); writer.Attribute("xmlns:p", Copy("urn:temporary")); writer.EndElement();
        writer.StartElement("reset"); writer.Attribute("xmlns", ""); writer.EndElement();
        writer.StartElement("p:restored"); writer.Attribute("p:a", "4"); writer.Attribute("a", "5"); writer.EndElement();
        writer.StartElement("default"); writer.Attribute("xml:lang", "fr"); writer.EndElement();
        writer.StartElement("xml:implicit"); writer.EndElement();
        writer.EndElement(); writer.Complete();
        string[] expected = {
            "E|r|urn:default", "E|c|", "A|p:a|urn:inner|1", "A|q:a|urn:outer|2", "A|a||3", "A|xml:lang|"+Xml+"|en",
            "E|p:x|urn:inner", "X|p:x|urn:inner", "X|c|", "E|p:empty|urn:temporary", "X|p:empty|urn:temporary", "E|reset|", "X|reset|",
            "E|p:restored|urn:outer", "A|p:a|urn:outer|4", "A|a||5", "X|p:restored|urn:outer",
            "E|default|urn:default", "A|xml:lang|"+Xml+"|fr", "X|default|urn:default",
            "E|xml:implicit|"+Xml, "X|xml:implicit|"+Xml, "X|r|urn:default"
        };
        AssertReadback(sink.WrittenSpan.ToArray(), expected, everySplit: true);
    }

    [Fact]
    public void Long_inherited_uri_and_unique_sibling_declarations_do_not_change_expanded_names()
    {
        string inherited = "urn:long:" + new string('é', 2048);
        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        var expected = new List<string> { "E|r|" };
        writer.StartElement("r"); writer.Attribute("xmlns:p", inherited);
        for (int i = 0; i < 64; i++)
        {
            // Dynamic URI values are not interned or retained in a fixture registry.
            // Semantic checks cannot prove registry removal; review the scope's pop path separately.
            string uri = "urn:sibling:" + i;
            writer.StartElement("q:c"); writer.Attribute("xmlns:q", uri);
            writer.Attribute("p:a", "inherited"); writer.Attribute("q:a", "local"); writer.Attribute("a", "plain");
            writer.StartElement("p:leaf"); writer.Attribute("id", "value"); writer.EndElement(); writer.EndElement();
            expected.Add("E|q:c|" + uri); expected.Add("A|p:a|" + inherited + "|inherited");
            expected.Add("A|q:a|" + uri + "|local"); expected.Add("A|a||plain");
            expected.Add("E|p:leaf|" + inherited); expected.Add("A|id||value");
            expected.Add("X|p:leaf|" + inherited); expected.Add("X|q:c|" + uri);
        }
        writer.StartElement("p:after"); writer.EndElement(); writer.EndElement(); writer.Complete();
        expected.Add("E|p:after|" + inherited); expected.Add("X|p:after|" + inherited); expected.Add("X|r|");
        AssertReadback(sink.WrittenSpan.ToArray(), expected.ToArray(), everySplit: false);
    }

    private static void AssertReadback(byte[] bytes, string[] expected, bool everySplit)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var native = XmlReader.Create(stream);
        var actual = new List<string>();
        while (native.Read())
        {
            if (native.NodeType == XmlNodeType.Element)
            {
                string end = "X|" + native.Name + "|" + native.NamespaceURI;
                bool empty = native.IsEmptyElement;
                actual.Add("E|" + native.Name + "|" + native.NamespaceURI);
                while (native.MoveToNextAttribute())
                    if (!string.Equals(native.NamespaceURI, Xmlns, StringComparison.Ordinal)) actual.Add("A|" + native.Name + "|" + native.NamespaceURI + "|" + native.Value);
                native.MoveToElement();
                if (empty) actual.Add(end);
            }
            else if (native.NodeType == XmlNodeType.EndElement) actual.Add("X|" + native.Name + "|" + native.NamespaceURI);
            else Assert.Fail("Unexpected native node: " + native.NodeType);
        }
        Assert.Equal(expected, actual.ToArray());
        if (everySplit)
        {
            for (int split = 0; split <= bytes.Length; split++)
            {
                var reader = new R(namespaceAware: true);
                var tokens = new List<R.Token>(reader.Feed(bytes.AsSpan(0, split), false, out int consumed));
                Assert.Equal(split, consumed);
                tokens.AddRange(reader.Feed(bytes.AsSpan(split), true, out consumed));
                Assert.Equal(bytes.Length - split, consumed);
                AssertTokens(expected, tokens);
            }
        }
        // One-byte feeds cross both bytes of every é in the long URI, plus every markup boundary.
        var incremental = new R(namespaceAware: true);
        var all = new List<R.Token>();
        for (int i = 0; i < bytes.Length; i++)
        {
            all.AddRange(incremental.Feed(bytes.AsSpan(i, 1), i == bytes.Length - 1, out int consumed));
            Assert.Equal(1, consumed);
        }
        AssertTokens(expected, all);
    }

    private static void AssertTokens(string[] expected, List<R.Token> tokens)
    {
        var actual = new List<string>();
        foreach (var token in tokens)
        {
            switch (token.Kind)
            {
                case R.TokenKind.StartElement: actual.Add("E|" + token.Name + "|" + token.NamespaceUri); break;
                case R.TokenKind.EndElement: actual.Add("X|" + token.Name + "|" + token.NamespaceUri); break;
                case R.TokenKind.Attribute: actual.Add("A|" + token.Name + "|" + token.NamespaceUri + "|" + token.Value); break;
                case R.TokenKind.NamespaceDeclaration: break;
                default: Assert.Fail("Unexpected token: " + token.Kind); break;
            }
        }
        Assert.Equal(expected, actual.ToArray());
    }
}
