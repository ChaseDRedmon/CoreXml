using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class RuntimeTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static XmlSerializerOptions Strict() => new() { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
    private static XmlSerializerOptions Generated() => new() { TypeInfoResolver = new TestContext() };

    [Fact]
    public void Object_mapping_roundtrips_with_both_resolvers()
    {
        var value = new Record
        {
            Id = 7, Label = "<x>&Ω", Count = 42, Numbers = [1, 2],
            Children = [new Child { Name = "c" }], Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["a<>&"] = new() { Name = "v" } },
            Strings = new Dictionary<string, string?>(StringComparer.Ordinal) { ["nil"] = null, ["empty"] = "" },
            @event = "keyword", Optional = 3, Bytes = [0, 255]
        };
        var reflection = Serializer.Serialize(value);
        Assert.Equal(reflection, Serializer.Serialize(value, Generated()));
        Assert.DoesNotContain("hidden", reflection);
        foreach (var options in new[] { new XmlSerializerOptions(), Generated() })
        {
            var result = Serializer.Deserialize<Record>(reflection, options)!;
            Assert.Equal(7, result.Id); Assert.Equal("<x>&Ω", result.Label); Assert.Equal(42, result.Count);
            Assert.Equal([1, 2], result.Numbers); Assert.Equal("c", Assert.Single(result.Children).Name);
            Assert.Equal("v", result.Map["a<>&"].Name); Assert.Null(result.Strings["nil"]); Assert.Equal("", result.Strings["empty"]);
            Assert.Equal("keyword", result.@event); Assert.Equal(3, result.Optional); Assert.Equal(new byte[] { 0, 255 }, result.Bytes);
            Assert.Equal(reflection, Serializer.Serialize(result, options));
        }
    }

    [Fact]
    public void Dictionary_entries_reset_default_namespace_in_strict_and_skip_modes()
    {
        var value = new NamespacedDictionary { Values = new(StringComparer.Ordinal) { ["key"] = 12 } };
        var xml = Serializer.Serialize(value);
        var doc = XDocument.Parse(xml);
        Assert.Equal(XNamespace.None, doc.Descendants("Entry").Single().Name.Namespace);
        foreach (var options in new[] { Strict(), new XmlSerializerOptions() })
            Assert.Equal(12, Serializer.Deserialize<NamespacedDictionary>(xml, options)!.Values["key"]);
    }

    [Fact]
    public void Namespace_binding_matches_expanded_name_and_xml_attributes()
    {
        var result = Serializer.Deserialize<NamespaceModel>("<p:r xmlns:p='urn:r' xmlns:a='urn:a' a:id='4' xml:lang='en'><p:value>ok</p:value></p:r>", Strict())!;
        Assert.Equal(4, result.Id); Assert.Equal("ok", result.Value); Assert.Equal("en", result.Language);
        var xml = Serializer.Serialize(result);
        Assert.Equal("en", Serializer.Deserialize<NamespaceModel>(xml, Strict())!.Language);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<NamespaceModel>("<r xmlns='urn:r' id='4'/>", Strict()));
    }

    [Fact]
    public void Inherited_ignore_mapping_and_required_flags_match_generated()
    {
        var value = new InheritedRecord { Value = 2, Secret = "do-not-disclose" };
        var xml = Serializer.Serialize(value);
        Assert.DoesNotContain("Secret", xml); Assert.DoesNotContain("do-not-disclose", xml);
        Assert.Contains("renamed", xml);
        Assert.Equal(xml, Serializer.Serialize(value, Generated()));
        foreach (var options in new[] { new XmlSerializerOptions(), Generated() })
        {
            Assert.Equal(2, Serializer.Deserialize<InheritedRecord>(xml, options)!.Value);
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<InheritedRecord>("<InheritedRecord/>", options));
        }
    }

    [Theory]
    [InlineData("<String/>", "")]
    [InlineData("<String></String>", "")]
    [InlineData("<String>&lt;&amp;&gt;&quot;&apos;</String>", "<&>\"'")]
    [InlineData("<String><![CDATA[<x>]]>tail</String>", "<x>tail")]
    [InlineData("<?xml version='1.0'?><!--before--><String>a<!--c--><?pi x?>b</String>", "ab")]
    [InlineData("<String>a\r\nb\rc</String>", "a\nb\nc")]
    [InlineData("<String>&#x1F600;</String>", "😀")]
    public void Xml_text_and_lexical_rules(string xml, string expected) => Assert.Equal(expected, Serializer.Deserialize<string>(xml));

    [Theory]
    [InlineData("")]
    [InlineData("<String>")]
    [InlineData("<String></string>")]
    [InlineData("<String/><String/>")]
    [InlineData("<String>&unknown;</String>")]
    [InlineData("<String>&#0;</String>")]
    [InlineData("<String>&#xD800;</String>")]
    [InlineData("<String>\u0001</String>")]
    [InlineData("<String>bad]]>text</String>")]
    [InlineData("<String x='1' x='2'/>")]
    [InlineData("<String p:x='1'/>")]
    [InlineData("<String xmlns:p='u' xmlns:q='u' p:x='1' q:x='2'/>")]
    [InlineData("<String xmlns:xml='wrong'/>")]
    [InlineData("<String xmlns:xmlns='u'/>")]
    [InlineData("<?xml version='1.1'?><String/>")]
    [InlineData("<String><!--bad--comment--></String>")]
    public void Malformed_or_unsupported_xml_is_rejected(string xml)
    {
        bool fourthEditionVersion = string.Equals(xml, "<?xml version='1.1'?><String/>", StringComparison.Ordinal);
        var failure = Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>(xml,
            fourthEditionVersion ? new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth } : null));
        if (fourthEditionVersion)
            AssertParserFailure(failure, ParserErrorCode.MalformedDocument, "XML 1.0 Fourth Edition requires version=1.0.");
    }

    [Fact]
    public void Default_reader_processes_1_1_VersionNum_under_XML10_Fifth_Edition_rules()
    {
        // XML 1.0 Fifth Edition §2.8 [26] permits 1.x with XML 1.0 content; this is not XML 1.1 support.
        Assert.Equal(Xml10Edition.Fifth, XmlSerializerOptions.Default.XmlEdition);
        Assert.Equal("", Serializer.Deserialize<string>("<?xml version='1.1'?><String/>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>("<?xml version='1.1'?><String>&#x1;</String>"));
    }

    [Fact]
    public void Null_and_empty_are_distinct()
    {
        Assert.Null(Serializer.Deserialize<string>(Serializer.Serialize<string?>(null)));
        Assert.Equal("", Serializer.Deserialize<string>(Serializer.Serialize("")));
        Assert.Null(Serializer.Deserialize<int?>(Serializer.Serialize<int?>(null)));
        Assert.Equal(5, Serializer.Deserialize<int?>(Serializer.Serialize<int?>(5)));
        Assert.Empty(Serializer.Deserialize<int[]>(Serializer.Serialize(Array.Empty<int>()))!);
        Assert.Null(Serializer.Deserialize<int[]>(Serializer.Serialize<int[]?>(null)));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<int>($"<Int32 xmlns:xsi='{Xsi}' xsi:nil='true'/>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>($"<String xmlns:xsi='{Xsi}' xsi:nil='true'>not empty</String>"));
    }

    [Fact]
    public void Strict_nil_checks_unknown_attributes_for_all_shapes()
    {
        foreach (var type in new[] { typeof(string), typeof(Child), typeof(List<int>) })
        {
            string root = type == typeof(string) ? "String" : type == typeof(Child) ? "Child" : "List";
            string xml = $"<{root} xmlns:xsi='{Xsi}' xmlns:e='urn:extra' xsi:nil='true' e:extra='x'/>";
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize(xml, type, Strict()));
            Assert.Null(Serializer.Deserialize(xml, type));
        }
        Assert.Throws<ArgumentException>(() => new XmlPropertyInfo("nil", typeof(bool), _ => false, null, XmlMemberKind.Attribute, Xsi));
        Assert.Throws<ArgumentException>(() => Serializer.Serialize(new Reserved()));
    }

    [Fact]
    public void Nullable_text_empty_string_and_null_reference_text_have_explicit_semantics()
    {
        foreach (var options in new[] { new XmlSerializerOptions(), Generated() })
        {
            foreach (int? value in new int?[] { null, 4 })
                Assert.Equal(value, Serializer.Deserialize<NullableTextRecord>(Serializer.Serialize(new NullableTextRecord { Value = value }, options), options)!.Value);
            Assert.Equal("", Serializer.Deserialize<TextRecord>("<TextRecord/>", options)!.Value);
            Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(new TextRecord { Value = null }, options));
        }
    }

    [Fact]
    public void Required_unknown_and_duplicate_members_fail_for_the_right_reason()
    {
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<RequiredRecord>("<RequiredRecord/>"));
        Assert.Null(Serializer.Deserialize<RequiredRecord>($"<RequiredRecord><Value xmlns:xsi='{Xsi}' xsi:nil='true'/></RequiredRecord>")!.Value);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<UnknownHolder>("<UnknownHolder><Value>1</Value><Value>2</Value></UnknownHolder>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<UnknownHolder>("<UnknownHolder><unknown/></UnknownHolder>", Strict()));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<UnknownHolder>("<UnknownHolder extra='x'/>", Strict()));
        Assert.Equal(4, Serializer.Deserialize<UnknownHolder>("<UnknownHolder><unknown/><Value>4</Value></UnknownHolder>")!.Value);
        var xml = Serializer.Serialize(new RequiredRecord(), new XmlSerializerOptions { IgnoreNullValues = true });
        Assert.Contains("nil", xml);
        Assert.DoesNotContain("Optional", Serializer.Serialize(new Record(), new XmlSerializerOptions { IgnoreNullValues = true }));
    }

    [Fact]
    public void Collections_and_dictionary_structure_are_validated()
    {
        IList<int> items = new List<int> { 1, 2 };
        Assert.Equal(items, Serializer.Deserialize<IList<int>>(Serializer.Serialize(items)));
        IEnumerable<Child> objects = new List<Child> { new() { Name = "a" } };
        Assert.Equal("a", Assert.Single(Serializer.Deserialize<IEnumerable<Child>>(Serializer.Serialize(objects))!).Name);
        Assert.Equal(new[] { 1, 2 }, Serializer.Deserialize<List<List<int>>>(Serializer.Serialize(new List<List<int>> { new() { 1, 2 } }))![0]);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>("<Dictionary><Entry key='a'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry></Dictionary>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>("<Dictionary><Entry><Value>1</Value></Entry></Dictionary>"));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new Dictionary<int, string>()));
    }

    [Fact]
    public void Depth_limit_covers_known_unknown_collection_and_converter_nodes()
    {
        Assert.Equal(1, Serializer.Deserialize<int>("<Int32>1</Int32>", new XmlSerializerOptions { MaxDepth = 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<UnknownHolder>("<UnknownHolder><skip><deep/></skip></UnknownHolder>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Child>("<Child><Next><Name>x</Name></Next></Child>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<int[]>("<Array><Item>1</Item></Array>", new XmlSerializerOptions { MaxDepth = 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(new Child(), new XmlSerializerOptions { MaxDepth = 1 }));
        var converterOptions = new XmlSerializerOptions { MaxDepth = 2 };
        converterOptions.Converters.Add(new ReadingConverter());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<int>("<Int32><a><b/></a></Int32>", converterOptions));
    }

    [Fact]
    public void Dtd_policy_limits_and_external_resolution_are_enforced()
    {
        const string internalEntity = "<!DOCTYPE String [<!ENTITY e 'safe'>]><String>&e;</String>";
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>(internalEntity));
        Assert.Equal("safe", Serializer.Deserialize<string>(internalEntity, new XmlSerializerOptions { AllowDtd = true }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>(internalEntity, new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>("<String>abcdefgh</String>", new XmlSerializerOptions { MaxCharactersInDocument = 12 }));
        foreach (string uri in new[] { "file:///must-not-be-read", "https://example.invalid/must-not-be-requested" })
        {
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>($"<!DOCTYPE String SYSTEM '{uri}'><String/>", new XmlSerializerOptions { AllowDtd = true }));
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>($"<!DOCTYPE String [<!ENTITY e SYSTEM '{uri}'>]><String>&e;</String>", new XmlSerializerOptions { AllowDtd = true }));
        }
    }

    [Fact]
    public void Encoding_declarations_boms_and_stream_ownership()
    {
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            string declaration = encoding.CodePage == 65001 ? "utf-8" : "utf-16";
            var bytes = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declaration}'?><String>é😀</String>")).ToArray();
            using var stream = new MemoryStream(bytes);
            Assert.Equal("é😀", Serializer.Deserialize<string>(stream));
            Assert.True(stream.CanRead);
        }
        using var output = new MemoryStream();
        Serializer.Serialize(output, "é");
        Assert.True(output.CanWrite);
        Assert.Equal((byte)'<', output.ToArray()[0]);
        Assert.Equal("é", Serializer.Deserialize<string>(output.ToArray().AsSpan()));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>(new byte[] { 60, 83, 116, 114, 105, 110, 103, 62, 255 }.AsSpan()));
    }

    [Fact]
    public void Scalar_values_use_xml_lexical_forms_and_invariant_culture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            object[] values = [true, (byte)255, (sbyte)-128, (short)-123, (ushort)123, -123, (uint)123, long.MinValue, ulong.MaxValue,
                1.5m, 1.5f, double.PositiveInfinity, double.NaN, 'é', Guid.NewGuid(),
                new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc), new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.FromHours(3)),
                TimeSpan.FromHours(2), new DateOnly(2025, 1, 2), new TimeOnly(3, 4, 5), DayOfWeek.Monday];
            foreach (var value in values)
                Assert.Equal(value, Serializer.Deserialize(Serializer.Serialize(value, value.GetType()), value.GetType()));
            Assert.Contains("1.5", Serializer.Serialize(1.5m));
            Assert.Contains("INF", Serializer.Serialize(double.PositiveInfinity));
            Assert.Equal("relative/path", Serializer.Deserialize<Uri>(Serializer.Serialize(new Uri("relative/path", UriKind.Relative)))!.OriginalString);
        }
        finally { CultureInfo.CurrentCulture = original; }
        Assert.Throws<FormatException>(() => Serializer.Deserialize<bool>("<Boolean>TRUE</Boolean>"));
        Assert.Throws<ArgumentException>(() => Serializer.Serialize("\u0001"));
    }

    [Fact]
    public void Options_are_frozen_and_cached_contracts_support_parallel_operations()
    {
        var resolver = new CountingResolver();
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var list = options.Converters;
        Parallel.For(0, 64, i =>
        {
            var xml = Serializer.Serialize(new Child { Name = i.ToString(CultureInfo.InvariantCulture) }, options);
            Assert.Equal(i.ToString(CultureInfo.InvariantCulture), Serializer.Deserialize<Child>(xml, options)!.Name);
        });
        Assert.Equal(1, resolver.Count);
        Assert.True(options.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => options.MaxDepth = 2);
        Assert.Throws<InvalidOperationException>(() => list.Add(new IntConverter()));
        Assert.Throws<InvalidOperationException>(() => list.Clear());
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlSerializerOptions { MaxDepth = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlSerializerOptions { MaxCharactersInDocument = 0 });
        Parallel.For(0, 32, i => Assert.Equal(i, Serializer.Deserialize<Record>(Serializer.Serialize(new Record { Count = i }, Generated()), Generated())!.Count));
    }

    [Fact]
    public void Converter_consumption_is_sandboxed_and_siblings_survive()
    {
        var options = new XmlSerializerOptions();
        options.Converters.Add(new IntConverter());
        var result = Serializer.Deserialize<ConvertedPair>("<ConvertedPair><Value>4</Value><Other>yes</Other></ConvertedPair>", options)!;
        Assert.Equal(4, result.Value); Assert.Equal("yes", result.Other);
        Assert.Equal(4, Serializer.Deserialize<int>(Serializer.Serialize(4, options), options));
        var invalid = new XmlSerializerOptions();
        invalid.Converters.Add(new UnderreadingConverter());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<int>("<Int32><x/></Int32>", invalid));
    }

    [Fact]
    public void Cycles_fail_but_shared_noncyclic_objects_are_allowed()
    {
        var node = new Child();
        node.Next = node;
        Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(node));
        var shared = new Child { Name = "shared" };
        var pair = Serializer.Deserialize<Pair>(Serializer.Serialize(new Pair { Left = shared, Right = shared }))!;
        Assert.Equal("shared", pair.Left!.Name); Assert.Equal("shared", pair.Right!.Name);
    }

    [Fact]
    public void Unsupported_contracts_fail_without_implicit_reflection_or_type_truncation()
    {
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new RequiredCSharp { Name = "x" }));
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize<Hidden>("<Hidden/>"));
        Assert.Equal(5, Serializer.Deserialize<InitOnly>(Serializer.Serialize(new InitOnly { Value = 5 }))!.Value);
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new PrivateInitOnly()));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new MixedContent()));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new UnknownHolder(), Generated()));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize<InheritedBase>(new InheritedRecord()));
    }

    public class NamespacedDictionary { [XmlElement("values", Namespace = "urn:dict")] public Dictionary<string, int> Values { get; set; } = new(StringComparer.Ordinal); }
    [XmlRoot("r", Namespace = "urn:r")]
    public class NamespaceModel
    {
        [XmlAttribute("id", Namespace = "urn:a")] public int Id { get; set; }
        [XmlAttribute("lang", Namespace = "http://www.w3.org/XML/1998/namespace")] public string Language { get; set; } = "";
        [XmlElement("value", Namespace = "urn:r")] public string Value { get; set; } = "";
    }
    public class Reserved { [XmlAttribute("nil", Namespace = Xsi)] public bool Nil { get; set; } }
    public class UnknownHolder { public int Value { get; set; } }
    public class Pair { public Child? Left { get; set; } public Child? Right { get; set; } }
    public class ConvertedPair { public int Value { get; set; } public string? Other { get; set; } }
    public class InitOnly { public int Value { get; init; } }
    public class PrivateInitOnly { public int Value { get; private init; } }
    public class RequiredCSharp { public required string Name { get; set; } }
    public class MixedContent { [XmlText] public string Value { get; set; } = ""; public int Child { get; set; } }
    private sealed class Hidden { }

    private sealed class CountingResolver : IXmlTypeInfoResolver
    {
        public int Count;
        public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Count); return ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type); }
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt();
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class UnderreadingConverter : XmlConverter<int>
    {
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { reader.Read(); return 0; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { }
    }
    private sealed class ReadingConverter : XmlConverter<int>
    {
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { while (reader.Read()) { } return 0; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { }
    }
}
