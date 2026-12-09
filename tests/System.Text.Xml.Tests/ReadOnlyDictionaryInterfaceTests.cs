using System.Collections;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ReadOnlyDictionaryInterfaceTests
{
    private const string Root = "<IReadOnlyDictionary>";

    [Fact]
    public void Root_reads_literal_entries_and_writes_in_enumeration_order_with_escaping()
    {
        const string xml = "<IReadOnlyDictionary><Entry key='a&amp;b'><Value>17</Value></Entry><Entry key='second'><Value>3</Value></Entry></IReadOnlyDictionary>";
        var value = S.Deserialize<IReadOnlyDictionary<string, int>>(xml)!;
        Assert.IsType<Dictionary<string, int>>(value);
        Assert.Equal(17, value["a&b"]); Assert.Equal(3, value["second"]);
        string output = S.Serialize<IReadOnlyDictionary<string, int>>(value);
        int first = output.IndexOf("key=\"a&amp;b\"", StringComparison.Ordinal), second = output.IndexOf("key=\"second\"", StringComparison.Ordinal);
        Assert.True(first >= 0); Assert.True(second > first); Assert.Contains("<Value>17</Value>", output);
        Assert.Contains("<IReadOnlyDictionary>", output);
    }

    [Fact]
    public void Runtime_type_and_old_metadata_factory_support_the_declared_interface()
    {
        Type type = typeof(IReadOnlyDictionary<string, int>);
        Assert.NotNull(typeof(XmlSerializer).Assembly.GetType("System.Text.Xml.CollectionShape")!
            .GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [type]));
        Assert.Equal(17, Assert.IsType<Dictionary<string, int>>(S.Deserialize("<IReadOnlyDictionary><Entry key='k'><Value>17</Value></Entry></IReadOnlyDictionary>", type))!["k"]);
        var info = new XmlTypeInfo(type, "selected", () => throw new Exception("collection uses its shape factory"), []);
        Assert.Equal(type, info.Type);
        Assert.Equal(17, Assert.IsType<Dictionary<string, int>>(S.Deserialize("<selected><Entry key='k'><Value>17</Value></Entry></selected>", new XmlSerializerOptions(), info))!["k"]);
    }

    [Fact]
    public void Readonly_dictionary_backed_by_nongeneric_idictionary_is_writable()
    {
        IReadOnlyDictionary<string, int> value = new ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 17 });
        Assert.Contains("key=\"k\"", S.Serialize(value));
    }

    [Fact]
    public void Nil_empty_nil_value_empty_string_absent_member_and_nested_shapes()
    {
        Assert.Null(S.Deserialize<IReadOnlyDictionary<string, int>>("<IReadOnlyDictionary xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>")!);
        Assert.Empty(S.Deserialize<IReadOnlyDictionary<string, int>>(Root + "</IReadOnlyDictionary>")!);
        var nullable = S.Deserialize<IReadOnlyDictionary<string, string?>>("<IReadOnlyDictionary><Entry key='nil'><Value xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/></Entry><Entry key='empty'><Value/></Entry></IReadOnlyDictionary>")!;
        Assert.Null(nullable["nil"]); Assert.Equal("", nullable["empty"]);
        var holder = S.Deserialize<ReadOnlyDictionaryHolder>("<ReadOnlyDictionaryHolder/>")!;
        Assert.Equal(9, holder.Values["default"]);
        var nested = S.Deserialize<IReadOnlyDictionary<string, ReadOnlyDictionaryValue>>("<IReadOnlyDictionary><Entry key='outer'><Value><Number>5</Number></Value></Entry></IReadOnlyDictionary>")!;
        Assert.Equal(5, nested["outer"].Number);
        var map = S.Deserialize<IReadOnlyDictionary<string, Dictionary<string, int>>>("<IReadOnlyDictionary><Entry key='outer'><Value><Entry key='inner'><Value>6</Value></Entry></Value></Entry></IReadOnlyDictionary>")!;
        Assert.Equal(6, map["outer"]["inner"]);
    }

    [Fact]
    public void Generated_member_and_context_deserialize_literal_nested_dictionary()
    {
        const string xml = "<GeneratedReadOnlyDictionaryModel><Values><Entry key='outer'><Value><Number>23</Number></Value></Entry></Values></GeneratedReadOnlyDictionaryModel>";
        foreach (XmlSerializerOptions options in new XmlSerializerOptions[] { new(), new() { TypeInfoResolver = GeneratedReadOnlyDictionaryContext.Default } })
        {
            var model = S.Deserialize<GeneratedReadOnlyDictionaryModel>(xml, options)!;
            Assert.Equal(23, model.Values["outer"].Number);
            Assert.Contains("<Values>", S.Serialize(model, options));
        }
    }

    [Fact]
    public void Duplicate_is_rejected_before_repeated_value_effects_in_all_dictionary_forms()
    {
        foreach (Type type in new[] { typeof(Dictionary<string, int>), typeof(IDictionary<string, int>), typeof(IReadOnlyDictionary<string, int>) })
        foreach (string child in new[] { "<Value>2</Value>", "<Value>bad-int</Value>", new string(' ', 20_000) + "<broken" })
        {
            string root = type.Name.Split('`')[0];
            var converter = new CountingIntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            string xml = $"<{root}><Entry key='x'><Value>1</Value></Entry><Entry key='x'>{child}</Entry></{root}>";
            Assert.Contains("Duplicate dictionary key 'x'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, type, options)).Message);
            Assert.Equal(1, converter.Reads);
        }
        var first = new CountingIntConverter(); var strict = new XmlSerializerOptions(); strict.Converters.Add(first);
        const string invalidAttribute = "<IReadOnlyDictionary xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Entry key='x'><Value>1</Value></Entry><Entry key='x' xsi:nil='false'><Value>2</Value></Entry></IReadOnlyDictionary>";
        Assert.Contains("xsi:nil attribute is not supported", Assert.Throws<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>(invalidAttribute, strict)).Message);
        Assert.Equal(1, first.Reads);
        var comparerValue = new CountingIntConverter(); var comparerOptions = new XmlSerializerOptions(); comparerOptions.Converters.Add(comparerValue);
        Assert.Contains("Duplicate dictionary key 'A'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<CaseInsensitiveDictionary>("<CaseInsensitiveDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='A'><Value>2</Value></Entry></CaseInsensitiveDictionary>", comparerOptions)).Message);
        Assert.Equal(1, comparerValue.Reads);
    }

    [Fact]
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
        Assert.Contains("Duplicate dictionary key 'x'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<GeneratedReadOnlyDictionaryModel>(xml, options)).Message);
        Assert.Equal(1, factories); Assert.Equal(1, setters); Assert.Equal(1, before); Assert.Equal(1, after);
        Assert.Equal(17, reached!.Number); Assert.Equal(0, memberSets); Assert.Empty(host.Values);
    }

    [Theory]
    [InlineData("<IReadOnlyDictionary><Entry key='x'><Bad/></Entry></IReadOnlyDictionary>")]
    [InlineData("<IReadOnlyDictionary xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'><Entry key='x'><Value>1</Value></Entry></IReadOnlyDictionary>")]
    [InlineData("<IReadOnlyDictionary xmlns='urn:wrong'><Entry key='x'><Value>1</Value></Entry></IReadOnlyDictionary>")]
    public void Malformed_value_nil_structure_and_unknown_namespace_fail_in_strict_mode(string xml) =>
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));

    [Fact]
    public void Dtd_external_entity_depth_quota_and_trailing_input_remain_rejected()
    {
        const string dtd = "<!DOCTYPE IReadOnlyDictionary [<!ENTITY x '17'>]><IReadOnlyDictionary><Entry key='k'><Value>&x;</Value></Entry></IReadOnlyDictionary>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>(dtd));
        Assert.Equal(17, S.Deserialize<IReadOnlyDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["k"]);
        Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>("<!DOCTYPE IReadOnlyDictionary SYSTEM 'urn:blocked'><IReadOnlyDictionary/>", new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>("<IReadOnlyDictionary><Entry key='k'><Value>1</Value></Entry></IReadOnlyDictionary><extra/>"));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, int>>("<IReadOnlyDictionary><Entry key='k'><Value>1</Value></Entry></IReadOnlyDictionary>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IReadOnlyDictionary<string, string>>("<IReadOnlyDictionary><Entry key='k'><Value>" + new string('x', 100) + "</Value></Entry></IReadOnlyDictionary>", new XmlSerializerOptions { MaxCharactersInDocument = 100 }));
    }

    [Fact]
    public void Byte_stream_root_and_context_routes_accept_the_same_literal_document()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<IReadOnlyDictionary><Entry key='k'><Value>19</Value></Entry></IReadOnlyDictionary>");
        Assert.Equal(19, S.Deserialize<IReadOnlyDictionary<string, int>>(bytes)!["k"]);
        using var stream = new MemoryStream(bytes);
        Assert.Equal(19, S.Deserialize<IReadOnlyDictionary<string, int>>(stream)!["k"]);
        Assert.Equal(19, S.Deserialize<IReadOnlyDictionary<string, int>>(bytes, GeneratedReadOnlyDictionaryContext.Default)!["k"]);
    }

    [Theory]
    [InlineData(typeof(IReadOnlyDictionary<int, int>))]
    [InlineData(typeof(ReadOnlyDictionary<string, int>))]
    [InlineData(typeof(DerivedReadOnlyDictionary))]
    public void Unsupported_roots_remain_unsupported(Type type) => Assert.Throws<NotSupportedException>(() => S.Deserialize("<root/>", type));

    [Fact]
    public void Generic_readonly_dictionary_without_nongeneric_idictionary_is_rejected_before_callbacks()
    {
        foreach (Type type in new[] { typeof(IReadOnlyDictionary<string, int>), typeof(IDictionary<string, int>) })
        {
            var value = new GenericOnlyDictionary(); var policy = new CountingPolicy();
            // Historical identity: the generic-only route now reaches source-owned acquisition failure.
            var error = Assert.Throws<Exception>(() => S.Serialize(value, type, new XmlSerializerOptions { DictionaryKeyPolicy = policy }));
            Assert.Equal("must not enumerate", error.Message);
            Assert.Equal(1, value.Enumerations); Assert.Equal(0, policy.Calls);
        }
    }

    [Fact]
    public void Key_policy_transforms_attribute_values_only_and_reads_stay_literal()
    {
        IReadOnlyDictionary<string, int> map = new Dictionary<string, int>(StringComparer.Ordinal) { ["a&b"] = 17 };
        var policy = new CountingPolicy(); var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        string xml = S.Serialize(map, options); Assert.Contains("key=\"mapped-a&amp;b\"", xml); Assert.Equal(1, policy.Calls);
        Assert.Equal(17, S.Deserialize<IReadOnlyDictionary<string, int>>(xml, options)!["mapped-a&b"]); Assert.Equal(1, policy.Calls);
        Assert.All(typeof(IReadOnlyDictionary<,>).GetGenericArguments(), p => Assert.Equal(GenericParameterAttributes.None, p.GenericParameterAttributes & GenericParameterAttributes.VarianceMask));
    }

    private sealed class CountingIntConverter : XmlConverter<int>
    {
        public int Reads;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return XmlConvert.ToInt32(reader.ReadElementContentAsString()); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteString(XmlConvert.ToString(value));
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
