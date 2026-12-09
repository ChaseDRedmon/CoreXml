#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
using System.Collections;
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

public sealed class SortedDictionaryCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Entries = "<Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry>";
    private const string Sorted = "<Entry key=\"a\"><Value>1</Value></Entry><Entry key=\"b\"><Value>2</Value></Entry>";

    [Fact]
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
            Assert.NotNull(context.GetTypeInfo(typeof(SortedDictionaryLeaf)));
            var generated = Assert.IsType<XmlTypeInfo<SortedDictionaryEnvelope>>(context.GetTypeInfo(typeof(SortedDictionaryEnvelope)));
            Assert.Equal(typeof(SortedDictionary<string, int>), Assert.Single(generated.Properties, p => string.Equals(p.Name, "Values", StringComparison.Ordinal)).PropertyType);
            foreach (var info in new XmlTypeInfo[] { reflection, manual, generated })
            {
                var copy = Assert.IsType<SortedDictionaryEnvelope>(S.Deserialize(input, new XmlSerializerOptions(), info));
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
                VerifyEnvelope(copy); Assert.True(typedStream.CanRead);
                EqualXml(expected, S.Serialize(copy, new XmlSerializerOptions(), generated));
                EqualXml(expected, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(copy, new XmlSerializerOptions(), generated)));
                using var output = new MemoryStream();
                S.Serialize(output, copy, new XmlSerializerOptions(), generated); Assert.True(output.CanWrite);
                EqualXml(expected, Encoding.UTF8.GetString(output.ToArray()));
            }
            VerifyEnvelope(S.Deserialize<SortedDictionaryEnvelope>(input, context)!);
            VerifyEnvelope(S.Deserialize<SortedDictionaryEnvelope>(input.AsSpan(), context)!);
            VerifyEnvelope(S.Deserialize<SortedDictionaryEnvelope>(Encoding.UTF8.GetBytes(input).AsSpan(), context)!);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
            VerifyEnvelope(S.Deserialize<SortedDictionaryEnvelope>(stream, context)!); Assert.True(stream.CanRead);
            EqualXml(expected, S.Serialize(S.Deserialize<SortedDictionaryEnvelope>(input, context), context));
        }
        var options = new XmlSerializerOptions();
        VerifyEnvelope(S.Deserialize(input.AsSpan(), options, manual)!);
        VerifyEnvelope(S.Deserialize(Encoding.UTF8.GetBytes(input).AsSpan(), options, manual)!);
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(input)))
        {
            VerifyEnvelope(S.Deserialize(stream, options, manual)!); Assert.True(stream.CanRead);
        }
        var rootInfo = new XmlTypeInfo<SortedDictionary<string, int>>("SortedDictionary", static () => new(), []);
        SortedDictionary<string, int>[] roots = [
            S.Deserialize<SortedDictionary<string, int>>(root)!,
            Assert.IsType<SortedDictionary<string, int>>(S.Deserialize(root, typeof(SortedDictionary<string, int>))),
            S.Deserialize<SortedDictionary<string, int>>(root.AsSpan())!,
            S.Deserialize<SortedDictionary<string, int>>(Encoding.UTF8.GetBytes(root).AsSpan())!,
            S.Deserialize(root, new XmlSerializerOptions(), rootInfo)!,
            S.Deserialize(root.AsSpan(), new XmlSerializerOptions(), rootInfo)!,
            S.Deserialize(Encoding.UTF8.GetBytes(root).AsSpan(), new XmlSerializerOptions(), rootInfo)!
        ];
        foreach (var value in roots) { VerifyNumbers(value); Assert.Equal(expectedRoot, S.Serialize(value)); }
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(root)))
        {
            VerifyNumbers(S.Deserialize<SortedDictionary<string, int>>(stream)!); Assert.True(stream.CanRead);
        }
        var reverse = new SortedDictionary<string, int>(Comparer<string>.Create((a, b) => StringComparer.Ordinal.Compare(b, a))) { ["a"] = 1, ["b"] = 2 };
        const string reverseWire = "<SortedDictionary><Entry key=\"b\"><Value>2</Value></Entry><Entry key=\"a\"><Value>1</Value></Entry></SortedDictionary>";
        Assert.Equal(reverseWire, S.Serialize(reverse));
        Assert.Equal(reverseWire, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(reverse)));
        using (var stream = new MemoryStream())
        {
            S.Serialize(stream, reverse); Assert.True(stream.CanWrite);
            Assert.Equal(reverseWire, Encoding.UTF8.GetString(stream.ToArray()));
        }
        var rebuilt = S.Deserialize<SortedDictionary<string, int>>(reverseWire)!;
        VerifyNumbers(rebuilt); Assert.NotSame(reverse.Comparer, rebuilt.Comparer);
        Assert.Equal(new[] { "b", "a" }, reverse.Keys);
        var selected = new XmlTypeInfo<SortedDictionary<string, int>>("map", static () => new(), [], "urn:map");
        VerifyNumbers(S.Deserialize("<p:map xmlns:p='urn:map'>" + Entries + "</p:map>", new XmlSerializerOptions(), selected)!);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<map>" + Entries + "</map>", new XmlSerializerOptions(), selected));
        foreach (var context in contexts)
        {
            Assert.Equal(9, S.Deserialize<SortedDictionaryEnvelope>("<Envelope xmlns='urn:envelope'/>", context)!.Values!["default"]);
            Assert.Null(S.Deserialize<SortedDictionaryEnvelope>("<Envelope xmlns='urn:envelope'><Values xmlns='urn:values' xmlns:xsi='" + Xsi + "' xsi:nil='true'/></Envelope>", context)!.Values);
            Assert.Empty(S.Deserialize<SortedDictionaryEnvelope>("<Envelope xmlns='urn:envelope'><Values xmlns='urn:values'/></Envelope>", context)!.Values!);
        }
        Assert.Null(S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary xmlns:xsi='" + Xsi + "' xsi:nil='true'/>"));
        Assert.Empty(Assert.IsType<SortedDictionary<string, int>>(S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary/>")));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary xmlns:xsi='" + Xsi + "'><Entry key='a'><Value xsi:nil='true'/></Entry></SortedDictionary>"));
        Assert.Throws<NotSupportedException>(() => S.Deserialize<SortedDictionary<int, int>>("<SortedDictionary/>"));

        static void VerifyNumbers(SortedDictionary<string, int> value)
        {
            Assert.IsType<SortedDictionary<string, int>>(value);
            Assert.Same(Comparer<string>.Default, value.Comparer);
            Assert.Equal(new[] { "a", "b" }, value.Keys); Assert.Equal(new[] { 1, 2 }, value.Values);
        }
        static void VerifyEnvelope(SortedDictionaryEnvelope copy)
        {
            VerifyNumbers(copy.Values!);
            Assert.IsType<SortedDictionary<string, string?>>(copy.Text); Assert.Equal("", copy.Text["a&\"<"]); Assert.Null(copy.Text["nil"]);
            Assert.IsType<SortedDictionary<string, int?>>(copy.Nullable); Assert.Null(copy.Nullable["nil"]); Assert.Equal(3, copy.Nullable["n"]);
            Assert.IsType<SortedDictionary<string, SortedDictionaryLeaf>>(copy.Leaves); Assert.Equal(7, copy.Leaves["leaf"].N);
            Assert.IsType<SortedDictionary<string, SortedDictionary<string, int>>>(copy.Nested); VerifyNumbers(copy.Nested["outer"]);
        }
    }

    [Fact]
    public void Native_comparison_duplicates_precede_value_effects_and_shared_parser_policies_remain()
    {
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.False(StringComparer.Ordinal.Equals("é", "e\u0301"));
            Assert.Equal(0, Comparer<string>.Default.Compare("é", "e\u0301"));
            IDictionary native = new SortedDictionary<string, int>();
            Assert.False(native.Contains("é"));
            native.Add("é", 1); Assert.True(native.Contains("e\u0301"));
            Assert.IsType<ArgumentException>(Xunit.Record.Exception(() => native.Add("e\u0301", 2)));
            Assert.Equal(1, native["é"]);
            foreach (var (first, second) in new[] { ("a", "a"), ("é", "e\u0301") })
            {
                var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
                string duplicate = "<SortedDictionary><Entry key='" + first + "'><Value>1</Value></Entry><Entry key='" + second + "'><Value>intentionally-bad-not-read</Value></Entry></SortedDictionary>";
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(duplicate));
                Assert.Contains("Duplicate dictionary key '" + second + "'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(stream, options)).Message);
                Assert.Equal(1, converter.Reads); Assert.True(stream.CanRead);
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
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary>" + entry + "</SortedDictionary>", options));
            Assert.Equal(reads, converter.Reads);
        }
        // Native Add is after value conversion; a conversion failure is not duplicate handling.
        var bad = new CountingIntConverter(); var badOptions = new XmlSerializerOptions(); badOptions.Converters.Add(bad);
        Assert.IsType<FormatException>(Assert.IsType<XmlProcessingException>(Xunit.Record.Exception(() => S.Deserialize<SortedDictionary<string, int>>(
            "<SortedDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>bad</Value></Entry></SortedDictionary>", badOptions))).InnerException);
        Assert.Equal(2, bad.Reads);
        const string root = "<SortedDictionary>" + Entries + "</SortedDictionary>";
        const string dtd = "<!DOCTYPE SortedDictionary [<!ENTITY n '2'>]><SortedDictionary><Entry key='a'><Value>&n;</Value></Entry></SortedDictionary>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(dtd));
        Assert.Equal(2, S.Deserialize<SortedDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["a"]);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>("<!DOCTYPE SortedDictionary SYSTEM 'urn:blocked'><SortedDictionary/>", new XmlSerializerOptions { AllowDtd = true }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(root, new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Equal(2, S.Deserialize<SortedDictionary<string, int>>(root, new XmlSerializerOptions { MaxCharactersInDocument = root.Length })!.Count);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(root, new XmlSerializerOptions { MaxCharactersInDocument = root.Length - 1 }));
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(root + "<extra/>")))
        {
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(stream)); Assert.True(stream.CanRead);
        }
        foreach (string xml in new[] {
            "<SortedDictionary xmlns='urn:wrong'/>",
            "<SortedDictionary><Entry xmlns='urn:wrong' key='a'><Value>1</Value></Entry></SortedDictionary>",
            "<SortedDictionary><Entry key='a'><Value xmlns='urn:wrong'>1</Value></Entry></SortedDictionary>"
        }) Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedDictionary<string, int>>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));

        var host = new GetterOnly();
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var manual = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => host, reflection.Properties);
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<GetterOnly><Values>" + Entries + "</Values></GetterOnly>", new XmlSerializerOptions(), manual));
        Assert.Equal(9, Assert.Single(host.Values).Value);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Assert.Equal(99, S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary>opaque</SortedDictionary>", opaqueOptions)!["opaque"]);
        Assert.Equal("<SortedDictionary>opaque</SortedDictionary>", S.Serialize(new SortedDictionary<string, int>(), opaqueOptions));
        Assert.Null(S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary xmlns:xsi='" + Xsi + "' xsi:nil='true'/>", opaqueOptions));
        Assert.Equal("true", XElement.Parse(S.Serialize<SortedDictionary<string, int>?>(null, opaqueOptions)).Attribute(XName.Get("nil", Xsi))!.Value);
        Assert.Equal(1, opaque.Reads); Assert.Equal(1, opaque.Writes);
    }

    private static void EqualXml(string expected, string actual)
    {
        Compare(XElement.Parse(expected), XElement.Parse(actual));
        static void Compare(XElement wanted, XElement found)
        {
            // XML expanded names/content matter; namespace prefixes and empty-tag spelling do not.
            Assert.Equal(wanted.Name, found.Name);
            Assert.Equal(wanted.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString()),
                found.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).OrderBy(a => a.Name.ToString()));
            Assert.Equal(wanted.Elements().Count(), found.Elements().Count());
            if (!wanted.HasElements) Assert.Equal(wanted.Value, found.Value);
            foreach (var pair in wanted.Elements().Zip(found.Elements())) Compare(pair.First, pair.Second);
        }
    }
    public sealed class GetterOnly { public SortedDictionary<string, int> Values { get; } = new() { ["default"] = 9 }; }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class WholeConverter : XmlConverter<SortedDictionary<string, int>>
    {
        internal int Reads, Writes;
        public override SortedDictionary<string, int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return new() { ["opaque"] = 99 }; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, SortedDictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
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
