#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ConcurrentDictionaryCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Entries = "<Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry>";
    private const string CanonicalEntries = "<Entry key=\"a\"><Value>1</Value></Entry><Entry key=\"b\"><Value>2</Value></Entry>";

    [Test]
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
            context.GetTypeInfo(typeof(ConcurrentDictionaryLeaf)).ShouldNotBeNull();
            var generated = context.GetTypeInfo(typeof(ConcurrentDictionaryEnvelope)).ShouldBeOfType<XmlTypeInfo<ConcurrentDictionaryEnvelope>>();
            generated.Properties.Where(p => string.Equals(p.Name, "Values", StringComparison.Ordinal)).ShouldHaveSingleItem().PropertyType.ShouldBe(typeof(ConcurrentDictionary<string, int>));
            foreach (var info in new XmlTypeInfo[] { reflection, manual, generated })
            {
                var copy = S.Deserialize(input, new XmlSerializerOptions(), info).ShouldBeOfType<ConcurrentDictionaryEnvelope>();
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
                VerifyEnvelope(copy); typedStream.CanRead.ShouldBeTrue();
                CompareXml(expected, S.Serialize(copy, new XmlSerializerOptions(), generated));
                CompareXml(expected, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(copy, new XmlSerializerOptions(), generated)));
                using var output = new MemoryStream();
                S.Serialize(output, copy, new XmlSerializerOptions(), generated); output.CanWrite.ShouldBeTrue();
                CompareXml(expected, Encoding.UTF8.GetString(output.ToArray()));
            }
            var fresh = S.Deserialize<ConcurrentDictionaryEnvelope>(input, context)!;
            var another = S.Deserialize<ConcurrentDictionaryEnvelope>(input, context)!;
            VerifyEnvelope(fresh); VerifyEnvelope(another);
            another.Values.ShouldNotBeSameAs(fresh.Values);
            another.Nested["outer"].ShouldNotBeSameAs(fresh.Nested["outer"]);
            VerifyEnvelope(S.Deserialize<ConcurrentDictionaryEnvelope>(input.AsSpan(), context)!);
            VerifyEnvelope(S.Deserialize<ConcurrentDictionaryEnvelope>(Encoding.UTF8.GetBytes(input).AsSpan(), context)!);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
            VerifyEnvelope(S.Deserialize<ConcurrentDictionaryEnvelope>(stream, context)!); stream.CanRead.ShouldBeTrue();
            CompareXml(expected, S.Serialize(S.Deserialize<ConcurrentDictionaryEnvelope>(input, context), context));
        }
        var options = new XmlSerializerOptions();
        VerifyEnvelope(S.Deserialize(input.AsSpan(), options, manual)!);
        VerifyEnvelope(S.Deserialize(Encoding.UTF8.GetBytes(input).AsSpan(), options, manual)!);
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(input)))
        {
            VerifyEnvelope(S.Deserialize(stream, options, manual)!); stream.CanRead.ShouldBeTrue();
        }
        var rootInfo = new XmlTypeInfo<ConcurrentDictionary<string, int>>("ConcurrentDictionary", static () => new(), []);
        ConcurrentDictionary<string, int>[] roots = [
            S.Deserialize<ConcurrentDictionary<string, int>>(root)!,
            S.Deserialize(root, typeof(ConcurrentDictionary<string, int>)).ShouldBeOfType<ConcurrentDictionary<string, int>>(),
            S.Deserialize<ConcurrentDictionary<string, int>>(root.AsSpan())!,
            S.Deserialize<ConcurrentDictionary<string, int>>(Encoding.UTF8.GetBytes(root).AsSpan())!,
            S.Deserialize(root, new XmlSerializerOptions(), rootInfo)!,
            S.Deserialize(root.AsSpan(), new XmlSerializerOptions(), rootInfo)!,
            S.Deserialize(Encoding.UTF8.GetBytes(root).AsSpan(), new XmlSerializerOptions(), rootInfo)!
        ];
        foreach (var value in roots) { VerifyNumbers(value); CompareXml(expectedRoot, S.Serialize(value)); }
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(root)))
        {
            VerifyNumbers(S.Deserialize<ConcurrentDictionary<string, int>>(stream)!); stream.CanRead.ShouldBeTrue();
        }
        var insensitive = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["A"] = 1 };
        var rebuilt = S.Deserialize<ConcurrentDictionary<string, int>>(S.Serialize(insensitive))!;
        insensitive.ContainsKey("a").ShouldBeTrue(); rebuilt.ContainsKey("A").ShouldBeTrue(); rebuilt.ContainsKey("a").ShouldBeFalse();
        rebuilt.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
        foreach (var context in contexts)
        {
            var external = new XmlSerializerOptions { TypeInfoResolver = context };
            var source = new ConcurrentDictionaryEnvelope { Values = insensitive };
            var copy = S.Deserialize<ConcurrentDictionaryEnvelope>(S.Serialize(source, external), external)!.Values!;
            copy.ContainsKey("A").ShouldBeTrue(); copy.ContainsKey("a").ShouldBeFalse(); copy["A"].ShouldBe(1);
            copy.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
        }
        var sharedOptions = new XmlSerializerOptions();
        var independent = new ConcurrentDictionary<string, int>[8];
        Parallel.For(0, independent.Length, i => independent[i] = S.Deserialize<ConcurrentDictionary<string, int>>(root, sharedOptions)!);
        sharedOptions.IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => sharedOptions.MaxDepth = 99);
        independent.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(independent.Length);
        foreach (var value in independent) VerifyNumbers(value);
        independent[0]["a"] = 99; independent[1]["a"].ShouldBe(1);
        var derived = S.Deserialize<Derived>("<Derived>" + Entries + "</Derived>")!;
        derived["a"].ShouldBe(1); derived["b"].ShouldBe(2);
        CompareXml(expectedRoot, S.Serialize<ConcurrentDictionary<string, int>>(derived));
        var selected = new XmlTypeInfo<ConcurrentDictionary<string, int>>("map", static () => new(), [], "urn:map");
        VerifyNumbers(S.Deserialize("<p:map xmlns:p='urn:map'>" + Entries + "</p:map>", new XmlSerializerOptions(), selected)!);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<map>" + Entries + "</map>", new XmlSerializerOptions(), selected));
        foreach (var context in contexts)
        {
            S.Deserialize<ConcurrentDictionaryEnvelope>("<Envelope xmlns='urn:envelope'/>", context)!.Values!["default"].ShouldBe(9);
            S.Deserialize<ConcurrentDictionaryEnvelope>("<Envelope xmlns='urn:envelope'><Values xmlns='urn:values' xmlns:xsi='" + Xsi + "' xsi:nil='true'/></Envelope>", context)!.Values.ShouldBeNull();
            (S.Deserialize<ConcurrentDictionaryEnvelope>("<Envelope xmlns='urn:envelope'><Values xmlns='urn:values'/></Envelope>", context)!.Values!).ShouldBeEmpty();
        }
        S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary xmlns:xsi='" + Xsi + "' xsi:nil='true'/>").ShouldBeNull();
        S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary/>").ShouldBeOfType<ConcurrentDictionary<string, int>>().ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary xmlns:xsi='" + Xsi + "'><Entry key='a'><Value xsi:nil='true'/></Entry></ConcurrentDictionary>"));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<ConcurrentDictionary<int, int>>("<ConcurrentDictionary/>"));

        static void VerifyNumbers(ConcurrentDictionary<string, int> value)
        {
            value.ShouldBeOfType<ConcurrentDictionary<string, int>>();
            value.Count.ShouldBe(2); value.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
            value.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(["a", "b"]).ShouldBeTrue(); value["a"].ShouldBe(1); value["b"].ShouldBe(2);
        }
        static void VerifyEnvelope(ConcurrentDictionaryEnvelope copy)
        {
            VerifyNumbers(copy.Values!);
            copy.Text.ShouldBeOfType<ConcurrentDictionary<string, string?>>(); copy.Text["a&\"<"].ShouldBe(""); copy.Text["nil"].ShouldBeNull();
            copy.Nullable.ShouldBeOfType<ConcurrentDictionary<string, int?>>(); copy.Nullable["nil"].ShouldBeNull(); copy.Nullable["n"].ShouldBe(3);
            copy.Leaves.ShouldBeOfType<ConcurrentDictionary<string, ConcurrentDictionaryLeaf>>(); copy.Leaves["leaf"].N.ShouldBe(7);
            copy.Nested.ShouldBeOfType<ConcurrentDictionary<string, ConcurrentDictionary<string, int>>>(); VerifyNumbers(copy.Nested["outer"]);
        }
    }

    [Test]
    public void Native_ordinal_duplicates_effects_weak_enumeration_and_shared_parser_policies_remain()
    {
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            StringComparer.Ordinal.Equals("é", "e\u0301").ShouldBeFalse();
            IDictionary native = new ConcurrentDictionary<string, int>();
            foreach (var (key, value) in new[] { ("é", 1), ("e\u0301", 2), ("A", 3), ("a", 4) }) native.Add(key, value);
            native.Count.ShouldBe(4); native["é"].ShouldBe(1); native["e\u0301"].ShouldBe(2);
            native["A"].ShouldBe(3); native["a"].ShouldBe(4);
            var distinct = S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary><Entry key='é'><Value>1</Value></Entry><Entry key='e\u0301'><Value>2</Value></Entry><Entry key='A'><Value>3</Value></Entry><Entry key='a'><Value>4</Value></Entry></ConcurrentDictionary>")!;
            distinct.Count.ShouldBe(4);
            foreach (DictionaryEntry item in native) distinct[(string)item.Key].ShouldBe((int)item.Value!);
            foreach (XmlSerializerContext context in new XmlSerializerContext[] { ConcurrentDictionaryDefaultContext.Default, ConcurrentDictionaryMetadataContext.Default })
            {
                const string ordinalInput = "<Envelope xmlns='urn:envelope'><Values xmlns='urn:values'><Entry xmlns='' key='é'><Value>1</Value></Entry><Entry xmlns='' key='e\u0301'><Value>2</Value></Entry><Entry xmlns='' key='A'><Value>3</Value></Entry><Entry xmlns='' key='a'><Value>4</Value></Entry></Values></Envelope>";
                var external = new XmlSerializerOptions { TypeInfoResolver = context };
                var generated = S.Deserialize<ConcurrentDictionaryEnvelope>(ordinalInput, external)!.Values!;
                generated.ShouldBeOfType<ConcurrentDictionary<string, int>>(); generated.Count.ShouldBe(4);
                generated.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
                foreach (DictionaryEntry item in native) generated[(string)item.Key].ShouldBe((int)item.Value!);
                external.IsReadOnly.ShouldBeTrue();
            }
            var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            const string duplicate = "<ConcurrentDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='a'><Value>intentionally-bad-not-read</Value></Entry></ConcurrentDictionary>";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(duplicate));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(stream, options)).Message.ShouldContain("Duplicate dictionary key.",Shouldly.Case.Sensitive);
            converter.Reads.ShouldBe(1); stream.CanRead.ShouldBeTrue();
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
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary>" + entry + "</ConcurrentDictionary>", options));
            converter.Reads.ShouldBe(reads);
        }
        // Native Add is after value conversion; a conversion failure is not duplicate handling.
        var bad = new CountingIntConverter(); var badOptions = new XmlSerializerOptions(); badOptions.Converters.Add(bad);
        TestRecord.Exception(() => S.Deserialize<ConcurrentDictionary<string, int>>(
            "<ConcurrentDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>bad</Value></Entry></ConcurrentDictionary>", badOptions)).ShouldBeOfType<XmlProcessingException>().InnerException.ShouldBeOfType<FormatException>();
        bad.Reads.ShouldBe(2);
        const string root = "<ConcurrentDictionary>" + Entries + "</ConcurrentDictionary>";
        const string dtd = "<!DOCTYPE ConcurrentDictionary [<!ENTITY n '2'>]><ConcurrentDictionary><Entry key='a'><Value>&n;</Value></Entry></ConcurrentDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(dtd));
        S.Deserialize<ConcurrentDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["a"].ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>("<!DOCTYPE ConcurrentDictionary SYSTEM 'urn:blocked'><ConcurrentDictionary/>", new XmlSerializerOptions { AllowDtd = true }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(root, new XmlSerializerOptions { MaxDepth = 2 }));
        S.Deserialize<ConcurrentDictionary<string, int>>(root, new XmlSerializerOptions { MaxCharactersInDocument = root.Length })!.Count.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(root, new XmlSerializerOptions { MaxCharactersInDocument = root.Length - 1 }));
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(root + "<extra/>")))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(stream)); stream.CanRead.ShouldBeTrue();
        }
        foreach (string xml in new[] {
            "<ConcurrentDictionary xmlns='urn:wrong'/>",
            "<ConcurrentDictionary><Entry xmlns='urn:wrong' key='a'><Value>1</Value></Entry></ConcurrentDictionary>",
            "<ConcurrentDictionary><Entry key='a'><Value xmlns='urn:wrong'>1</Value></Entry></ConcurrentDictionary>"
        }) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConcurrentDictionary<string, int>>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));

        var host = new GetterOnly();
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var manual = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => host, reflection.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<GetterOnly><Values>" + Entries + "</Values></GetterOnly>", new XmlSerializerOptions(), manual));
        host.Values.ShouldHaveSingleItem().Value.ShouldBe(9);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary>opaque</ConcurrentDictionary>", opaqueOptions)!["opaque"].ShouldBe(99);
        S.Serialize(new ConcurrentDictionary<string, int>(), opaqueOptions).ShouldBe("<ConcurrentDictionary>opaque</ConcurrentDictionary>");
        S.Deserialize<ConcurrentDictionary<string, int>>("<ConcurrentDictionary xmlns:xsi='" + Xsi + "' xsi:nil='true'/>", opaqueOptions).ShouldBeNull();
        XElement.Parse(S.Serialize<ConcurrentDictionary<string, int>?>(null, opaqueOptions)).Attribute(XName.Get("nil", Xsi))!.Value.ShouldBe("true");
        opaque.Reads.ShouldBe(1); opaque.Writes.ShouldBe(1);

        var writes = new CountingIntConverter(); var collisionOptions = new XmlSerializerOptions { DictionaryKeyPolicy = new KeyPolicy(static key => key.ToLowerInvariant()) };
        collisionOptions.Converters.Add(writes);
        var collision = new ConcurrentDictionary<string, int> { ["A"] = 1, ["a"] = 2 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(collision, collisionOptions));
        writes.Writes.ShouldBe(1); collision.Count.ShouldBe(2);

        // Pinned runtime b82454cad0aaaae3db2cf18fbf2cccc36e201ccc: buckets are acquired at first MoveNext, not GetEnumerator.
        var replaced = new ConcurrentDictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        var delayed = ((IDictionary)replaced).GetEnumerator();
        replaced.Clear(); replaced["c"] = 3;
        delayed.MoveNext().ShouldBeTrue(); delayed.Entry.Key.ShouldBe("c"); delayed.Entry.Value.ShouldBe(3);
        delayed.MoveNext().ShouldBeFalse();

        // Paired native control: int IsWriteAtomic updates node values in place; no topology changes or arbitrary schedules.
        var control = new ConcurrentDictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        var iterator = ((IDictionary)control).GetEnumerator();
        iterator.MoveNext().ShouldBeTrue(); var captured = iterator.Entry;
        control["a"] = 99; control["b"] = 99;
        captured.Value.ShouldBe(string.Equals((string)captured.Key, "a", StringComparison.Ordinal) ? 1 : 2);
        iterator.MoveNext().ShouldBeTrue(); iterator.Entry.Key.ShouldNotBe(captured.Key); iterator.Entry.Value.ShouldBe(99);
        iterator.MoveNext().ShouldBeFalse(); control["a"].ShouldBe(99); control["b"].ShouldBe(99);
        var live = new ConcurrentDictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        int callbacks = 0;
        var mutationOptions = new XmlSerializerOptions { DictionaryKeyPolicy = new KeyPolicy(key =>
        {
            if (callbacks++ == 0) { live["a"] = 99; live["b"] = 99; }
            return key;
        }) };
        var entries = XElement.Parse(S.Serialize(live, mutationOptions)).Elements("Entry").ToList();
        callbacks.ShouldBe(2); entries.Count.ShouldBe(2);
        entries.Select(e => (string)e.Attribute("key")!).ToHashSet(StringComparer.Ordinal).SetEquals(["a", "b"]).ShouldBeTrue();
        string firstKey = (string)entries[0].Attribute("key")!;
        entries[0].Element("Value")!.Value.ShouldBe(string.Equals(firstKey, "a", StringComparison.Ordinal) ? "1" : "2");
        entries[1].Element("Value")!.Value.ShouldBe("99");
        live["a"].ShouldBe(99); live["b"].ShouldBe(99);
        var reference = new ConcurrentDictionaryLeaf { N = 1 };
        var references = new ConcurrentDictionary<string, ConcurrentDictionaryLeaf> { ["leaf"] = reference };
        var referenceOptions = new XmlSerializerOptions { DictionaryKeyPolicy = new KeyPolicy(key => { reference.N = 99; return key; }) };
        XElement.Parse(S.Serialize(references, referenceOptions)).Element("Entry")!.Element("Value")!.Element("N")!.Value.ShouldBe("99");
        references["leaf"].ShouldBeSameAs(reference);
    }

    private static void CompareXml(string expected, string actual)
    {
        Compare(XElement.Parse(expected), XElement.Parse(actual));
        static void Compare(XElement wanted, XElement found)
        {
            // Fixture-only element comparison, not C14N or a mixed-content infoset comparison.
            // Expanded names/content matter; namespace prefixes and empty-tag spelling do not.
            found.Name.ShouldBe(wanted.Name);
            found.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString()).ShouldBe(wanted.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString()));
            found.Elements().Count().ShouldBe(wanted.Elements().Count());
            if (!wanted.HasElements) found.Value.ShouldBe(wanted.Value);
            // Only unqualified dictionary Entry siblings are unordered. Host/Leaf member order remains checked.
            var wantedChildren = wanted.Elements(); var foundChildren = found.Elements();
            if (wantedChildren.Any() && wantedChildren.All(e => e.Name == XName.Get("Entry") && e.Attribute("key") is not null))
            {
                foundChildren.ShouldAllMatch(e => { e.Name.ShouldBe(XName.Get("Entry")); e.Attribute("key").ShouldNotBeNull(); });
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
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; writer.WriteValue(value); }
    }
    private sealed class WholeConverter : XmlConverter<ConcurrentDictionary<string, int>>
    {
        internal int Reads, Writes;
        public override ConcurrentDictionary<string, int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options)
        { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return new() { ["opaque"] = 99 }; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ConcurrentDictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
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
