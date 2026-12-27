#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
using System.Collections;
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

public sealed class SortedDictionaryCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Entries = "<Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry>";
    private const string Sorted = "<Entry key=\"a\"><Value>1</Value></Entry><Entry key=\"b\"><Value>2</Value></Entry>";

    [Test]
    public void Existing_runtime_and_generated_ordinary_contracts_preserve_exact_native_sorted_targets()
    {
        const string root = "<SortedDictionary>" + Entries + "</SortedDictionary>";
        const string expectedRoot = "<SortedDictionary>" + Sorted + "</SortedDictionary>";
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
            "<Nested xmlns=''><Entry key='outer'><Value>" + Sorted + "</Value></Entry></Nested></Envelope>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(SortedDictionaryEnvelope))!;
        var manual = new XmlTypeInfo<SortedDictionaryEnvelope>("Envelope", static () => new(), reflection.Properties, "urn:envelope");
        XmlSerializerContext[] contexts = [SortedDictionaryDefaultContext.Default, SortedDictionaryMetadataContext.Default];
        foreach (var context in contexts)
        {
            context.GetTypeInfo(typeof(SortedDictionaryLeaf)).ShouldNotBeNull();
            var generated = context.GetTypeInfo(typeof(SortedDictionaryEnvelope)).ShouldBeOfType<XmlTypeInfo<SortedDictionaryEnvelope>>();
            generated.Properties.Where(p => string.Equals(p.Name, "Values", StringComparison.Ordinal)).ShouldHaveSingleItem().PropertyType.ShouldBe(typeof(SortedDictionary<string, int>));
            foreach (var info in new XmlTypeInfo[] { reflection, manual, generated })
            {
                var copy = S.Deserialize(input, new XmlSerializerOptions(), info).ShouldBeOfType<SortedDictionaryEnvelope>();
                VerifyEnvelope(copy);
                EqualXml(expected, S.Serialize(copy, new XmlSerializerOptions(), info));
            }
            var external = new XmlSerializerOptions { TypeInfoResolver = context };
            VerifyEnvelope(S.Deserialize<SortedDictionaryEnvelope>(input, external)!);
            VerifyEnvelope(S.Deserialize(input.AsSpan(), new XmlSerializerOptions(), generated)!);
            VerifyEnvelope(S.Deserialize(Encoding.UTF8.GetBytes(input).AsSpan(), new XmlSerializerOptions(), generated)!);
            using (var typedStream = new MemoryStream(Encoding.UTF8.GetBytes(input)))
            {
                var copy = S.Deserialize(typedStream, new XmlSerializerOptions(), generated)!;
                VerifyEnvelope(copy); typedStream.CanRead.ShouldBeTrue();
                EqualXml(expected, S.Serialize(copy, new XmlSerializerOptions(), generated));
                EqualXml(expected, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(copy, new XmlSerializerOptions(), generated)));
                using var output = new MemoryStream();
                S.Serialize(output, copy, new XmlSerializerOptions(), generated); output.CanWrite.ShouldBeTrue();
                EqualXml(expected, Encoding.UTF8.GetString(output.ToArray()));
            }
            VerifyEnvelope(S.Deserialize<SortedDictionaryEnvelope>(input, context)!);
            VerifyEnvelope(S.Deserialize<SortedDictionaryEnvelope>(input.AsSpan(), context)!);
            VerifyEnvelope(S.Deserialize<SortedDictionaryEnvelope>(Encoding.UTF8.GetBytes(input).AsSpan(), context)!);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
            VerifyEnvelope(S.Deserialize<SortedDictionaryEnvelope>(stream, context)!); stream.CanRead.ShouldBeTrue();
            EqualXml(expected, S.Serialize(S.Deserialize<SortedDictionaryEnvelope>(input, context), context));
        }
        var options = new XmlSerializerOptions();
        VerifyEnvelope(S.Deserialize(input.AsSpan(), options, manual)!);
        VerifyEnvelope(S.Deserialize(Encoding.UTF8.GetBytes(input).AsSpan(), options, manual)!);
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(input)))
        {
            VerifyEnvelope(S.Deserialize(stream, options, manual)!); stream.CanRead.ShouldBeTrue();
        }
        var rootInfo = new XmlTypeInfo<SortedDictionary<string, int>>("SortedDictionary", static () => new(), []);
        SortedDictionary<string, int>[] roots = [
            S.Deserialize<SortedDictionary<string, int>>(root)!,
            S.Deserialize(root, typeof(SortedDictionary<string, int>)).ShouldBeOfType<SortedDictionary<string, int>>(),
            S.Deserialize<SortedDictionary<string, int>>(root.AsSpan())!,
            S.Deserialize<SortedDictionary<string, int>>(Encoding.UTF8.GetBytes(root).AsSpan())!,
            S.Deserialize(root, new XmlSerializerOptions(), rootInfo)!,
            S.Deserialize(root.AsSpan(), new XmlSerializerOptions(), rootInfo)!,
            S.Deserialize(Encoding.UTF8.GetBytes(root).AsSpan(), new XmlSerializerOptions(), rootInfo)!
        ];
        foreach (var value in roots) { VerifyNumbers(value); S.Serialize(value).ShouldBe(expectedRoot); }
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(root)))
        {
            VerifyNumbers(S.Deserialize<SortedDictionary<string, int>>(stream)!); stream.CanRead.ShouldBeTrue();
        }
        var reverse = new SortedDictionary<string, int>(Comparer<string>.Create((a, b) => StringComparer.Ordinal.Compare(b, a))) { ["a"] = 1, ["b"] = 2 };
        const string reverseWire = "<SortedDictionary><Entry key=\"b\"><Value>2</Value></Entry><Entry key=\"a\"><Value>1</Value></Entry></SortedDictionary>";
        S.Serialize(reverse).ShouldBe(reverseWire);
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(reverse)).ShouldBe(reverseWire);
        using (var stream = new MemoryStream())
        {
            S.Serialize(stream, reverse); stream.CanWrite.ShouldBeTrue();
            Encoding.UTF8.GetString(stream.ToArray()).ShouldBe(reverseWire);
        }
        var rebuilt = S.Deserialize<SortedDictionary<string, int>>(reverseWire)!;
        VerifyNumbers(rebuilt); rebuilt.Comparer.ShouldNotBeSameAs(reverse.Comparer);
        reverse.Keys.ShouldBe(new[] { "b", "a" });
        var selected = new XmlTypeInfo<SortedDictionary<string, int>>("map", static () => new(), [], "urn:map");
        VerifyNumbers(S.Deserialize("<p:map xmlns:p='urn:map'>" + Entries + "</p:map>", new XmlSerializerOptions(), selected)!);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<map>" + Entries + "</map>", new XmlSerializerOptions(), selected));
        foreach (var context in contexts)
        {
            S.Deserialize<SortedDictionaryEnvelope>("<Envelope xmlns='urn:envelope'/>", context)!.Values!["default"].ShouldBe(9);
            S.Deserialize<SortedDictionaryEnvelope>("<Envelope xmlns='urn:envelope'><Values xmlns='urn:values' xmlns:xsi='" + Xsi + "' xsi:nil='true'/></Envelope>", context)!.Values.ShouldBeNull();
            (S.Deserialize<SortedDictionaryEnvelope>("<Envelope xmlns='urn:envelope'><Values xmlns='urn:values'/></Envelope>", context)!.Values!).ShouldBeEmpty();
        }
        S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary xmlns:xsi='" + Xsi + "' xsi:nil='true'/>").ShouldBeNull();
        S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary/>").ShouldBeOfType<SortedDictionary<string, int>>().ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary xmlns:xsi='" + Xsi + "'><Entry key='a'><Value xsi:nil='true'/></Entry></SortedDictionary>"));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<SortedDictionary<int, int>>("<SortedDictionary/>"));

        static void VerifyNumbers(SortedDictionary<string, int> value)
        {
            value.ShouldBeOfType<SortedDictionary<string, int>>();
            value.Comparer.ShouldBeSameAs(Comparer<string>.Default);
            value.Keys.ShouldBe(new[] { "a", "b" }); value.Values.ShouldBe(new[] { 1, 2 });
        }
        static void VerifyEnvelope(SortedDictionaryEnvelope copy)
        {
            VerifyNumbers(copy.Values!);
            copy.Text.ShouldBeOfType<SortedDictionary<string, string?>>(); copy.Text["a&\"<"].ShouldBe(""); copy.Text["nil"].ShouldBeNull();
            copy.Nullable.ShouldBeOfType<SortedDictionary<string, int?>>(); copy.Nullable["nil"].ShouldBeNull(); copy.Nullable["n"].ShouldBe(3);
            copy.Leaves.ShouldBeOfType<SortedDictionary<string, SortedDictionaryLeaf>>(); copy.Leaves["leaf"].N.ShouldBe(7);
            copy.Nested.ShouldBeOfType<SortedDictionary<string, SortedDictionary<string, int>>>(); VerifyNumbers(copy.Nested["outer"]);
        }
    }

    [Test]
    public void Native_comparison_duplicates_precede_value_effects_and_shared_parser_policies_remain()
    {
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            StringComparer.Ordinal.Equals("é", "e\u0301").ShouldBeFalse();
            Comparer<string>.Default.Compare("é", "e\u0301").ShouldBe(0);
            IDictionary native = new SortedDictionary<string, int>();
            native.Contains("é").ShouldBeFalse();
            native.Add("é", 1); native.Contains("e\u0301").ShouldBeTrue();
            TestRecord.Exception(() => native.Add("e\u0301", 2)).ShouldBeOfType<ArgumentException>();
            native["é"].ShouldBe(1);
            foreach (var (first, second) in new[] { ("a", "a"), ("é", "e\u0301") })
            {
                var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
                string duplicate = "<SortedDictionary><Entry key='" + first + "'><Value>1</Value></Entry><Entry key='" + second + "'><Value>intentionally-bad-not-read</Value></Entry></SortedDictionary>";
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(duplicate));
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(stream, options)).Message.ShouldContain("Duplicate dictionary key.",Shouldly.Case.Sensitive);
                converter.Reads.ShouldBe(1); stream.CanRead.ShouldBeTrue();
            }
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
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary>" + entry + "</SortedDictionary>", options));
            converter.Reads.ShouldBe(reads);
        }
        // Native Add is after value conversion; a conversion failure is not duplicate handling.
        var bad = new CountingIntConverter(); var badOptions = new XmlSerializerOptions(); badOptions.Converters.Add(bad);
        TestRecord.Exception(() => S.Deserialize<SortedDictionary<string, int>>(
            "<SortedDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>bad</Value></Entry></SortedDictionary>", badOptions)).ShouldBeOfType<XmlProcessingException>().InnerException.ShouldBeOfType<FormatException>();
        bad.Reads.ShouldBe(2);
        const string root = "<SortedDictionary>" + Entries + "</SortedDictionary>";
        const string dtd = "<!DOCTYPE SortedDictionary [<!ENTITY n '2'>]><SortedDictionary><Entry key='a'><Value>&n;</Value></Entry></SortedDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(dtd));
        S.Deserialize<SortedDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["a"].ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>("<!DOCTYPE SortedDictionary SYSTEM 'urn:blocked'><SortedDictionary/>", new XmlSerializerOptions { AllowDtd = true }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(root, new XmlSerializerOptions { MaxDepth = 2 }));
        S.Deserialize<SortedDictionary<string, int>>(root, new XmlSerializerOptions { MaxCharactersInDocument = root.Length })!.Count.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(root, new XmlSerializerOptions { MaxCharactersInDocument = root.Length - 1 }));
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(root + "<extra/>")))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(stream)); stream.CanRead.ShouldBeTrue();
        }
        foreach (string xml in new[] {
            "<SortedDictionary xmlns='urn:wrong'/>",
            "<SortedDictionary><Entry xmlns='urn:wrong' key='a'><Value>1</Value></Entry></SortedDictionary>",
            "<SortedDictionary><Entry key='a'><Value xmlns='urn:wrong'>1</Value></Entry></SortedDictionary>"
        }) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));

        var host = new GetterOnly();
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var manual = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => host, reflection.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<GetterOnly><Values>" + Entries + "</Values></GetterOnly>", new XmlSerializerOptions(), manual));
        host.Values.ShouldHaveSingleItem().Value.ShouldBe(9);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary>opaque</SortedDictionary>", opaqueOptions)!["opaque"].ShouldBe(99);
        S.Serialize(new SortedDictionary<string, int>(), opaqueOptions).ShouldBe("<SortedDictionary>opaque</SortedDictionary>");
        S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary xmlns:xsi='" + Xsi + "' xsi:nil='true'/>", opaqueOptions).ShouldBeNull();
        XElement.Parse(S.Serialize<SortedDictionary<string, int>?>(null, opaqueOptions)).Attribute(XName.Get("nil", Xsi))!.Value.ShouldBe("true");
        opaque.Reads.ShouldBe(1); opaque.Writes.ShouldBe(1);
    }

    private static void EqualXml(string expected, string actual)
    {
        Compare(XElement.Parse(expected), XElement.Parse(actual));
        static void Compare(XElement wanted, XElement found)
        {
            // XML expanded names/content matter; namespace prefixes and empty-tag spelling do not.
            found.Name.ShouldBe(wanted.Name);
            found.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString()).ShouldBe(wanted.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString()));
            found.Elements().Count().ShouldBe(wanted.Elements().Count());
            if (!wanted.HasElements) found.Value.ShouldBe(wanted.Value);
            foreach (var pair in wanted.Elements().Zip(found.Elements())) Compare(pair.First, pair.Second);
        }
    }
    public sealed class GetterOnly { public SortedDictionary<string, int> Values { get; } = new() { ["default"] = 9 }; }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads;
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class WholeConverter : XmlConverter<SortedDictionary<string, int>>
    {
        internal int Reads, Writes;
        public override SortedDictionary<string, int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options)
        { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return new() { ["opaque"] = 99 }; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, SortedDictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class SortedDictionaryLeaf { public int N { get; set; } }
[XmlRoot("Envelope", Namespace = "urn:envelope")]
public sealed class SortedDictionaryEnvelope
{
    [XmlElement("Values", Namespace = "urn:values")] public SortedDictionary<string, int>? Values { get; set; } = new() { ["default"] = 9 };
    public SortedDictionary<string, string?> Text { get; set; } = new();
    public SortedDictionary<string, int?> Nullable { get; set; } = new();
    public SortedDictionary<string, SortedDictionaryLeaf> Leaves { get; set; } = new();
    public SortedDictionary<string, SortedDictionary<string, int>> Nested { get; set; } = new();
}
[XmlSerializable(typeof(SortedDictionaryEnvelope))]
public partial class SortedDictionaryDefaultContext : XmlSerializerContext;
[XmlSerializable(typeof(SortedDictionaryEnvelope), GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class SortedDictionaryMetadataContext : XmlSerializerContext;
