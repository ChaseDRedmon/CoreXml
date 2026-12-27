using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using W = CoreXml.Utf8XmlWriter;
using Scope = CoreXml.Utf8XmlNamespaceScope;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8NamespaceAttributeSetTests
{
    [Test]
    public void Default_namespace_does_not_apply_to_ordinary_attributes_and_same_local_is_legal()
    {
        var scope = new Scope();
        scope.Push("r", [new("xmlns", "urn:default"), new("xmlns:p", "urn:p")]);
        scope.Push("singleton", [new("a", "plain")]);
        scope.ElementNamespace.ShouldBe("urn:default");
        scope.AttributeNamespace("a").ShouldBe("");
        scope.Pop();
        scope.Push("c", [new("a", "plain"), new("p:a", "qualified")]);
        scope.ElementNamespace.ShouldBe("urn:default");
        scope.AttributeNamespace("a").ShouldBe("");
        scope.AttributeNamespace("p:a").ShouldBe("urn:p");
        scope.Pop(); scope.Pop();

        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("r"); writer.Attribute("xmlns", "urn:default"); writer.Attribute("xmlns:p", "urn:p");
        writer.StartElement("c"); writer.Attribute("a", "plain"); writer.Attribute("p:a", "qualified");
        writer.EndElement(); writer.EndElement(); writer.Complete();
        const string xml = "<r xmlns=\"urn:default\" xmlns:p=\"urn:p\"><c a=\"plain\" p:a=\"qualified\"/></r>";
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe(xml);
        var tokens = PullTokenTestHelper.ReadAll(Encoding.UTF8.GetBytes(xml));
        tokens[3].NamespaceUri.ShouldBe("urn:default");
        tokens[4].ShouldBe(new PullToken(PullTokenKind.Attribute, "a", "plain", ""));
        tokens[5].ShouldBe(new PullToken(PullTokenKind.Attribute, "p:a", "qualified", "urn:p"));
    }

    [Test]
    public void Aliased_expanded_duplicates_are_rejected_among_unprefixed_attributes_with_declarations_last()
    {
        KeyValuePair<string, string>[] attributes = [new("first", "0"), new("p:a", "1"), new("middle", "0"),
            new("q:a", "2"), new("last", "0"), new("xmlns:p", "urn:same"), new("xmlns:q", "urn:same")];
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new Scope().Push("r", attributes));
        AssertInvalidWriter(attributes);
    }
    [TestCase("p:a")]
    [TestCase(":a")]
    [TestCase("a:")]
    [TestCase("a:b:c")]
    public void Singleton_unbound_or_malformed_attribute_is_not_skipped(string name)
    {
        KeyValuePair<string, string>[] attributes = [new(name, "1")];
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new Scope().Push("r", attributes));
        AssertInvalidWriter(attributes);
    }

    [Test]
    public void Lexical_duplicates_are_checked_before_prefix_resolution_and_failed_push_rolls_back()
    {
        var scope = new Scope();
        scope.Push("r", [new("xmlns:p", "urn:outer")]);
        var error = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => scope.Push("c", [new("xmlns:p", "urn:inner"),
            new("missing:a", "1"), new("missing:a", "2")]));
        error.Message.ShouldContain("Duplicate attribute",Shouldly.Case.Sensitive);
        AssertInvalidWriter([new("missing:a", "1"), new("missing:a", "2")]);
        scope.AttributeNamespace("p:a").ShouldBe("urn:outer");
        scope.ElementNamespace.ShouldBe("");
        scope.Pop();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => scope.Push("p:r", []));
    }

    [Test]
    public void Declaration_last_shadows_then_pop_and_failed_push_restore_parent()
    {
        var scope = new Scope();
        scope.Push("p:r", [new("xmlns:p", "urn:outer")]);
        scope.Push("p:c", [new("p:a", "1"), new("xmlns:p", "urn:inner")]);
        scope.ElementNamespace.ShouldBe("urn:inner");
        scope.AttributeNamespace("p:a").ShouldBe("urn:inner");
        scope.Pop();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => scope.Push("p:c", [new("xmlns:p", "urn:bad"),
            new("xmlns:q", "urn:bad"), new("p:a", "1"), new("q:a", "2")]));
        scope.ElementNamespace.ShouldBe("urn:outer");
        scope.AttributeNamespace("p:a").ShouldBe("urn:outer");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => scope.AttributeNamespace("q:a"));
        scope.Push("p:sibling", [new("p:a", "3")]);
        scope.ElementNamespace.ShouldBe("urn:outer");
        scope.Pop(); scope.Pop();

        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("p:r"); writer.Attribute("xmlns:p", "urn:outer");
        writer.StartElement("p:c"); writer.Attribute("p:a", "1"); writer.Attribute("xmlns:p", "urn:inner"); writer.EndElement();
        writer.StartElement("p:sibling"); writer.Attribute("p:a", "3"); writer.EndElement(); writer.EndElement(); writer.Complete();
        const string xml = "<p:r xmlns:p=\"urn:outer\"><p:c p:a=\"1\" xmlns:p=\"urn:inner\"/><p:sibling p:a=\"3\"/></p:r>";
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe(xml);
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var tokens = PullTokenTestHelper.ReadSplit(bytes, split);
            tokens[2].NamespaceUri.ShouldBe("urn:inner");
            tokens[3].NamespaceUri.ShouldBe("urn:inner");
            tokens[6].NamespaceUri.ShouldBe("urn:outer");
            tokens[7].NamespaceUri.ShouldBe("urn:outer");
        }
    }

    [Test]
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
            (actual <= control + 96L * count).ShouldBeTrue(                $"Single attribute allocated {actual} bytes versus {control} for {count} empty tags.");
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

    private static void AssertInvalidWriter(KeyValuePair<string, string>[] attributes)
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("r");
        // QName validation may reject at Attribute rather than at tag publication.
        var error = TestRecord.Exception(() =>
        {
            foreach (var attribute in attributes) writer.Attribute(attribute.Key, attribute.Value);
            writer.EndElement();
        });
        error.ShouldNotBeNull();
        (error is FormatException or ArgumentException).ShouldBeTrue(error.ToString());
        writer.BytesWritten.ShouldBe(0L);
        sink.WrittenSpan.ToArray().ShouldBeEmpty();
    }
}
