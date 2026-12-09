using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Xml;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;
using W = System.Text.Xml.Utf8XmlWriter;

namespace SystemTextXml.Tests;

public sealed class Utf8VisiblePrefixTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private static W Writer(ArrayBufferWriter<byte> sink) => new(sink, 256, 64, 32, 1_000_000, namespaceMode: true);
    private static KeyValuePair<string, string> A(string name, string value) => new(name, new string(value.ToCharArray()));

    [Fact]
    public void Deep_far_binding_nearest_shadow_default_reset_and_immediate_siblings_restore()
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = Writer(sink);
        var expected = new List<string> { "S|root|urn:default" };
        w.StartElement("root");
        w.Attribute("xmlns", "urn:default");
        w.Attribute("xmlns:p", "urn:far");
        w.Attribute("xmlns:q", "urn:far");
        for (int i = 0; i < 96; i++)
        {
            w.StartElement("level");
            expected.Add("S|level|urn:default");
        }
        w.StartElement("shadow");
        w.Attribute("xmlns:p", "urn:near");
        w.Attribute("xmlns", "");
        expected.Add("S|shadow|");
        w.StartElement("p:leaf");
        w.Attribute("p:a", "near");
        w.Attribute("q:a", "far");
        w.Attribute("a", "plain");
        w.Attribute("xml:lang", "en");
        w.EndElement();
        expected.AddRange(new[] { "S|p:leaf|urn:near", "A|p:a|urn:near|near", "A|q:a|urn:far|far", "A|a||plain", "A|xml:lang|" + Xml + "|en", "E|p:leaf|urn:near" });
        w.StartElement("p:temporary"); w.Attribute("xmlns:p", "urn:nearest"); w.EndElement();
        expected.AddRange(new[] { "S|p:temporary|urn:nearest", "E|p:temporary|urn:nearest" });
        w.StartElement("p:sibling"); w.EndElement();
        w.StartElement("resetSibling"); w.EndElement();
        w.EndElement();
        expected.AddRange(new[] { "S|p:sibling|urn:near", "E|p:sibling|urn:near", "S|resetSibling|", "E|resetSibling|", "E|shadow|" });
        w.StartElement("p:restored"); w.Attribute("q:b", "alias"); w.EndElement();
        w.StartElement("defaultSibling"); w.EndElement();
        w.StartElement("xml:implicit"); w.EndElement();
        expected.AddRange(new[] { "S|p:restored|urn:far", "A|q:b|urn:far|alias", "E|p:restored|urn:far", "S|defaultSibling|urn:default", "E|defaultSibling|urn:default", "S|xml:implicit|" + Xml, "E|xml:implicit|" + Xml });
        for (int i = 0; i < 96; i++) { w.EndElement(); expected.Add("E|level|urn:default"); }
        w.EndElement(); w.Complete(); expected.Add("E|root|urn:default");

        byte[] bytes = sink.WrittenSpan.ToArray();
        // One-byte feeds exercise deferred empty-element pops as well as ordinary end tags.
        var reader = new R(new(MaxDepth: 256), namespaceAware: true);
        var tokens = new List<R.Token>();
        for (int i = 0; i < bytes.Length; i++)
        {
            tokens.AddRange(reader.Feed(bytes.AsSpan(i, 1), i == bytes.Length - 1, out int consumed));
            Assert.Equal(1, consumed);
        }
        Assert.Equal(expected, Events(tokens), StringComparer.Ordinal);
        Assert.Equal(expected, Events(new R(new(MaxDepth: 256), true).Feed(bytes, true, out _)), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("nonempty")]
    public void Prefix_declared_only_in_popped_child_is_unbound_in_immediate_sibling(string form)
    {
        string child = string.Equals(form, "empty", StringComparison.Ordinal) ? "<p:child xmlns:p='urn:local'/>" : "<p:child xmlns:p='urn:local'></p:child>";
        var reader = new R(namespaceAware: true);
        reader.Feed(Encoding.UTF8.GetBytes("<root>" + child), false, out _);
        Assert.Throws<FormatException>(() => reader.Feed("<p:sibling/>"u8, false, out _));
        Assert.Throws<InvalidOperationException>(() => reader.Feed("</root>"u8, true, out _));

        var sink = new ArrayBufferWriter<byte>();
        var w = Writer(sink);
        w.StartElement("root"); w.StartElement("p:child"); w.Attribute("xmlns:p", "urn:local");
        if (string.Equals(form, "nonempty", StringComparison.Ordinal)) w.Text("");
        w.EndElement();
        byte[] committed = sink.WrittenSpan.ToArray();
        w.StartElement("p:sibling");
        Assert.Throws<FormatException>(() => w.EndElement());
        Assert.Equal(committed, sink.WrittenSpan.ToArray());
        Assert.Throws<InvalidOperationException>(() => w.Complete());
    }

    [Theory]
    [InlineData("lexical")]
    [InlineData("expanded")]
    [InlineData("declaration")]
    [InlineData("unbound")]
    public void Failed_inner_push_rolls_back_multiple_new_reset_and_rebound_declarations(string failure)
    {
        var scope = new Utf8XmlNamespaceScope();
        scope.Push("root", new[] { A("xmlns", "urn:default"), A("xmlns:p", "urn:outer"), A("xmlns:q", "urn:outer") });
        var attributes = new List<KeyValuePair<string, string>> {
            A("xmlns:n", "urn:new"), A("xmlns:m", "urn:new"), A("xmlns", ""),
            A("xmlns:p", "urn:inner"), A("xmlns:q", "urn:inner"), A("xmlns:a", "urn:outer")
        };
        if (string.Equals(failure, "lexical", StringComparison.Ordinal)) attributes.AddRange(new[] { A("x", "1"), A("x", "2") });
        if (string.Equals(failure, "expanded", StringComparison.Ordinal)) attributes.AddRange(new[] { A("p:x", "1"), A("q:x", "2") });
        if (string.Equals(failure, "declaration", StringComparison.Ordinal)) attributes.Add(A("xmlns:n", "urn:other"));
        if (string.Equals(failure, "unbound", StringComparison.Ordinal)) attributes.Add(A("missing:x", "1"));
        Assert.Throws<FormatException>(() => scope.Push("child", attributes));
        Assert.Equal("urn:default", scope.ElementNamespace);
        Assert.Equal("urn:outer", scope.AttributeNamespace("p:x"));
        Assert.Equal("urn:outer", scope.AttributeNamespace("q:x"));
        Assert.Equal(Xml, scope.AttributeNamespace("xml:lang"));
        foreach (string prefix in new[] { "n", "m", "a", "missing" })
            Assert.Throws<FormatException>(() => scope.AttributeNamespace(prefix + ":x"));

        // Reacquire failed URIs and compare expanded names against live aliases.
        // These behavioral checks use the scope API, not private map/refcount reflection.
        scope.Push("p:probe", new[] { A("xmlns:n", "urn:new"), A("xmlns:p", "urn:inner") });
        Assert.Equal("urn:inner", scope.ElementNamespace);
        Assert.Equal("urn:new", scope.AttributeNamespace("n:x"));
        scope.Pop();
        Assert.Throws<FormatException>(() => scope.Push("probe", new[] { A("xmlns:n", "urn:outer"), A("p:x", "1"), A("n:x", "2") }));
        scope.Push("probe", Array.Empty<KeyValuePair<string, string>>());
        Assert.Equal("urn:default", scope.ElementNamespace);
        scope.Pop(); scope.Pop();
        Assert.Throws<FormatException>(() => scope.AttributeNamespace("p:x"));
        scope.Push("fresh", new[] { A("xmlns:p", "urn:outer"), A("xmlns:q", "urn:outer") });
        Assert.Throws<FormatException>(() => scope.Push("child", new[] { A("p:x", "1"), A("q:x", "2") }));
        scope.Pop();
        // After the last alias pops, no failed or successful declaration may retain
        // the old URI representative. A fresh equal URI must become representative.
        foreach (string uri in new[] { "urn:new", "urn:inner", "urn:outer", "urn:default", "urn:other" })
        {
            string fresh = new(uri.ToCharArray());
            scope.Push("p:fresh", new[] { new KeyValuePair<string, string>("xmlns:p", fresh) });
            Assert.Same(fresh, scope.ElementNamespace);
            scope.Pop();
        }
    }

    [Fact]
    public void Interleaved_reader_and_writer_instances_keep_bindings_isolated()
    {
        var firstSink = new ArrayBufferWriter<byte>();
        var secondSink = new ArrayBufferWriter<byte>();
        var first = Writer(firstSink); var second = Writer(secondSink);
        first.StartElement("p:root"); first.Attribute("xmlns:p", "urn:first");
        second.StartElement("p:root"); second.Attribute("xmlns:p", "urn:second");
        first.StartElement("p:child"); first.Attribute("xmlns:p", "urn:shadow"); first.EndElement();
        second.StartElement("p:child"); second.EndElement();
        first.StartElement("p:sibling"); first.EndElement();
        second.EndElement(); second.Complete(); first.EndElement(); first.Complete();
        var r1 = new R(namespaceAware: true); var r2 = new R(namespaceAware: true);
        var t1 = new List<R.Token>(); var t2 = new List<R.Token>();
        byte[] b1 = firstSink.WrittenSpan.ToArray(), b2 = secondSink.WrittenSpan.ToArray();
        for (int i = 0; i < Math.Max(b1.Length, b2.Length); i++)
        {
            if (i < b1.Length) t1.AddRange(r1.Feed(b1.AsSpan(i, 1), i == b1.Length - 1, out _));
            if (i < b2.Length) t2.AddRange(r2.Feed(b2.AsSpan(i, 1), i == b2.Length - 1, out _));
        }
        Assert.Equal(new[] { "S|p:root|urn:first", "S|p:child|urn:shadow", "E|p:child|urn:shadow", "S|p:sibling|urn:first", "E|p:sibling|urn:first", "E|p:root|urn:first" }, Events(t1));
        Assert.Equal(new[] { "S|p:root|urn:second", "S|p:child|urn:second", "E|p:child|urn:second", "E|p:root|urn:second" }, Events(t2));
    }

    private static string[] Events(IEnumerable<R.Token> tokens) => tokens
        .Where(t => t.Kind != R.TokenKind.NamespaceDeclaration)
        .Select(t => t.Kind switch {
            R.TokenKind.StartElement => "S|" + t.Name + "|" + t.NamespaceUri,
            R.TokenKind.EndElement => "E|" + t.Name + "|" + t.NamespaceUri,
            R.TokenKind.Attribute => "A|" + t.Name + "|" + t.NamespaceUri + "|" + t.Value,
            _ => throw new InvalidOperationException("Unexpected token: " + t.Kind)
        }).ToArray();
}
