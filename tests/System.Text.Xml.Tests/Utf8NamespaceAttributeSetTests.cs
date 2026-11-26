using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;
using W = System.Text.Xml.Utf8XmlWriter;
using Scope = System.Text.Xml.Utf8XmlNamespaceScope;

namespace SystemTextXml.Tests;

public sealed class Utf8NamespaceAttributeSetTests
{
    [Fact]
    public void Default_namespace_does_not_apply_to_ordinary_attributes_and_same_local_is_legal()
    {
        var scope = new Scope();
        scope.Push("r", [new("xmlns", "urn:default"), new("xmlns:p", "urn:p")]);
        scope.Push("singleton", [new("a", "plain")]);
        Assert.Equal("urn:default", scope.ElementNamespace);
        Assert.Equal("", scope.AttributeNamespace("a"));
        scope.Pop();
        scope.Push("c", [new("a", "plain"), new("p:a", "qualified")]);
        Assert.Equal("urn:default", scope.ElementNamespace);
        Assert.Equal("", scope.AttributeNamespace("a"));
        Assert.Equal("urn:p", scope.AttributeNamespace("p:a"));
        scope.Pop(); scope.Pop();

        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("r"); writer.Attribute("xmlns", "urn:default"); writer.Attribute("xmlns:p", "urn:p");
        writer.StartElement("c"); writer.Attribute("a", "plain"); writer.Attribute("p:a", "qualified");
        writer.EndElement(); writer.EndElement(); writer.Complete();
        const string xml = "<r xmlns=\"urn:default\" xmlns:p=\"urn:p\"><c a=\"plain\" p:a=\"qualified\"/></r>";
        Assert.Equal(xml, Encoding.UTF8.GetString(sink.WrittenSpan));
        var tokens = new R(namespaceAware: true).Feed(Encoding.UTF8.GetBytes(xml), true, out _);
        Assert.Equal("urn:default", tokens[3].NamespaceUri);
        Assert.Equal(new R.Token(R.TokenKind.Attribute, "a", "plain") { NamespaceUri = "" }, tokens[4]);
        Assert.Equal(new R.Token(R.TokenKind.Attribute, "p:a", "qualified") { NamespaceUri = "urn:p" }, tokens[5]);
    }

    [Fact]
    public void Aliased_expanded_duplicates_are_rejected_among_unprefixed_attributes_with_declarations_last()
    {
        KeyValuePair<string, string>[] attributes = [new("first", "0"), new("p:a", "1"), new("middle", "0"),
            new("q:a", "2"), new("last", "0"), new("xmlns:p", "urn:same"), new("xmlns:q", "urn:same")];
        Assert.Throws<FormatException>(() => new Scope().Push("r", attributes));
        AssertInvalidPublic("<r first='0' p:a='1' middle='0' q:a='2' last='0' xmlns:p='urn:same' xmlns:q='urn:same'/>", attributes);
    }

    [Theory]
    [InlineData("p:a")]
    [InlineData(":a")]
    [InlineData("a:")]
    [InlineData("a:b:c")]
    public void Singleton_unbound_or_malformed_attribute_is_not_skipped(string name)
    {
        KeyValuePair<string, string>[] attributes = [new(name, "1")];
        Assert.Throws<FormatException>(() => new Scope().Push("r", attributes));
        AssertInvalidPublic($"<r {name}='1'/>", attributes);
    }

    [Fact]
    public void Lexical_duplicates_are_checked_before_prefix_resolution_and_failed_push_rolls_back()
    {
        var scope = new Scope();
        scope.Push("r", [new("xmlns:p", "urn:outer")]);
        var error = Assert.Throws<FormatException>(() => scope.Push("c", [new("xmlns:p", "urn:inner"),
            new("missing:a", "1"), new("missing:a", "2")]));
        Assert.Contains("Duplicate attribute", error.Message);
        AssertInvalidPublic("<r missing:a='1' missing:a='2'/>", [new("missing:a", "1"), new("missing:a", "2")]);
        Assert.Equal("urn:outer", scope.AttributeNamespace("p:a"));
        Assert.Equal("", scope.ElementNamespace);
        scope.Pop();
        Assert.Throws<FormatException>(() => scope.Push("p:r", []));
    }

