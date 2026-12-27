using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class RuntimeTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static XmlSerializerOptions Strict() => new() { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
    private static XmlSerializerOptions Generated() => new() { TypeInfoResolver = new TestContext() };

    [Test]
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
        Serializer.Serialize(value, Generated()).ShouldBe(reflection);
        reflection.ShouldNotContain("hidden",Shouldly.Case.Sensitive);
        foreach (var options in new[] { new XmlSerializerOptions(), Generated() })
        {
            var result = Serializer.Deserialize<Record>(reflection, options)!;
            result.Id.ShouldBe(7); result.Label.ShouldBe("<x>&Ω"); result.Count.ShouldBe(42);
            result.Numbers.ShouldBe([1, 2]); result.Children.ShouldHaveSingleItem().Name.ShouldBe("c");
            result.Map["a<>&"].Name.ShouldBe("v"); result.Strings["nil"].ShouldBeNull(); result.Strings["empty"].ShouldBe("");
            result.@event.ShouldBe("keyword"); result.Optional.ShouldBe(3); result.Bytes.ShouldBe(new byte[] { 0, 255 });
            Serializer.Serialize(result, options).ShouldBe(reflection);
        }
    }

    [Test]
    public void Dictionary_entries_reset_default_namespace_in_strict_and_skip_modes()
    {
        var value = new NamespacedDictionary { Values = new(StringComparer.Ordinal) { ["key"] = 12 } };
        var xml = Serializer.Serialize(value);
        var doc = XDocument.Parse(xml);
        doc.Descendants("Entry").Single().Name.Namespace.ShouldBe(XNamespace.None);
        foreach (var options in new[] { Strict(), new XmlSerializerOptions() })
            Serializer.Deserialize<NamespacedDictionary>(xml, options)!.Values["key"].ShouldBe(12);
    }

    [Test]
    public void Namespace_binding_matches_expanded_name_and_xml_attributes()
    {
        var result = Serializer.Deserialize<NamespaceModel>("<p:r xmlns:p='urn:r' xmlns:a='urn:a' a:id='4' xml:lang='en'><p:value>ok</p:value></p:r>", Strict())!;
        result.Id.ShouldBe(4); result.Value.ShouldBe("ok"); result.Language.ShouldBe("en");
        var xml = Serializer.Serialize(result);
        Serializer.Deserialize<NamespaceModel>(xml, Strict())!.Language.ShouldBe("en");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<NamespaceModel>("<r xmlns='urn:r' id='4'/>", Strict()));
    }

    [Test]
    public void Inherited_ignore_mapping_and_required_flags_match_generated()
    {
        var value = new InheritedRecord { Value = 2, Secret = "do-not-disclose" };
        var xml = Serializer.Serialize(value);
        xml.ShouldNotContain("Secret",Shouldly.Case.Sensitive); xml.ShouldNotContain("do-not-disclose",Shouldly.Case.Sensitive);
        xml.ShouldContain("renamed",Shouldly.Case.Sensitive);
        Serializer.Serialize(value, Generated()).ShouldBe(xml);
        foreach (var options in new[] { new XmlSerializerOptions(), Generated() })
        {
            Serializer.Deserialize<InheritedRecord>(xml, options)!.Value.ShouldBe(2);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<InheritedRecord>("<InheritedRecord/>", options));
        }
    }
    [TestCase("<String/>","")]
    [TestCase("<String></String>","")]
    [TestCase("<String>&lt;&amp;&gt;&quot;&apos;</String>","<&>\"'")]
    [TestCase("<String><![CDATA[<x>]]>tail</String>","<x>tail")]
    [TestCase("<?xml version='1.0'?><!--before--><String>a<!--c--><?pi x?>b</String>","ab")]
    [TestCase("<String>a\r\nb\rc</String>","a\nb\nc")]
    [TestCase("<String>&#x1F600;</String>","😀")]
    public void Xml_text_and_lexical_rules(string xml, string expected) => Serializer.Deserialize<string>(xml).ShouldBe(expected);
    [TestCase("")]
    [TestCase("<String>")]
    [TestCase("<String></string>")]
    [TestCase("<String/><String/>")]
    [TestCase("<String>&unknown;</String>")]
    [TestCase("<String>&#0;</String>")]
    [TestCase("<String>&#xD800;</String>")]
    [TestCase("<String>\u0001</String>")]
    [TestCase("<String>bad]]>text</String>")]
    [TestCase("<String x='1' x='2'/>")]
    [TestCase("<String p:x='1'/>")]
    [TestCase("<String xmlns:p='u' xmlns:q='u' p:x='1' q:x='2'/>")]
    [TestCase("<String xmlns:xml='wrong'/>")]
    [TestCase("<String xmlns:xmlns='u'/>")]
    [TestCase("<?xml version='1.1'?><String/>")]
    [TestCase("<String><!--bad--comment--></String>")]
    public void Malformed_or_unsupported_xml_is_rejected(string xml)
    {
        bool fourthEditionVersion = string.Equals(xml, "<?xml version='1.1'?><String/>", StringComparison.Ordinal);
        var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>(xml,
            fourthEditionVersion ? new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth } : null));
        if (fourthEditionVersion)
            AssertParserFailure(failure, ParserErrorCode.MalformedDocument, "XML 1.0 Fourth Edition requires version=1.0.");
    }

    [Test]
    public void Default_reader_processes_1_1_VersionNum_under_XML10_Fifth_Edition_rules()
    {
        // XML 1.0 Fifth Edition §2.8 [26] permits 1.x with XML 1.0 content; this is not XML 1.1 support.
        XmlSerializerOptions.Default.XmlEdition.ShouldBe(Xml10Edition.Fifth);
        Serializer.Deserialize<string>("<?xml version='1.1'?><String/>").ShouldBe("");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>("<?xml version='1.1'?><String>&#x1;</String>"));
    }

    [Test]
    public void Null_and_empty_are_distinct()
    {
        Serializer.Deserialize<string>(Serializer.Serialize<string?>(null)).ShouldBeNull();
        Serializer.Deserialize<string>(Serializer.Serialize("")).ShouldBe("");
        Serializer.Deserialize<int?>(Serializer.Serialize<int?>(null)).ShouldBeNull();
        Serializer.Deserialize<int?>(Serializer.Serialize<int?>(5)).ShouldBe(5);
        (Serializer.Deserialize<int[]>(Serializer.Serialize(Array.Empty<int>()))!).ShouldBeEmpty();
        Serializer.Deserialize<int[]>(Serializer.Serialize<int[]?>(null)).ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<int>($"<Int32 xmlns:xsi='{Xsi}' xsi:nil='true'/>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>($"<String xmlns:xsi='{Xsi}' xsi:nil='true'>not empty</String>"));
    }

    [Test]
    public void Strict_nil_checks_unknown_attributes_for_all_shapes()
    {
        foreach (var type in new[] { typeof(string), typeof(Child), typeof(List<int>) })
        {
            string root = type == typeof(string) ? "String" : type == typeof(Child) ? "Child" : "List";
            string xml = $"<{root} xmlns:xsi='{Xsi}' xmlns:e='urn:extra' xsi:nil='true' e:extra='x'/>";
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(xml, type, Strict()));
            Serializer.Deserialize(xml, type).ShouldBeNull();
        }
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlPropertyInfo("nil", typeof(bool), _ => false, null, XmlMemberKind.Attribute, Xsi));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Serializer.Serialize(new Reserved()));
    }

    [Test]
    public void Nullable_text_empty_string_and_null_reference_text_have_explicit_semantics()
    {
        foreach (var options in new[] { new XmlSerializerOptions(), Generated() })
        {
            foreach (int? value in new int?[] { null, 4 })
                Serializer.Deserialize<NullableTextRecord>(Serializer.Serialize(new NullableTextRecord { Value = value }, options), options)!.Value.ShouldBe(value);
            Serializer.Deserialize<TextRecord>("<TextRecord/>", options)!.Value.ShouldBe("");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new TextRecord { Value = null }, options));
        }
    }

    [Test]
    public void Required_unknown_and_duplicate_members_fail_for_the_right_reason()
    {
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<RequiredRecord>("<RequiredRecord/>"));
        Serializer.Deserialize<RequiredRecord>($"<RequiredRecord><Value xmlns:xsi='{Xsi}' xsi:nil='true'/></RequiredRecord>")!.Value.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<UnknownHolder>("<UnknownHolder><Value>1</Value><Value>2</Value></UnknownHolder>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<UnknownHolder>("<UnknownHolder><unknown/></UnknownHolder>", Strict()));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<UnknownHolder>("<UnknownHolder extra='x'/>", Strict()));
        Serializer.Deserialize<UnknownHolder>("<UnknownHolder><unknown/><Value>4</Value></UnknownHolder>")!.Value.ShouldBe(4);
        var xml = Serializer.Serialize(new RequiredRecord(), new XmlSerializerOptions { IgnoreNullValues = true });
        xml.ShouldContain("nil",Shouldly.Case.Sensitive);
        Serializer.Serialize(new Record(), new XmlSerializerOptions { IgnoreNullValues = true }).ShouldNotContain("Optional",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Collections_and_dictionary_structure_are_validated()
    {
        IList<int> items = new List<int> { 1, 2 };
        Serializer.Deserialize<IList<int>>(Serializer.Serialize(items)).ShouldBe(items);
        IEnumerable<Child> objects = new List<Child> { new() { Name = "a" } };
        (Serializer.Deserialize<IEnumerable<Child>>(Serializer.Serialize(objects))!).ShouldHaveSingleItem().Name.ShouldBe("a");
        Serializer.Deserialize<List<List<int>>>(Serializer.Serialize(new List<List<int>> { new() { 1, 2 } }))![0].ShouldBe(new[] { 1, 2 });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>("<Dictionary><Entry key='a'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry></Dictionary>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>("<Dictionary><Entry><Value>1</Value></Entry></Dictionary>"));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new Dictionary<int, string>()));
    }

    [Test]
    public void Depth_limit_covers_known_unknown_collection_and_converter_nodes()
    {
        Serializer.Deserialize<int>("<Int32>1</Int32>", new XmlSerializerOptions { MaxDepth = 1 }).ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<UnknownHolder>("<UnknownHolder><skip><deep/></skip></UnknownHolder>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Child>("<Child><Next><Name>x</Name></Next></Child>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<int[]>("<Array><Item>1</Item></Array>", new XmlSerializerOptions { MaxDepth = 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Child(), new XmlSerializerOptions { MaxDepth = 1 }));
        var converterOptions = new XmlSerializerOptions { MaxDepth = 2 };
        converterOptions.Converters.Add(new ReadingConverter());
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<int>("<Int32><a><b/></a></Int32>", converterOptions));
    }

    [Test]
    public void Dtd_policy_limits_and_external_resolution_are_enforced()
    {
        const string internalEntity = "<!DOCTYPE String [<!ENTITY e 'safe'>]><String>&e;</String>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>(internalEntity));
        Serializer.Deserialize<string>(internalEntity, new XmlSerializerOptions { AllowDtd = true }).ShouldBe("safe");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>(internalEntity, new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>("<String>abcdefgh</String>", new XmlSerializerOptions { MaxCharactersInDocument = 12 }));
        foreach (string uri in new[] { "file:///must-not-be-read", "https://example.invalid/must-not-be-requested" })
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>($"<!DOCTYPE String SYSTEM '{uri}'><String/>", new XmlSerializerOptions { AllowDtd = true }));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>($"<!DOCTYPE String [<!ENTITY e SYSTEM '{uri}'>]><String>&e;</String>", new XmlSerializerOptions { AllowDtd = true }));
        }
    }

    [Test]
    public void Encoding_declarations_boms_and_stream_ownership()
    {
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            string declaration = encoding.CodePage == 65001 ? "utf-8" : "utf-16";
            var bytes = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declaration}'?><String>é😀</String>")).ToArray();
            using var stream = new MemoryStream(bytes);
            Serializer.Deserialize<string>(stream).ShouldBe("é😀");
            stream.CanRead.ShouldBeTrue();
        }
        using var output = new MemoryStream();
        Serializer.Serialize(output, "é");
        output.CanWrite.ShouldBeTrue();
        output.ToArray()[0].ShouldBe((byte)'<');
        Serializer.Deserialize<string>(output.ToArray().AsSpan()).ShouldBe("é");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>(new byte[] { 60, 83, 116, 114, 105, 110, 103, 62, 255 }.AsSpan()));
    }

    [Test]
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
                Serializer.Deserialize(Serializer.Serialize(value, value.GetType()), value.GetType()).ShouldBe(value);
            Serializer.Serialize(1.5m).ShouldContain("1.5",Shouldly.Case.Sensitive);
            Serializer.Serialize(double.PositiveInfinity).ShouldContain("INF",Shouldly.Case.Sensitive);
            Serializer.Deserialize<Uri>(Serializer.Serialize(new Uri("relative/path", UriKind.Relative)))!.OriginalString.ShouldBe("relative/path");
        }
        finally { CultureInfo.CurrentCulture = original; }
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<bool>("<Boolean>TRUE</Boolean>"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Serializer.Serialize("\u0001"));
    }

    [Test]
    public void Options_are_frozen_and_cached_contracts_support_parallel_operations()
    {
        var resolver = new CountingResolver();
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var list = options.Converters;
        Parallel.For(0, 64, i =>
        {
            var xml = Serializer.Serialize(new Child { Name = i.ToString(CultureInfo.InvariantCulture) }, options);
            Serializer.Deserialize<Child>(xml, options)!.Name.ShouldBe(i.ToString(CultureInfo.InvariantCulture));
        });
        resolver.Count.ShouldBe(1);
        options.IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.MaxDepth = 2);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => list.Add(new IntConverter()));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => list.Clear());
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlSerializerOptions { MaxDepth = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlSerializerOptions { MaxCharactersInDocument = 0 });
        Parallel.For(0, 32, i => Serializer.Deserialize<Record>(Serializer.Serialize(new Record { Count = i }, Generated()), Generated())!.Count.ShouldBe(i));
    }

    [Test]
    public void Converter_consumption_is_sandboxed_and_siblings_survive()
    {
        var options = new XmlSerializerOptions();
        options.Converters.Add(new IntConverter());
        var result = Serializer.Deserialize<ConvertedPair>("<ConvertedPair><Value>4</Value><Other>yes</Other></ConvertedPair>", options)!;
        result.Value.ShouldBe(4); result.Other.ShouldBe("yes");
        Serializer.Deserialize<int>(Serializer.Serialize(4, options), options).ShouldBe(4);
        var invalid = new XmlSerializerOptions();
        invalid.Converters.Add(new UnderreadingConverter());
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<int>("<Int32><x/></Int32>", invalid));
    }

    [Test]
    public void Cycles_fail_but_shared_noncyclic_objects_are_allowed()
    {
        var node = new Child();
        node.Next = node;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(node));
        var shared = new Child { Name = "shared" };
        var pair = Serializer.Deserialize<Pair>(Serializer.Serialize(new Pair { Left = shared, Right = shared }))!;
        pair.Left!.Name.ShouldBe("shared"); pair.Right!.Name.ShouldBe("shared");
    }

    [Test]
    public void Unsupported_contracts_fail_without_implicit_reflection_or_type_truncation()
    {
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new RequiredCSharp { Name = "x" }));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize<Hidden>("<Hidden/>"));
        Serializer.Deserialize<InitOnly>(Serializer.Serialize(new InitOnly { Value = 5 }))!.Value.ShouldBe(5);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new PrivateInitOnly()));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new MixedContent()));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new UnknownHolder(), Generated()));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize<InheritedBase>(new InheritedRecord()));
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
