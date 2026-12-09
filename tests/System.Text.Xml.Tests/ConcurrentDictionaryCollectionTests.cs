#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ConcurrentDictionaryCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Entries = "<Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry>";
    private const string CanonicalEntries = "<Entry key=\"a\"><Value>1</Value></Entry><Entry key=\"b\"><Value>2</Value></Entry>";

    [Fact]
    public void Existing_runtime_and_generated_ordinary_contracts_preserve_exact_native_unordered_targets()
    {
        const string root = "<ConcurrentDictionary>" + Entries + "</ConcurrentDictionary>";
        const string expectedRoot = "<ConcurrentDictionary>" + CanonicalEntries + "</ConcurrentDictionary>";
        const string input = "<e:Envelope xmlns:e='urn:envelope'><v:Values xmlns:v='urn:values'>" + Entries +
            "</v:Values><Text><Entry key='a&amp;&quot;&lt;'><Value/></Entry><Entry key='nil'><Value xmlns:xsi='" + Xsi +
            "' xsi:nil='true'/></Entry></Text><Nullable><Entry key='nil'><Value xmlns:xsi='" + Xsi +
            "' xsi:nil='true'/></Entry><Entry key='n'><Value>3</Value></Entry></Nullable><Leaves><Entry key='leaf'><Value><N>7</N></Value></Entry></Leaves>" +
            "<Nested><Entry key='outer'><Value>" + Entries + "</Value></Entry></Nested></e:Envelope>";
        const string expected = "<Envelope xmlns='urn:envelope'><Values xmlns='urn:values'>" +
            "<Entry key=\"a\" xmlns=\"\"><Value>1</Value></Entry><Entry key=\"b\" xmlns=\"\"><Value>2</Value></Entry></Values>" +
            "<Text xmlns=''><Entry key='a&amp;&quot;&lt;'><Value/></Entry><Entry key='nil'><Value xmlns:xsi='" + Xsi +
            "' xsi:nil='true'/></Entry></Text><Nullable xmlns=''><Entry key='n'><Value>3</Value></Entry><Entry key='nil'><Value xmlns:xsi='" + Xsi +
            "' xsi:nil='true'/></Entry></Nullable><Leaves xmlns=''><Entry key='leaf'><Value><N>7</N></Value></Entry></Leaves>" +
            "<Nested xmlns=''><Entry key='outer'><Value>" + CanonicalEntries + "</Value></Entry></Nested></Envelope>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ConcurrentDictionaryEnvelope))!;
        var manual = new XmlTypeInfo<ConcurrentDictionaryEnvelope>("Envelope", static () => new(), reflection.Properties, "urn:envelope");
        XmlSerializerContext[] contexts = [ConcurrentDictionaryDefaultContext.Default, ConcurrentDictionaryMetadataContext.Default];
        foreach (var context in contexts)
        {
            Assert.NotNull(context.GetTypeInfo(typeof(ConcurrentDictionaryLeaf)));
            var generated = Assert.IsType<XmlTypeInfo<ConcurrentDictionaryEnvelope>>(context.GetTypeInfo(typeof(ConcurrentDictionaryEnvelope)));
            Assert.Equal(typeof(ConcurrentDictionary<string, int>), Assert.Single(generated.Properties, p => string.Equals(p.Name, "Values", StringComparison.Ordinal)).PropertyType);
            foreach (var info in new XmlTypeInfo[] { reflection, manual, generated })
            {
                var copy = Assert.IsType<ConcurrentDictionaryEnvelope>(S.Deserialize(input, new XmlSerializerOptions(), info));
                VerifyEnvelope(copy);
                CompareXml(expected, S.Serialize(copy, new XmlSerializerOptions(), info));
            }
            var external = new XmlSerializerOptions { TypeInfoResolver = context };
            VerifyEnvelope(S.Deserialize<ConcurrentDictionaryEnvelope>(input, external)!);
            VerifyEnvelope(S.Deserialize(input.AsSpan(), new XmlSerializerOptions(), generated)!);
            VerifyEnvelope(S.Deserialize(Encoding.UTF8.GetBytes(input).AsSpan(), new XmlSerializerOptions(), generated)!);
            using (var typedStream = new MemoryStream(Encoding.UTF8.GetBytes(input)))
            {
                var copy = S.Deserialize(typedStream, new XmlSerializerOptions(), generated)!;
                VerifyEnvelope(copy); Assert.True(typedStream.CanRead);
                CompareXml(expected, S.Serialize(copy, new XmlSerializerOptions(), generated));
                CompareXml(expected, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(copy, new XmlSerializerOptions(), generated)));
                using var output = new MemoryStream();
                S.Serialize(output, copy, new XmlSerializerOptions(), generated); Assert.True(output.CanWrite);
                CompareXml(expected, Encoding.UTF8.GetString(output.ToArray()));
            }
            var fresh = S.Deserialize<ConcurrentDictionaryEnvelope>(input, context)!;
            var another = S.Deserialize<ConcurrentDictionaryEnvelope>(input, context)!;
            VerifyEnvelope(fresh); VerifyEnvelope(another);
            Assert.NotSame(fresh.Values, another.Values);
            Assert.NotSame(fresh.Nested["outer"], another.Nested["outer"]);
            VerifyEnvelope(S.Deserialize<ConcurrentDictionaryEnvelope>(input.AsSpan(), context)!);
            VerifyEnvelope(S.Deserialize<ConcurrentDictionaryEnvelope>(Encoding.UTF8.GetBytes(input).AsSpan(), context)!);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
            VerifyEnvelope(S.Deserialize<ConcurrentDictionaryEnvelope>(stream, context)!); Assert.True(stream.CanRead);
            CompareXml(expected, S.Serialize(S.Deserialize<ConcurrentDictionaryEnvelope>(input, context), context));
        }
        var options = new XmlSerializerOptions();
        VerifyEnvelope(S.Deserialize(input.AsSpan(), options, manual)!);
        VerifyEnvelope(S.Deserialize(Encoding.UTF8.GetBytes(input).AsSpan(), options, manual)!);
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(input)))
        {
            VerifyEnvelope(S.Deserialize(stream, options, manual)!); Assert.True(stream.CanRead);
        }
        var rootInfo = new XmlTypeInfo<ConcurrentDictionary<string, int>>("ConcurrentDictionary", static () => new(), []);
        ConcurrentDictionary<string, int>[] roots = [
            S.Deserialize<ConcurrentDictionary<string, int>>(root)!,
            Assert.IsType<ConcurrentDictionary<string, int>>(S.Deserialize(root, typeof(ConcurrentDictionary<string, int>))),
            S.Deserialize<ConcurrentDictionary<string, int>>(root.AsSpan())!,
            S.Deserialize<ConcurrentDictionary<string, int>>(Encoding.UTF8.GetBytes(root).AsSpan())!,
            S.Deserialize(root, new XmlSerializerOptions(), rootInfo)!,
            S.Deserialize(root.AsSpan(), new XmlSerializerOptions(), rootInfo)!,
            S.Deserialize(Encoding.UTF8.GetBytes(root).AsSpan(), new XmlSerializerOptions(), rootInfo)!
        ];
        foreach (var value in roots) { VerifyNumbers(value); CompareXml(expectedRoot, S.Serialize(value)); }
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(root)))
        {
            VerifyNumbers(S.Deserialize<ConcurrentDictionary<string, int>>(stream)!); Assert.True(stream.CanRead);
        }
        var insensitive = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["A"] = 1 };
        var rebuilt = S.Deserialize<ConcurrentDictionary<string, int>>(S.Serialize(insensitive))!;
        Assert.True(insensitive.ContainsKey("a")); Assert.True(rebuilt.ContainsKey("A")); Assert.False(rebuilt.ContainsKey("a"));
        Assert.Same(EqualityComparer<string>.Default, rebuilt.Comparer);
        foreach (var context in contexts)
        {
            var external = new XmlSerializerOptions { TypeInfoResolver = context };
            var source = new ConcurrentDictionaryEnvelope { Values = insensitive };
            var copy = S.Deserialize<ConcurrentDictionaryEnvelope>(S.Serialize(source, external), external)!.Values!;
            Assert.True(copy.ContainsKey("A")); Assert.False(copy.ContainsKey("a")); Assert.Equal(1, copy["A"]);
            Assert.Same(EqualityComparer<string>.Default, copy.Comparer);
        }
        var sharedOptions = new XmlSerializerOptions();
        var independent = new ConcurrentDictionary<string, int>[8];
        Parallel.For(0, independent.Length, i => independent[i] = S.Deserialize<ConcurrentDictionary<string, int>>(root, sharedOptions)!);
        Assert.True(sharedOptions.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => sharedOptions.MaxDepth = 99);
        Assert.Equal(independent.Length, independent.Distinct(ReferenceEqualityComparer.Instance).Count());
        foreach (var value in independent) VerifyNumbers(value);
        independent[0]["a"] = 99; Assert.Equal(1, independent[1]["a"]);
        var derived = S.Deserialize<Derived>("<Derived>" + Entries + "</Derived>")!;
        Assert.Equal(1, derived["a"]); Assert.Equal(2, derived["b"]);
        CompareXml(expectedRoot, S.Serialize<ConcurrentDictionary<string, int>>(derived));
        var selected = new XmlTypeInfo<ConcurrentDictionary<string, int>>("map", static () => new(), [], "urn:map");
        VerifyNumbers(S.Deserialize("<p:map xmlns:p='urn:map'>" + Entries + "</p:map>", new XmlSerializerOptions(), selected)!);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<map>" + Entries + "</map>", new XmlSerializerOptions(), selected));
        foreach (var context in contexts)
        {
            Assert.Equal(9, S.Deserialize<ConcurrentDictionaryEnvelope>("<Envelope xmlns='urn:envelope'/>", context)!.Values!["default"]);
            Assert.Null(S.Deserialize<ConcurrentDictionaryEnvelope>("<Envelope xmlns='urn:envelope'><Values xmlns='urn:values' xmlns:xsi='" + Xsi + "' xsi:nil='true'/></Envelope>", context)!.Values);
            Assert.Empty(S.Deserialize<ConcurrentDictionaryEnvelope>("<Envelope xmlns='urn:envelope'><Values xmlns='urn:values'/></Envelope>", context)!.Values!);
        }
        Assert.Null(S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary xmlns:xsi='" + Xsi + "' xsi:nil='true'/>"));
        Assert.Empty(Assert.IsType<ConcurrentDictionary<string, int>>(S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary/>")));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary xmlns:xsi='" + Xsi + "'><Entry key='a'><Value xsi:nil='true'/></Entry></ConcurrentDictionary>"));
        Assert.Throws<NotSupportedException>(() => S.Deserialize<ConcurrentDictionary<int, int>>("<ConcurrentDictionary/>"));

        static void VerifyNumbers(ConcurrentDictionary<string, int> value)
        {
            Assert.IsType<ConcurrentDictionary<string, int>>(value);
            Assert.Equal(2, value.Count); Assert.Same(EqualityComparer<string>.Default, value.Comparer);
            Assert.True(value.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(["a", "b"])); Assert.Equal(1, value["a"]); Assert.Equal(2, value["b"]);
        }
        static void VerifyEnvelope(ConcurrentDictionaryEnvelope copy)
        {
            VerifyNumbers(copy.Values!);
            Assert.IsType<ConcurrentDictionary<string, string?>>(copy.Text); Assert.Equal("", copy.Text["a&\"<"]); Assert.Null(copy.Text["nil"]);
            Assert.IsType<ConcurrentDictionary<string, int?>>(copy.Nullable); Assert.Null(copy.Nullable["nil"]); Assert.Equal(3, copy.Nullable["n"]);
            Assert.IsType<ConcurrentDictionary<string, ConcurrentDictionaryLeaf>>(copy.Leaves); Assert.Equal(7, copy.Leaves["leaf"].N);
            Assert.IsType<ConcurrentDictionary<string, ConcurrentDictionary<string, int>>>(copy.Nested); VerifyNumbers(copy.Nested["outer"]);
        }
    }

    [Fact]
    public void Native_ordinal_duplicates_effects_weak_enumeration_and_shared_parser_policies_remain()
    {
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.False(StringComparer.Ordinal.Equals("é", "e\u0301"));
            IDictionary native = new ConcurrentDictionary<string, int>();
            foreach (var (key, value) in new[] { ("é", 1), ("e\u0301", 2), ("A", 3), ("a", 4) }) native.Add(key, value);
            Assert.Equal(4, native.Count); Assert.Equal(1, native["é"]); Assert.Equal(2, native["e\u0301"]);
            Assert.Equal(3, native["A"]); Assert.Equal(4, native["a"]);
            var distinct = S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary><Entry key='é'><Value>1</Value></Entry><Entry key='e\u0301'><Value>2</Value></Entry><Entry key='A'><Value>3</Value></Entry><Entry key='a'><Value>4</Value></Entry></ConcurrentDictionary>")!;
            Assert.Equal(4, distinct.Count);
            foreach (DictionaryEntry item in native) Assert.Equal((int)item.Value!, distinct[(string)item.Key]);
            foreach (XmlSerializerContext context in new XmlSerializerContext[] { ConcurrentDictionaryDefaultContext.Default, ConcurrentDictionaryMetadataContext.Default })
            {
                const string ordinalInput = "<Envelope xmlns='urn:envelope'><Values xmlns='urn:values'><Entry xmlns='' key='é'><Value>1</Value></Entry><Entry xmlns='' key='e\u0301'><Value>2</Value></Entry><Entry xmlns='' key='A'><Value>3</Value></Entry><Entry xmlns='' key='a'><Value>4</Value></Entry></Values></Envelope>";
                var external = new XmlSerializerOptions { TypeInfoResolver = context };
                var generated = S.Deserialize<ConcurrentDictionaryEnvelope>(ordinalInput, external)!.Values!;
                Assert.IsType<ConcurrentDictionary<string, int>>(generated); Assert.Equal(4, generated.Count);
                Assert.Same(EqualityComparer<string>.Default, generated.Comparer);
                foreach (DictionaryEntry item in native) Assert.Equal((int)item.Value!, generated[(string)item.Key]);
                Assert.True(external.IsReadOnly);
            }
            var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            const string duplicate = "<ConcurrentDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='a'><Value>intentionally-bad-not-read</Value></Entry></ConcurrentDictionary>";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(duplicate));
            Assert.Contains("Duplicate dictionary key 'a'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(stream, options)).Message);
            Assert.Equal(1, converter.Reads); Assert.True(stream.CanRead);
        }
        finally { CultureInfo.CurrentCulture = prior; }

        foreach (var (entry, reads) in new[] {
            ("<Entry><Value>1</Value></Entry>", 0),
            ("<Entry key='a'><Value>1</Value><Value>2</Value></Entry>", 1),
            ("<Entry key='a'><Wrong>1</Wrong></Entry>", 0),
            ("<Entry key='a'><Value>1</Value></Entry><Entry key='a' xmlns:xsi='" + Xsi + "' xsi:nil='false'><Value>bad</Value></Entry>", 1)
        })
        {
            var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary>" + entry + "</ConcurrentDictionary>", options));
            Assert.Equal(reads, converter.Reads);
        }
        // Native Add is after value conversion; a conversion failure is not duplicate handling.
        var bad = new CountingIntConverter(); var badOptions = new XmlSerializerOptions(); badOptions.Converters.Add(bad);
        Assert.IsType<FormatException>(Assert.IsType<XmlProcessingException>(Xunit.Record.Exception(() => S.Deserialize<ConcurrentDictionary<string, int>>(
            "<ConcurrentDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>bad</Value></Entry></ConcurrentDictionary>", badOptions))).InnerException);
        Assert.Equal(2, bad.Reads);
        const string root = "<ConcurrentDictionary>" + Entries + "</ConcurrentDictionary>";
        const string dtd = "<!DOCTYPE ConcurrentDictionary [<!ENTITY n '2'>]><ConcurrentDictionary><Entry key='a'><Value>&n;</Value></Entry></ConcurrentDictionary>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(dtd));
        Assert.Equal(2, S.Deserialize<ConcurrentDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["a"]);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>("<!DOCTYPE ConcurrentDictionary SYSTEM 'urn:blocked'><ConcurrentDictionary/>", new XmlSerializerOptions { AllowDtd = true }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(root, new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Equal(2, S.Deserialize<ConcurrentDictionary<string, int>>(root, new XmlSerializerOptions { MaxCharactersInDocument = root.Length })!.Count);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(root, new XmlSerializerOptions { MaxCharactersInDocument = root.Length - 1 }));
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(root + "<extra/>")))
        {
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(stream)); Assert.True(stream.CanRead);
        }
        foreach (string xml in new[] {
            "<ConcurrentDictionary xmlns='urn:wrong'/>",
            "<ConcurrentDictionary><Entry xmlns='urn:wrong' key='a'><Value>1</Value></Entry></ConcurrentDictionary>",
            "<ConcurrentDictionary><Entry key='a'><Value xmlns='urn:wrong'>1</Value></Entry></ConcurrentDictionary>"
        }) Assert.Throws<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));

        var host = new GetterOnly();
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var manual = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => host, reflection.Properties);
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<GetterOnly><Values>" + Entries + "</Values></GetterOnly>", new XmlSerializerOptions(), manual));
        Assert.Equal(9, Assert.Single(host.Values).Value);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Assert.Equal(99, S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary>opaque</ConcurrentDictionary>", opaqueOptions)!["opaque"]);
        Assert.Equal("<ConcurrentDictionary>opaque</ConcurrentDictionary>", S.Serialize(new ConcurrentDictionary<string, int>(), opaqueOptions));
        Assert.Null(S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary xmlns:xsi='" + Xsi + "' xsi:nil='true'/>", opaqueOptions));
        Assert.Equal("true", XElement.Parse(S.Serialize<ConcurrentDictionary<string, int>?>(null, opaqueOptions)).Attribute(XName.Get("nil", Xsi))!.Value);
        Assert.Equal(1, opaque.Reads); Assert.Equal(1, opaque.Writes);

        var writes = new CountingIntConverter(); var collisionOptions = new XmlSerializerOptions { DictionaryKeyPolicy = new KeyPolicy(static key => key.ToLowerInvariant()) };
        collisionOptions.Converters.Add(writes);
        var collision = new ConcurrentDictionary<string, int> { ["A"] = 1, ["a"] = 2 };
        Assert.Throws<XmlProcessingException>(() => S.Serialize(collision, collisionOptions));
        Assert.Equal(1, writes.Writes); Assert.Equal(2, collision.Count);

        // Pinned runtime b82454cad0aaaae3db2cf18fbf2cccc36e201ccc: buckets are acquired at first MoveNext, not GetEnumerator.
        var replaced = new ConcurrentDictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        var delayed = ((IDictionary)replaced).GetEnumerator();
        replaced.Clear(); replaced["c"] = 3;
        Assert.True(delayed.MoveNext()); Assert.Equal("c", delayed.Entry.Key); Assert.Equal(3, delayed.Entry.Value);
        Assert.False(delayed.MoveNext());

        // Paired native control: int IsWriteAtomic updates node values in place; no topology changes or arbitrary schedules.
        var control = new ConcurrentDictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        var iterator = ((IDictionary)control).GetEnumerator();
        Assert.True(iterator.MoveNext()); var captured = iterator.Entry;
        control["a"] = 99; control["b"] = 99;
        Assert.Equal(string.Equals((string)captured.Key, "a", StringComparison.Ordinal) ? 1 : 2, captured.Value);
        Assert.True(iterator.MoveNext()); Assert.NotEqual(captured.Key, iterator.Entry.Key); Assert.Equal(99, iterator.Entry.Value);
        Assert.False(iterator.MoveNext()); Assert.Equal(99, control["a"]); Assert.Equal(99, control["b"]);
        var live = new ConcurrentDictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        int callbacks = 0;
        var mutationOptions = new XmlSerializerOptions { DictionaryKeyPolicy = new KeyPolicy(key =>
        {
            if (callbacks++ == 0) { live["a"] = 99; live["b"] = 99; }
            return key;
        }) };
        var entries = XElement.Parse(S.Serialize(live, mutationOptions)).Elements("Entry").ToList();
        Assert.Equal(2, callbacks); Assert.Equal(2, entries.Count);
        Assert.True(entries.Select(e => (string)e.Attribute("key")!).ToHashSet(StringComparer.Ordinal).SetEquals(["a", "b"]));
        string firstKey = (string)entries[0].Attribute("key")!;
        Assert.Equal(string.Equals(firstKey, "a", StringComparison.Ordinal) ? "1" : "2", entries[0].Element("Value")!.Value);
        Assert.Equal("99", entries[1].Element("Value")!.Value);
        Assert.Equal(99, live["a"]); Assert.Equal(99, live["b"]);
        var reference = new ConcurrentDictionaryLeaf { N = 1 };
        var references = new ConcurrentDictionary<string, ConcurrentDictionaryLeaf> { ["leaf"] = reference };
        var referenceOptions = new XmlSerializerOptions { DictionaryKeyPolicy = new KeyPolicy(key => { reference.N = 99; return key; }) };
        Assert.Equal("99", XElement.Parse(S.Serialize(references, referenceOptions)).Element("Entry")!.Element("Value")!.Element("N")!.Value);
        Assert.Same(reference, references["leaf"]);
    }

    private static void CompareXml(string expected, string actual)
    {
        Compare(XElement.Parse(expected), XElement.Parse(actual));
        static void Compare(XElement wanted, XElement found)
        {
            // Fixture-only element comparison, not C14N or a mixed-content infoset comparison.
            // Expanded names/content matter; namespace prefixes and empty-tag spelling do not.
            Assert.Equal(wanted.Name, found.Name);
            Assert.Equal(wanted.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString()),
                found.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString()));
            Assert.Equal(wanted.Elements().Count(), found.Elements().Count());
            if (!wanted.HasElements) Assert.Equal(wanted.Value, found.Value);
            // Only unqualified dictionary Entry siblings are unordered. Host/Leaf member order remains checked.
            var wantedChildren = wanted.Elements(); var foundChildren = found.Elements();
            if (wantedChildren.Any() && wantedChildren.All(e => e.Name == XName.Get("Entry") && e.Attribute("key") is not null))
            {
                Assert.All(foundChildren, e => { Assert.Equal(XName.Get("Entry"), e.Name); Assert.NotNull(e.Attribute("key")); });
                wantedChildren = wantedChildren.OrderBy(e => (string)e.Attribute("key")!, StringComparer.Ordinal);
                foundChildren = foundChildren.OrderBy(e => (string)e.Attribute("key")!, StringComparer.Ordinal);
            }
            foreach (var pair in wantedChildren.Zip(foundChildren)) Compare(pair.First, pair.Second);
        }
    }
    public sealed class Derived : ConcurrentDictionary<string, int> { }
    private sealed class KeyPolicy(Func<string, string> convert) : XmlNamingPolicy
    {
        public override string ConvertName(string name) => convert(name);
    }
    public sealed class GetterOnly { public ConcurrentDictionary<string, int> Values { get; } = new() { ["default"] = 9 }; }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads, Writes;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; writer.WriteValue(value); }
    }
    private sealed class WholeConverter : XmlConverter<ConcurrentDictionary<string, int>>
    {
        internal int Reads, Writes;
        public override ConcurrentDictionary<string, int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return new() { ["opaque"] = 99 }; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ConcurrentDictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class ConcurrentDictionaryLeaf { public int N { get; set; } }
[XmlRoot("Envelope", Namespace = "urn:envelope")]
public sealed class ConcurrentDictionaryEnvelope
{
    [XmlElement("Values", Namespace = "urn:values")] public ConcurrentDictionary<string, int>? Values { get; set; } = new() { ["default"] = 9 };
    public ConcurrentDictionary<string, string?> Text { get; set; } = new();
    public ConcurrentDictionary<string, int?> Nullable { get; set; } = new();
    public ConcurrentDictionary<string, ConcurrentDictionaryLeaf> Leaves { get; set; } = new();
    public ConcurrentDictionary<string, ConcurrentDictionary<string, int>> Nested { get; set; } = new();
}
[XmlSerializable(typeof(ConcurrentDictionaryEnvelope))]
public partial class ConcurrentDictionaryDefaultContext : XmlSerializerContext;
[XmlSerializable(typeof(ConcurrentDictionaryEnvelope), GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class ConcurrentDictionaryMetadataContext : XmlSerializerContext;