    [Fact]
    public void Declaration_last_shadows_then_pop_and_failed_push_restore_parent()
    {
        var scope = new Scope();
        scope.Push("p:r", [new("xmlns:p", "urn:outer")]);
        scope.Push("p:c", [new("p:a", "1"), new("xmlns:p", "urn:inner")]);
        Assert.Equal("urn:inner", scope.ElementNamespace);
        Assert.Equal("urn:inner", scope.AttributeNamespace("p:a"));
        scope.Pop();
        Assert.Throws<FormatException>(() => scope.Push("p:c", [new("xmlns:p", "urn:bad"),
            new("xmlns:q", "urn:bad"), new("p:a", "1"), new("q:a", "2")]));
        Assert.Equal("urn:outer", scope.ElementNamespace);
        Assert.Equal("urn:outer", scope.AttributeNamespace("p:a"));
        Assert.Throws<FormatException>(() => scope.AttributeNamespace("q:a"));
        scope.Push("p:sibling", [new("p:a", "3")]);
        Assert.Equal("urn:outer", scope.ElementNamespace);
        scope.Pop(); scope.Pop();

        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("p:r"); writer.Attribute("xmlns:p", "urn:outer");
        writer.StartElement("p:c"); writer.Attribute("p:a", "1"); writer.Attribute("xmlns:p", "urn:inner"); writer.EndElement();
        writer.StartElement("p:sibling"); writer.Attribute("p:a", "3"); writer.EndElement(); writer.EndElement(); writer.Complete();
        const string xml = "<p:r xmlns:p=\"urn:outer\"><p:c p:a=\"1\" xmlns:p=\"urn:inner\"/><p:sibling p:a=\"3\"/></p:r>";
        Assert.Equal(xml, Encoding.UTF8.GetString(sink.WrittenSpan));
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R(namespaceAware: true);
            var tokens = new List<R.Token>(reader.Feed(bytes.AsSpan(0, split), false, out _));
            tokens.AddRange(reader.Feed(bytes.AsSpan(split), true, out _));
            Assert.Equal("urn:inner", tokens[2].NamespaceUri);
            Assert.Equal("urn:inner", tokens[3].NamespaceUri);
            Assert.Equal("urn:outer", tokens[6].NamespaceUri);
            Assert.Equal("urn:outer", tokens[7].NamespaceUri);
        }
    }

    [Fact]
    public void Warm_single_ordinary_attribute_adds_at_most_96_bytes_per_tag_over_empty_control()
    {
        var scope = new Scope();
        KeyValuePair<string, string>[] empty = [];
        KeyValuePair<string, string>[] single = [new("a", "1")];
        // Same prebuilt scope, element and arrays; no declarations, readers, writers or assertions in measurement.
        for (int i = 0; i < 8; i++) { Measure(scope, empty, 2048); Measure(scope, single, 2048); }
        const int count = 8192;
        for (int sample = 0; sample < 3; sample++)
        {
            long control = Measure(scope, empty, count);
            long actual = Measure(scope, single, count);
            Assert.True(actual <= control + 96L * count,
                $"Single attribute allocated {actual} bytes versus {control} for {count} empty tags.");
        }
        // This is a narrow allocation regression control, not a throughput or public API allocation claim.
    }

    private static long Measure(Scope scope, KeyValuePair<string, string>[] attributes, int count)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++) { scope.Push("r", attributes); scope.Pop(); }
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static W Writer(ArrayBufferWriter<byte> sink) => new(sink, 16, 64, 64, 1_000_000, namespaceMode: true);

    private static void AssertInvalidPublic(string xml, KeyValuePair<string, string>[] attributes)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R(namespaceAware: true);
            Assert.Throws<FormatException>(() =>
            {
                reader.Feed(bytes.AsSpan(0, split), false, out _);
                reader.Feed(bytes.AsSpan(split), true, out _);
            });
        }
        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("r");
        // QName validation may reject at Attribute rather than at tag publication.
        var error = Xunit.Record.Exception(() =>
        {
            foreach (var attribute in attributes) writer.Attribute(attribute.Key, attribute.Value);
            writer.EndElement();
        });
        Assert.NotNull(error);
        Assert.True(error is FormatException or ArgumentException, error.ToString());
        Assert.Equal(0L, writer.BytesWritten);
        Assert.Empty(sink.WrittenSpan.ToArray());
    }
}
