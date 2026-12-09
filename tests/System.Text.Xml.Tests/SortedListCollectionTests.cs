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

public sealed class SortedListCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Entries = "<Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry>";
    private const string Sorted = "<Entry key=\"a\"><Value>1</Value></Entry><Entry key=\"b\"><Value>2</Value></Entry>";

    [Fact]
    public void Existing_runtime_and_generated_ordinary_contracts_preserve_exact_native_sorted_targets()
    {
        const string root = "<SortedList>" + Entries + "</SortedList>";
        const string expectedRoot = "<SortedList>" + Sorted + "</SortedList>";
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
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(SortedListEnvelope))!;
        var manual = new XmlTypeInfo<SortedListEnvelope>("Envelope", static () => new(), reflection.Properties, "urn:envelope");
        XmlSerializerContext[] contexts = [SortedListDefaultContext.Default, SortedListMetadataContext.Default];
        foreach (var context in contexts)
        {
            Assert.NotNull(context.GetTypeInfo(typeof(SortedListLeaf)));
            var generated = Assert.IsType<XmlTypeInfo<SortedListEnvelope>>(context.GetTypeInfo(typeof(SortedListEnvelope)));
            Assert.Equal(typeof(SortedList<string, int>), Assert.Single(generated.Properties, p => string.Equals(p.Name, "Values", StringComparison.Ordinal)).PropertyType);
            foreach (var info in new XmlTypeInfo[] { reflection, manual, generated })
            {
                var copy = Assert.IsType<SortedListEnvelope>(S.Deserialize(input, new XmlSerializerOptions(), info));
                VerifyEnvelope(copy);
                EqualXml(expected, S.Serialize(copy, new XmlSerializerOptions(), info));
            }
            var external = new XmlSerializerOptions { TypeInfoResolver = context };
            VerifyEnvelope(S.Deserialize<SortedListEnvelope>(input, external)!);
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
            var fresh = S.Deserialize<SortedListEnvelope>(input, context)!;
            var another = S.Deserialize<SortedListEnvelope>(input, context)!;
            VerifyEnvelope(fresh); VerifyEnvelope(another);
            Assert.NotSame(fresh.Values, another.Values);
            Assert.NotSame(fresh.Nested["outer"], another.Nested["outer"]);
            VerifyEnvelope(S.Deserialize<SortedListEnvelope>(input.AsSpan(), context)!);
            VerifyEnvelope(S.Deserialize<SortedListEnvelope>(Encoding.UTF8.GetBytes(input).AsSpan(), context)!);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
            VerifyEnvelope(S.Deserialize<SortedListEnvelope>(stream, context)!); Assert.True(stream.CanRead);
            EqualXml(expected, S.Serialize(S.Deserialize<SortedListEnvelope>(input, context), context));
        }
        var options = new XmlSerializerOptions();
        VerifyEnvelope(S.Deserialize(input.AsSpan(), options, manual)!);
        VerifyEnvelope(S.Deserialize(Encoding.UTF8.GetBytes(input).AsSpan(), options, manual)!);
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(input)))
        {
            VerifyEnvelope(S.Deserialize(stream, options, manual)!); Assert.True(stream.CanRead);
        }
        var rootInfo = new XmlTypeInfo<SortedList<string, int>>("SortedList", static () => new(), []);
        SortedList<string, int>[] roots = [
            S.Deserialize<SortedList<string, int>>(root)!,
            Assert.IsType<SortedList<string, int>>(S.Deserialize(root, typeof(SortedList<string, int>))),
            S.Deserialize<SortedList<string, int>>(root.AsSpan())!,
            S.Deserialize<SortedList<string, int>>(Encoding.UTF8.GetBytes(root).AsSpan())!,
            S.Deserialize(root, new XmlSerializerOptions(), rootInfo)!,
            S.Deserialize(root.AsSpan(), new XmlSerializerOptions(), rootInfo)!,
            S.Deserialize(Encoding.UTF8.GetBytes(root).AsSpan(), new XmlSerializerOptions(), rootInfo)!
        ];
        foreach (var value in roots) { VerifyNumbers(value); Assert.Equal(expectedRoot, S.Serialize(value)); }
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(root)))
        {
            VerifyNumbers(S.Deserialize<SortedList<string, int>>(stream)!); Assert.True(stream.CanRead);
        }
        var reverse = new SortedList<string, int>(Comparer<string>.Create((a, b) => StringComparer.Ordinal.Compare(b, a))) { ["a"] = 1, ["b"] = 2 };
        const string reverseWire = "<SortedList><Entry key=\"b\"><Value>2</Value></Entry><Entry key=\"a\"><Value>1</Value></Entry></SortedList>";
        Assert.Equal(reverseWire, S.Serialize(reverse));
        Assert.Equal(reverseWire, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(reverse)));
        using (var stream = new MemoryStream())
        {
            S.Serialize(stream, reverse); Assert.True(stream.CanWrite);
            Assert.Equal(reverseWire, Encoding.UTF8.GetString(stream.ToArray()));
        }
        var rebuilt = S.Deserialize<SortedList<string, int>>(reverseWire)!;
        VerifyNumbers(rebuilt); Assert.NotSame(reverse.Comparer, rebuilt.Comparer);
        Assert.Equal(new[] { "b", "a" }, reverse.Keys); Assert.Equal(new[] { 2, 1 }, reverse.Values);
        var selected = new XmlTypeInfo<SortedList<string, int>>("map", static () => new(), [], "urn:map");
        VerifyNumbers(S.Deserialize("<p:map xmlns:p='urn:map'>" + Entries + "</p:map>", new XmlSerializerOptions(), selected)!);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<map>" + Entries + "</map>", new XmlSerializerOptions(), selected));
        foreach (var context in contexts)
        {
            Assert.Equal(9, S.Deserialize<SortedListEnvelope>("<Envelope xmlns='urn:envelope'/>", context)!.Values!["default"]);
            Assert.Null(S.Deserialize<SortedListEnvelope>("<Envelope xmlns='urn:envelope'><Values xmlns='urn:values' xmlns:xsi='" + Xsi + "' xsi:nil='true'/></Envelope>", context)!.Values);
            Assert.Empty(S.Deserialize<SortedListEnvelope>("<Envelope xmlns='urn:envelope'><Values xmlns='urn:values'/></Envelope>", context)!.Values!);
        }
        Assert.Null(S.Deserialize<SortedList<string, int>>("<SortedList xmlns:xsi='" + Xsi + "' xsi:nil='true'/>"));
        Assert.Empty(Assert.IsType<SortedList<string, int>>(S.Deserialize<SortedList<string, int>>("<SortedList/>")));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedList<string, int>>("<SortedList xmlns:xsi='" + Xsi + "'><Entry key='a'><Value xsi:nil='true'/></Entry></SortedList>"));
        Assert.Throws<NotSupportedException>(() => S.Deserialize<SortedList<int, int>>("<SortedList/>"));

        static void VerifyNumbers(SortedList<string, int> value)
        {
            Assert.IsType<SortedList<string, int>>(value);
            Assert.Equal(2, value.Count); Assert.Same(Comparer<string>.Default, value.Comparer);
            Assert.Equal(new[] { "a", "b" }, value.Keys); Assert.Equal(new[] { 1, 2 }, value.Values);
        }
        static void VerifyEnvelope(SortedListEnvelope copy)
        {
            VerifyNumbers(copy.Values!);
            Assert.IsType<SortedList<string, string?>>(copy.Text); Assert.Equal("", copy.Text["a&\"<"]); Assert.Null(copy.Text["nil"]);
            Assert.IsType<SortedList<string, int?>>(copy.Nullable); Assert.Null(copy.Nullable["nil"]); Assert.Equal(3, copy.Nullable["n"]);
            Assert.IsType<SortedList<string, SortedListLeaf>>(copy.Leaves); Assert.Equal(7, copy.Leaves["leaf"].N);
            Assert.IsType<SortedList<string, SortedList<string, int>>>(copy.Nested); VerifyNumbers(copy.Nested["outer"]);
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
            IDictionary native = new SortedList<string, int>();
            Assert.False(native.Contains("é"));
            native.Add("é", 1); Assert.True(native.Contains("e\u0301"));
            Assert.IsType<ArgumentException>(Xunit.Record.Exception(() => native.Add("e\u0301", 2)));
            Assert.Single(native); Assert.Equal(1, native["é"]);
            foreach (var (first, second) in new[] { ("a", "a"), ("é", "e\u0301") })
            {
                var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
                string duplicate = "<SortedList><Entry key='" + first + "'><Value>1</Value></Entry><Entry key='" + second + "'><Value>intentionally-bad-not-read</Value></Entry></SortedList>";
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(duplicate));
                Assert.Contains("Duplicate dictionary key '" + second + "'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedList<string, int>>(stream, options)).Message);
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
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedList<string, int>>("<SortedList>" + entry + "</SortedList>", options));
            Assert.Equal(reads, converter.Reads);
        }
        // Native Add is after value conversion; a conversion failure is not duplicate handling.
        var bad = new CountingIntConverter(); var badOptions = new XmlSerializerOptions(); badOptions.Converters.Add(bad);
        Assert.IsType<FormatException>(Assert.IsType<XmlProcessingException>(Xunit.Record.Exception(() => S.Deserialize<SortedList<string, int>>(
            "<SortedList><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>bad</Value></Entry></SortedList>", badOptions))).InnerException);
        Assert.Equal(2, bad.Reads);
        const string root = "<SortedList>" + Entries + "</SortedList>";
        const string dtd = "<!DOCTYPE SortedList [<!ENTITY n '2'>]><SortedList><Entry key='a'><Value>&n;</Value></Entry></SortedList>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedList<string, int>>(dtd));
        Assert.Equal(2, S.Deserialize<SortedList<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["a"]);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedList<string, int>>("<!DOCTYPE SortedList SYSTEM 'urn:blocked'><SortedList/>", new XmlSerializerOptions { AllowDtd = true }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedList<string, int>>(root, new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Equal(2, S.Deserialize<SortedList<string, int>>(root, new XmlSerializerOptions { MaxCharactersInDocument = root.Length })!.Count);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedList<string, int>>(root, new XmlSerializerOptions { MaxCharactersInDocument = root.Length - 1 }));
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(root + "<extra/>")))
        {
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedList<string, int>>(stream)); Assert.True(stream.CanRead);
        }
        foreach (string xml in new[] {
            "<SortedList xmlns='urn:wrong'/>",
            "<SortedList><Entry xmlns='urn:wrong' key='a'><Value>1</Value></Entry></SortedList>",
            "<SortedList><Entry key='a'><Value xmlns='urn:wrong'>1</Value></Entry></SortedList>"
        }) Assert.Throws<XmlProcessingException>(() => S.Deserialize<SortedList<string, int>>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));

        var host = new GetterOnly();
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!;
        var manual = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => host, reflection.Properties);
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<GetterOnly><Values>" + Entries + "</Values></GetterOnly>", new XmlSerializerOptions(), manual));
        Assert.Equal(9, Assert.Single(host.Values).Value);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Assert.Equal(99, S.Deserialize<SortedList<string, int>>("<SortedList>opaque</SortedList>", opaqueOptions)!["opaque"]);
        Assert.Equal("<SortedList>opaque</SortedList>", S.Serialize(new SortedList<string, int>(), opaqueOptions));
        Assert.Null(S.Deserialize<SortedList<string, int>>("<SortedList xmlns:xsi='" + Xsi + "' xsi:nil='true'/>", opaqueOptions));
        Assert.Equal("true", XElement.Parse(S.Serialize<SortedList<string, int>?>(null, opaqueOptions)).Attribute(XName.Get("nil", Xsi))!.Value);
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
    public sealed class GetterOnly { public SortedList<string, int> Values { get; } = new() { ["default"] = 9 }; }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Reads;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class WholeConverter : XmlConverter<SortedList<string, int>>
    {
        internal int Reads, Writes;
        public override SortedList<string, int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return new() { ["opaque"] = 99 }; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, SortedList<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

public sealed class SortedListLeaf { public int N { get; set; } }
[XmlRoot("Envelope", Namespace = "urn:envelope")]
public sealed class SortedListEnvelope
{
    [XmlElement("Values", Namespace = "urn:values")] public SortedList<string, int>? Values { get; set; } = new() { ["default"] = 9 };
    public SortedList<string, string?> Text { get; set; } = new();
    public SortedList<string, int?> Nullable { get; set; } = new();
    public SortedList<string, SortedListLeaf> Leaves { get; set; } = new();
    public SortedList<string, SortedList<string, int>> Nested { get; set; } = new();
}
[XmlSerializable(typeof(SortedListEnvelope))]
public partial class SortedListDefaultContext : XmlSerializerContext;
[XmlSerializable(typeof(SortedListEnvelope), GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class SortedListMetadataContext : XmlSerializerContext;
