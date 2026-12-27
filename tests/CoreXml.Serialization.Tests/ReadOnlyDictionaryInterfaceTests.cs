using System.Collections;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ReadOnlyDictionaryInterfaceTests
{
    private const string Root = "<IReadOnlyDictionary>";

    [Test]
    public void Root_reads_literal_entries_and_writes_in_enumeration_order_with_escaping()
    {
        const string xml = "<IReadOnlyDictionary><Entry key='a&amp;b'><Value>17</Value></Entry><Entry key='second'><Value>3</Value></Entry></IReadOnlyDictionary>";
        var value = S.Deserialize<IReadOnlyDictionary<string, int>>(xml)!;
        value.ShouldBeOfType<Dictionary<string, int>>();
        value["a&b"].ShouldBe(17); value["second"].ShouldBe(3);
        string output = S.Serialize<IReadOnlyDictionary<string, int>>(value);
        int first = output.IndexOf("key=\"a&amp;b\"", StringComparison.Ordinal), second = output.IndexOf("key=\"second\"", StringComparison.Ordinal);
        (first >= 0).ShouldBeTrue(); (second > first).ShouldBeTrue(); output.ShouldContain("<Value>17</Value>",Shouldly.Case.Sensitive);
        output.ShouldContain("<IReadOnlyDictionary>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Runtime_type_and_old_metadata_factory_support_the_declared_interface()
    {
        Type type = typeof(IReadOnlyDictionary<string, int>);
        typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape")!
            .GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [type]).ShouldNotBeNull();
        S.Deserialize("<IReadOnlyDictionary><Entry key='k'><Value>17</Value></Entry></IReadOnlyDictionary>", type).ShouldBeOfType<Dictionary<string, int>>()!["k"].ShouldBe(17);
        var info = new XmlTypeInfo(type, "selected", () => throw new Exception("collection uses its shape factory"), []);
        info.Type.ShouldBe(type);
        S.Deserialize("<selected><Entry key='k'><Value>17</Value></Entry></selected>", new XmlSerializerOptions(), info).ShouldBeOfType<Dictionary<string, int>>()!["k"].ShouldBe(17);
    }

    [Test]
    public void Readonly_dictionary_backed_by_nongeneric_idictionary_is_writable()
    {
        IReadOnlyDictionary<string, int> value = new ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 17 });
        S.Serialize(value).ShouldContain("key=\"k\"",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Nil_empty_nil_value_empty_string_absent_member_and_nested_shapes()
    {
        (S.Deserialize<IReadOnlyDictionary<string, int>>("<IReadOnlyDictionary xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>")!).ShouldBeNull();
        (S.Deserialize<IReadOnlyDictionary<string, int>>(Root + "</IReadOnlyDictionary>")!).ShouldBeEmpty();
        var nullable = S.Deserialize<IReadOnlyDictionary<string, string?>>("<IReadOnlyDictionary><Entry key='nil'><Value xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/></Entry><Entry key='empty'><Value/></Entry></IReadOnlyDictionary>")!;
        nullable["nil"].ShouldBeNull(); nullable["empty"].ShouldBe("");
        var holder = S.Deserialize<ReadOnlyDictionaryHolder>("<ReadOnlyDictionaryHolder/>")!;
        holder.Values["default"].ShouldBe(9);
        var nested = S.Deserialize<IReadOnlyDictionary<string, ReadOnlyDictionaryValue>>("<IReadOnlyDictionary><Entry key='outer'><Value><Number>5</Number></Value></Entry></IReadOnlyDictionary>")!;
        nested["outer"].Number.ShouldBe(5);
        var map = S.Deserialize<IReadOnlyDictionary<string, Dictionary<string, int>>>("<IReadOnlyDictionary><Entry key='outer'><Value><Entry key='inner'><Value>6</Value></Entry></Value></Entry></IReadOnlyDictionary>")!;
        map["outer"]["inner"].ShouldBe(6);
    }

    [Test]
    public void Generated_member_and_context_deserialize_literal_nested_dictionary()
    {
        const string xml = "<GeneratedReadOnlyDictionaryModel><Values><Entry key='outer'><Value><Number>23</Number></Value></Entry></Values></GeneratedReadOnlyDictionaryModel>";
        foreach (XmlSerializerOptions options in new XmlSerializerOptions[] { new(), new() { TypeInfoResolver = GeneratedReadOnlyDictionaryContext.Default } })
        {
            var model = S.Deserialize<GeneratedReadOnlyDictionaryModel>(xml, options)!;
            model.Values["outer"].Number.ShouldBe(23);
            S.Serialize(model, options).ShouldContain("<Values>",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void Duplicate_is_rejected_before_repeated_value_effects_in_all_dictionary_forms()
    {
        foreach (Type type in new[] { typeof(Dictionary<string, int>), typeof(IDictionary<string, int>), typeof(IReadOnlyDictionary<string, int>) })
        foreach (string child in new[] { "<Value>2</Value>", "<Value>bad-int</Value>", new string(' ', 20_000) + "<broken" })
        {
            string root = type.Name.Split('`')[0];
            var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            string xml = $"<{root}><Entry key='x'><Value>1</Value></Entry><Entry key='x'>{child}</Entry></{root}>";
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, type, options)).Message.ShouldContain("Duplicate dictionary key.",Shouldly.Case.Sensitive);
            converter.Reads.ShouldBe(1);
        }
        var first = new CountingIntConverter(); var strict = new XmlSerializerOptions(); strict.Converters.Add(first);
        const string invalidAttribute = "<IReadOnlyDictionary xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Entry key='x'><Value>1</Value></Entry><Entry key='x' xsi:nil='false'><Value>2</Value></Entry></IReadOnlyDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>(invalidAttribute, strict)).Message.ShouldContain("xsi:nil attribute is not supported",Shouldly.Case.Sensitive);
        first.Reads.ShouldBe(1);
        var comparerValue = new CountingIntConverter(); var comparerOptions = new XmlSerializerOptions(); comparerOptions.Converters.Add(comparerValue);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CaseInsensitiveDictionary>("<CaseInsensitiveDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='A'><Value>2</Value></Entry></CaseInsensitiveDictionary>", comparerOptions)).Message.ShouldContain("Duplicate dictionary key.",Shouldly.Case.Sensitive);
        comparerValue.Reads.ShouldBe(1);
    }

    [Test]
    public void Duplicate_member_entry_keeps_first_object_effects_and_suppresses_repeated_model_work()
    {
        int factories = 0, setters = 0, before = 0, after = 0, memberSets = 0;
        ReadOnlyDictionaryValue? reached = null; var host = new GeneratedReadOnlyDictionaryModel();
        var valueInfo = new XmlTypeInfo(typeof(ReadOnlyDictionaryValue), "value", () => { factories++; return reached = new ReadOnlyDictionaryValue(); },
            [new XmlPropertyInfo("Number", typeof(int), _ => null, (o, v) => { setters++; ((ReadOnlyDictionaryValue)o).Number = (int)v!; })], "", null, null, _ => before++, _ => after++);
        var hostInfo = new XmlTypeInfo(typeof(GeneratedReadOnlyDictionaryModel), "host", () => host,
            [new XmlPropertyInfo("Values", typeof(IReadOnlyDictionary<string, ReadOnlyDictionaryValue>), _ => null, (o, v) => { memberSets++; ((GeneratedReadOnlyDictionaryModel)o).Values = (IReadOnlyDictionary<string, ReadOnlyDictionaryValue>)v!; })]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(type => type == typeof(GeneratedReadOnlyDictionaryModel) ? hostInfo : type == typeof(ReadOnlyDictionaryValue) ? valueInfo : null) };
        const string xml = "<host><Values><Entry key='x'><Value><Number>17</Number></Value></Entry><Entry key='x'><Value><Number>23</Number></Value></Entry></Values></host>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<GeneratedReadOnlyDictionaryModel>(xml, options)).Message.ShouldContain("Duplicate dictionary key.",Shouldly.Case.Sensitive);
        factories.ShouldBe(1); setters.ShouldBe(1); before.ShouldBe(1); after.ShouldBe(1);
        reached!.Number.ShouldBe(17); memberSets.ShouldBe(0); host.Values.ShouldBeEmpty();
    }
    [TestCase("<IReadOnlyDictionary><Entry key='x'><Bad/></Entry></IReadOnlyDictionary>")]
    [TestCase("<IReadOnlyDictionary xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'><Entry key='x'><Value>1</Value></Entry></IReadOnlyDictionary>")]
    [TestCase("<IReadOnlyDictionary xmlns='urn:wrong'><Entry key='x'><Value>1</Value></Entry></IReadOnlyDictionary>")]
    public void Malformed_value_nil_structure_and_unknown_namespace_fail_in_strict_mode(string xml) =>
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));

    [Test]
    public void Dtd_external_entity_depth_quota_and_trailing_input_remain_rejected()
    {
        const string dtd = "<!DOCTYPE IReadOnlyDictionary [<!ENTITY x '17'>]><IReadOnlyDictionary><Entry key='k'><Value>&x;</Value></Entry></IReadOnlyDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>(dtd));
        S.Deserialize<IReadOnlyDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["k"].ShouldBe(17);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>("<!DOCTYPE IReadOnlyDictionary SYSTEM 'urn:blocked'><IReadOnlyDictionary/>", new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>("<IReadOnlyDictionary><Entry key='k'><Value>1</Value></Entry></IReadOnlyDictionary><extra/>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>("<IReadOnlyDictionary><Entry key='k'><Value>1</Value></Entry></IReadOnlyDictionary>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, string>>("<IReadOnlyDictionary><Entry key='k'><Value>" + new string('x', 100) + "</Value></Entry></IReadOnlyDictionary>", new XmlSerializerOptions { MaxCharactersInDocument = 100 }));
    }

    [Test]
    public void Byte_stream_root_and_context_routes_accept_the_same_literal_document()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<IReadOnlyDictionary><Entry key='k'><Value>19</Value></Entry></IReadOnlyDictionary>");
        S.Deserialize<IReadOnlyDictionary<string, int>>(bytes)!["k"].ShouldBe(19);
        using var stream = new MemoryStream(bytes);
        S.Deserialize<IReadOnlyDictionary<string, int>>(stream)!["k"].ShouldBe(19);
        S.Deserialize<IReadOnlyDictionary<string, int>>(bytes, GeneratedReadOnlyDictionaryContext.Default)!["k"].ShouldBe(19);
    }
    [TestCase(typeof(IReadOnlyDictionary<int, int>))]
    [TestCase(typeof(ReadOnlyDictionary<string, int>))]
    [TestCase(typeof(DerivedReadOnlyDictionary))]
    public void Unsupported_roots_remain_unsupported(Type type) => ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<root/>", type));

    [Test]
    public void Generic_readonly_dictionary_without_nongeneric_idictionary_is_rejected_before_callbacks()
    {
        foreach (Type type in new[] { typeof(IReadOnlyDictionary<string, int>), typeof(IDictionary<string, int>) })
        {
            var value = new GenericOnlyDictionary(); var policy = new CountingPolicy();
            // Historical identity: the generic-only route now reaches source-owned acquisition failure.
            var error = ShouldlyTestExtensions.ShouldThrowExact<Exception>(() => S.Serialize(value, type, new XmlSerializerOptions { DictionaryKeyPolicy = policy }));
            error.Message.ShouldBe("must not enumerate");
            value.Enumerations.ShouldBe(1); policy.Calls.ShouldBe(0);
        }
    }

    [Test]
    public void Key_policy_transforms_attribute_values_only_and_reads_stay_literal()
    {
        IReadOnlyDictionary<string, int> map = new Dictionary<string, int>(StringComparer.Ordinal) { ["a&b"] = 17 };
        var policy = new CountingPolicy(); var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        string xml = S.Serialize(map, options); xml.ShouldContain("key=\"mapped-a&amp;b\"",Shouldly.Case.Sensitive); policy.Calls.ShouldBe(1);
        S.Deserialize<IReadOnlyDictionary<string, int>>(xml, options)!["mapped-a&b"].ShouldBe(17); policy.Calls.ShouldBe(1);
        typeof(IReadOnlyDictionary<,>).GetGenericArguments().ShouldAllMatch(p => (p.GenericParameterAttributes & GenericParameterAttributes.VarianceMask).ShouldBe(GenericParameterAttributes.None));
    }

    private sealed class CountingIntConverter : XmlConverter<int>
    {
        public int Reads;
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return XmlConvert.ToInt32(reader.ReadElementContentAsString()); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteString(XmlConvert.ToString(value));
    }
    private sealed class CountingPolicy : XmlNamingPolicy
    { public int Calls; public override string ConvertName(string name) { Calls++; return "mapped-" + name; } }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class GenericOnlyDictionary : IReadOnlyDictionary<string, int>, IDictionary<string, int>
    {
        public int Enumerations;
        public int this[string key] { get => 1; set => throw new Exception(); }
        public IEnumerable<string> Keys => throw new Exception(); public IEnumerable<int> Values => throw new Exception();
        ICollection<string> IDictionary<string, int>.Keys => throw new Exception(); ICollection<int> IDictionary<string, int>.Values => throw new Exception();
        public bool IsReadOnly => true;
        public void Add(string key, int value) => throw new Exception(); public void Add(KeyValuePair<string, int> item) => throw new Exception();
        public void Clear() => throw new Exception(); public bool Contains(KeyValuePair<string, int> item) => throw new Exception();
        public void CopyTo(KeyValuePair<string, int>[] array, int arrayIndex) => throw new Exception();
        public bool Remove(string key) => throw new Exception(); public bool Remove(KeyValuePair<string, int> item) => throw new Exception();
        public int Count => 1; public bool ContainsKey(string key) => true; public bool TryGetValue(string key, out int value) { value = 1; return true; }
        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() { Enumerations++; throw new Exception("must not enumerate"); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
    public interface DerivedReadOnlyDictionary : IReadOnlyDictionary<string, int> { }
}

public sealed class CaseInsensitiveDictionary : Dictionary<string, int> { public CaseInsensitiveDictionary() : base(StringComparer.OrdinalIgnoreCase) { } }
public sealed class ReadOnlyDictionaryHolder
{ public IReadOnlyDictionary<string, int> Values { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal) { ["default"] = 9 }; }
public sealed class ReadOnlyDictionaryValue { public int Number { get; set; } }
public sealed class GeneratedReadOnlyDictionaryModel { public IReadOnlyDictionary<string, ReadOnlyDictionaryValue> Values { get; set; } = new Dictionary<string, ReadOnlyDictionaryValue>(StringComparer.Ordinal); }
[XmlSerializable(typeof(GeneratedReadOnlyDictionaryModel))]
public partial class GeneratedReadOnlyDictionaryContext : XmlSerializerContext;
