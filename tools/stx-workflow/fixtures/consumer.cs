
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Serializer = System.Text.Xml.XmlSerializer;

public static class Program
{
    public static void Main()
    {
        const string wire = "<record id=\"11\"><name>tea &amp; coffee 😀</name><later>17</later></record>";
        var supplied = new XmlSerializerOptions { MaxDepth = 8 };
        var context = new PackageContext(supplied);
        var info = context.RecordInfo;
        Check(ReferenceEquals(supplied, context.Options) && supplied.IsReadOnly, "options identity/freeze");
        Check(ReferenceEquals(context.Options.TypeInfoResolver, context) &&
              ReferenceEquals(context.GetTypeInfo(typeof(Record)), info), "context resolver binding");
        Check(ReferenceEquals(info, new PackageContext().RecordInfo), "shared definitions");
        Check(info.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow, "declared policy");
        Check(context.Options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Skip, "global fallback control");
        Check(info.OnSerializing is not null && info.OnSerialized is not null &&
              info.OnDeserializing is not null && info.OnDeserialized is not null, "lifecycle discovery");
        Check(PackageContext.Default.Options.MaxDepth == 8, "generated defaults");
        var value = new Record { Id = 11, Name = "tea & coffee 😀", Later = 17 };
        Check(Serializer.Serialize(value, context) == wire, "generated exact wire/order");
        Trace("serializing:11:17", "serialized:11:17");
        Check(Serializer.Serialize(value, new XmlSerializerOptions()) == wire, "reflection equivalence");
        Trace("serializing:11:17", "serialized:11:17");
        Check(Serializer.Serialize((object)value, context.Options, (XmlTypeInfo)info) == wire, "untyped metadata write");
        Trace("serializing:11:17", "serialized:11:17");
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, context);
        Check(Encoding.UTF8.GetString(bytes) == wire, "UTF8 output");
        Trace("serializing:11:17", "serialized:11:17");
        using var output = new MemoryStream();
        Serializer.Serialize(output, value, context.Options, info);
        Check(output.CanWrite && output.ToArray().SequenceEqual(bytes), "borrowed write stream");
        Trace("serializing:11:17", "serialized:11:17");
        int before = Record.Constructed;
        Values(Serializer.Deserialize<Record>(wire, context.Options, info));
        Check(Record.Constructed == before + 1, "factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Values(Serializer.Deserialize(wire, context.Options, (XmlTypeInfo)info));
        Trace("deserializing:0:0", "deserialized:11:17");
        Values(Serializer.Deserialize<Record>(bytes.AsSpan(), context.Options, info));
        Trace("deserializing:0:0", "deserialized:11:17");
        using var input = new MemoryStream(bytes);
        Values(Serializer.Deserialize<Record>(input, context));
        Check(input.CanRead, "borrowed read stream");
        Trace("deserializing:0:0", "deserialized:11:17");
        Reject(() => Serializer.Deserialize<Record>(wire.Replace("<later>", "<extra/><later>"), context), "Unmapped XML member '{}extra'.");
        Reject(() => Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e 'x'>]>" + wire, context), "DTD is prohibited");
        var dtd = new PackageContext(new XmlSerializerOptions { AllowDtd = true });
        Record.Events.Clear();
        Values(Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e 'tea &amp; coffee 😀'>]>" +
            wire.Replace("tea &amp; coffee 😀", "&e;"), dtd));
        Trace("deserializing:0:0", "deserialized:11:17");
        Reject(() => Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e SYSTEM 'urn:stx:blocked'>]>" +
            wire.Replace("tea &amp; coffee 😀", "&e;"), dtd), "External XML entities and DTDs are not permitted.");
        // The failed external read above may leave its before-read callback; start a new phase.
        Record.Events.Clear();
        Check(Environment.Version.ToString() == "10.0.8", "application runtime");
        var generated = PackageContext.Default;
        Check(generated.Options.PropertyNameCaseInsensitive && generated.Options.IsReadOnly &&
              ReferenceEquals(generated.Options, generated.Options) && ReferenceEquals(generated, generated.Options.TypeInfoResolver),
              "generated case default identity/freeze");
        Check(ReferenceEquals(info, generated.RecordInfo) && !supplied.PropertyNameCaseInsensitive &&
              ReferenceEquals(supplied, context.Options), "shared definition without supplied-options overlay");
        const string alias = "<record iD=\"11\"><nAMe>tea &amp; coffee 😀</nAMe><lATER>17</lATER></record>";
        byte[] aliasBytes = Encoding.UTF8.GetBytes(alias);
        using var aliasInput = new MemoryStream(aliasBytes);
        Func<Record?>[] reads = [
            () => Serializer.Deserialize<Record>(alias, generated),
            () => (Record?)Serializer.Deserialize(alias, typeof(Record), generated),
            () => Serializer.Deserialize<Record>(aliasBytes.AsSpan(), generated),
            () => Serializer.Deserialize<Record>(aliasInput, generated)
        ];
        foreach (var read in reads)
        {
            before = Record.Constructed;
            Values(read()); Check(Record.Constructed == before + 1, "generated alias factory once");
            Trace("deserializing:0:0", "deserialized:11:17");
        }
        Check(aliasInput.CanRead, "borrowed alias stream");
        Reject(() => Serializer.Deserialize<Record>(alias, context), "Unmapped XML member '{}iD'.");
        Trace("deserializing:0:0");
        Reject(() => Serializer.Deserialize<Record>(alias, context.Options, info), "Unmapped XML member '{}iD'.");
        Trace("deserializing:0:0");
        before = Record.Constructed;
        Values(Serializer.Deserialize<Record>(alias, new XmlSerializerOptions { PropertyNameCaseInsensitive = true }, info));
        Check(Record.Constructed == before + 1, "explicit enabled metadata factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Check(Serializer.Serialize(value, generated) == wire, "case setting leaves write names/order unchanged");
        Trace("serializing:11:17", "serialized:11:17");
        Reject(() => Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e 'x'>]>" + wire, generated), "DTD is prohibited");
        Check(Record.Events.Count == 0, "generated DTD denial precedes model hooks");
        Console.WriteLine("PACKAGE_GENERATED_CASE_SETTING_OK contextReads=4 explicitRead=1 suppliedFalse=2");
        var populated = new XmlSerializerOptions();
        before = Record.Constructed;
        populated.MakeReadOnly(populateMissingResolver: true);
        Check(populated.IsReadOnly && ReferenceEquals(populated.TypeInfoResolver, ReflectionXmlTypeInfoResolver.Instance),
              "explicit reflection population/freeze");
        var reflectionInfo = populated.GetTypeInfo(typeof(Record));
        Check(ReferenceEquals(reflectionInfo, populated.GetTypeInfo(typeof(Record))) &&
              Record.Constructed == before && Record.Events.Count == 0, "freeze/query without model effects");
        populated.MakeReadOnly(false); populated.MakeReadOnly(true);
        Values(Serializer.Deserialize<Record>(wire, populated));
        Check(Record.Constructed == before + 1, "explicit reflection factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        var frozen = new XmlSerializerOptions();
        frozen.MakeReadOnly(false);
        try { frozen.MakeReadOnly(true); throw new InvalidOperationException("Expected frozen resolver rejection"); }
        catch (InvalidOperationException error)
        { Check(error.Message == "Options are read-only after their first use.", "frozen resolver rejection"); }
        Check(frozen.IsReadOnly && frozen.TypeInfoResolver is null, "no frozen resolver retrofit");
        var retained = new XmlSerializerOptions { TypeInfoResolver = context };
        retained.MakeReadOnly(true);
        Check(ReferenceEquals(retained.TypeInfoResolver, context) && ReferenceEquals(retained.GetTypeInfo(typeof(Record)), info) &&
              ReferenceEquals(supplied, context.Options) && Record.Events.Count == 0, "configured resolver/owner preserved");
        Console.WriteLine("PACKAGE_EXPLICIT_REFLECTION_FREEZE_OK");
        Check(Serializer.SerializeToUtf8Bytes((object)value, typeof(Record), context.Options).SequenceEqual(bytes),
              "runtime Type bytes with actual context options");
        Trace("serializing:11:17", "serialized:11:17");
        Check(Serializer.SerializeToUtf8Bytes((object)value, typeof(Record), new XmlSerializerOptions()).SequenceEqual(bytes),
              "runtime Type bytes reflection");
        Trace("serializing:11:17", "serialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_BYTES_OK");
        using var runtimeStream = new MemoryStream();
        Serializer.Serialize(runtimeStream, (object)value, typeof(Record), context.Options);
        Check(runtimeStream.CanWrite && runtimeStream.ToArray().SequenceEqual(bytes), "runtime Type stream actual context options");
        Trace("serializing:11:17", "serialized:11:17");
        using var reflectionStream = new MemoryStream();
        Serializer.Serialize(reflectionStream, (object)value, typeof(Record), new XmlSerializerOptions());
        Check(reflectionStream.CanWrite && reflectionStream.ToArray().SequenceEqual(bytes), "runtime Type stream reflection");
        Trace("serializing:11:17", "serialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_STREAM_OK");
        using var runtimeInput = new MemoryStream(bytes, writable: false);
        before = Record.Constructed;
        Values(Serializer.Deserialize(runtimeInput, typeof(Record), context.Options));
        Check(runtimeInput.CanRead && Record.Constructed == before + 1, "runtime Type read actual context options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        using var reflectionInput = new MemoryStream(bytes, writable: false);
        before = Record.Constructed;
        Values(Serializer.Deserialize(reflectionInput, typeof(Record), new XmlSerializerOptions()));
        Check(reflectionInput.CanRead && Record.Constructed == before + 1, "runtime Type read reflection/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_READ_STREAM_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize(bytes.AsSpan(), typeof(Record), context.Options));
        Check(Record.Constructed == before + 1, "runtime Type span actual context options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        before = Record.Constructed;
        Values(Serializer.Deserialize(bytes.AsSpan(), typeof(Record), new XmlSerializerOptions()));
        Check(Record.Constructed == before + 1, "runtime Type span reflection/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_READ_SPAN_OK");
        Check(Serializer.SerializeToUtf8Bytes((object)value, typeof(Record), context).SequenceEqual(bytes),
              "runtime Type context bytes");
        Trace("serializing:11:17", "serialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CONTEXT_BYTES_OK");
        using var runtimeContextStream = new MemoryStream();
        Serializer.Serialize(runtimeContextStream, (object)value, typeof(Record), context);
        Check(runtimeContextStream.CanWrite && runtimeContextStream.ToArray().SequenceEqual(bytes), "runtime Type context stream");
        Trace("serializing:11:17", "serialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CONTEXT_STREAM_OK");
        using var runtimeContextInput = new MemoryStream(bytes, writable: false);
        before = Record.Constructed;
        Values(Serializer.Deserialize(runtimeContextInput, typeof(Record), context));
        Check(runtimeContextInput.CanRead && Record.Constructed == before + 1, "runtime Type context input/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CONTEXT_READ_STREAM_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize(bytes.AsSpan(), typeof(Record), context));
        Check(Record.Constructed == before + 1, "runtime Type context span/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CONTEXT_READ_SPAN_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize(wire.AsSpan(), typeof(Record), context.Options));
        Check(Record.Constructed == before + 1, "runtime Type character span actual options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CHAR_SPAN_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize(wire.AsSpan(), typeof(Record), context));
        Check(Record.Constructed == before + 1, "runtime Type context character span/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CONTEXT_CHAR_SPAN_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize<Record>(wire.AsSpan(), context.Options));
        Check(Record.Constructed == before + 1, "generic character span actual options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_GENERIC_CHAR_SPAN_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize(wire.AsSpan(), context.Options, (XmlTypeInfo)info));
        Check(Record.Constructed == before + 1, "base metadata character span actual options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_UNTYPED_METADATA_CHAR_SPAN_OK");
        before = Record.Constructed;
        Record? typedCharacterRecord = Serializer.Deserialize<Record>(wire.AsSpan(), context.Options, info);
        Values(typedCharacterRecord); Check(Record.Constructed == before + 1, "typed metadata character span actual options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_TYPED_METADATA_CHAR_SPAN_OK");
        var keyPolicy = new PackageKeyPolicy();
        var keyOptions = new XmlSerializerOptions { DictionaryKeyPolicy = keyPolicy };
        var keyContext = new PackageContext(keyOptions);
        string keyWire = Serializer.Serialize(new Dictionary<string, int> { ["a<&😀"] = 17 }, keyContext);
        var keyRead = Serializer.Deserialize<Dictionary<string, int>>(keyWire, keyContext)!;
        Check(keyRead.Count == 1 && keyRead["key:a<&😀"] == 17 && keyPolicy.Calls == 1, "write-only dictionary key values");
        Check(ReferenceEquals(keyOptions, keyContext.Options) && ReferenceEquals(keyPolicy, new XmlSerializerOptions(keyOptions).DictionaryKeyPolicy), "actual policy options/shallow copy");
        Console.WriteLine("PACKAGE_DICTIONARY_KEY_POLICY_OK");
        var camelOptions = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var camelContext = new PackageContext(camelOptions);
        string camelWire = Serializer.Serialize(new Dictionary<string, int> { ["URLValue<&😀"] = 17 }, camelContext);
        Check(camelWire.Contains("key=\"urlValue&lt;&amp;😀\"", StringComparison.Ordinal) &&
              Serializer.Deserialize<Dictionary<string, int>>(camelWire, camelContext)!["urlValue<&😀"] == 17, "camel key values/literal read");
        Check(ReferenceEquals(XmlNamingPolicy.CamelCase, new XmlSerializerOptions(camelOptions).DictionaryKeyPolicy) &&
              XmlNamingPolicy.CamelCase.ConvertName("ABC DEF") == "abc DEF", "camel singleton/casing");
        try { XmlNamingPolicy.CamelCase.ConvertName(null!); throw new InvalidOperationException("Expected null rejection"); }
        catch (ArgumentNullException error) { Check(error.ParamName == "name", "camel null parameter"); }
        Console.WriteLine("PACKAGE_CAMEL_CASE_POLICY_OK");
        foreach (var policy in new[] { XmlNamingPolicy.KebabCaseLower, XmlNamingPolicy.KebabCaseUpper,
                     XmlNamingPolicy.SnakeCaseLower, XmlNamingPolicy.SnakeCaseUpper })
        {
            var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
            var key = "URLValue<&😀";
            var record = new Record { Id = 11, Name = "unchanged & value", Later = 17 };
            string wireValue = Serializer.Serialize(new Dictionary<string, int> { [key] = 17 }, options);
            string transformed = policy.ConvertName(key);
            Check(wireValue.Contains("key=\"" + System.Security.SecurityElement.Escape(transformed) + "\"", StringComparison.Ordinal),
                  "separator key escaping");
            Check(Serializer.Deserialize<Dictionary<string, int>>(wireValue, options)![transformed] == 17,
                  "separator literal key read");
            string recordWire = Serializer.Serialize(record, options);
            Check(recordWire.Contains("<name>unchanged &amp; value</name>", StringComparison.Ordinal) &&
                  recordWire.Contains("<later>17</later>", StringComparison.Ordinal), "separator leaves members unchanged");
            Check(ReferenceEquals(policy, new XmlSerializerOptions(options).DictionaryKeyPolicy) &&
                  ReferenceEquals(policy, policy == XmlNamingPolicy.KebabCaseLower ? XmlNamingPolicy.KebabCaseLower :
                      policy == XmlNamingPolicy.KebabCaseUpper ? XmlNamingPolicy.KebabCaseUpper :
                      policy == XmlNamingPolicy.SnakeCaseLower ? XmlNamingPolicy.SnakeCaseLower : XmlNamingPolicy.SnakeCaseUpper),
                  "separator singleton/shallow copy");
            try { policy.ConvertName(null!); throw new InvalidOperationException("Expected separator null rejection"); }
            catch (ArgumentNullException error) { Check(error.ParamName == "name", "separator null parameter"); }
        }
        Console.WriteLine("PACKAGE_SEPARATOR_CASE_POLICIES_OK");
        NamedPolicyDefaults();
        Console.WriteLine("PACKAGE_CONSUMER_OK");
    }
    private static void NamedPolicyDefaults()
    {
        const string expected = "<named id=\"7\"><MyMap><Entry key=\"my_key\"><Value>17</Value></Entry></MyMap></named>";
        var value = new NamedPolicyRecord { Id = 7, Map = new() { ["MyKey"] = 17 } };
        Func<XmlSerializerOptions?, XmlSerializerContext>[] factories = [
            options => new PackageNamedDefaultContext(options),
            options => new PackageNamedMetadataContext(options)
        ];
        foreach (var create in factories)
        {
            var generated = create(null);
            Check(ReferenceEquals(XmlNamingPolicy.SnakeCaseLower, generated.Options.DictionaryKeyPolicy) &&
                  generated.Options.IsReadOnly && ReferenceEquals(generated, generated.Options.TypeInfoResolver), "named generated singleton/binding");
            var info = generated.GetTypeInfo(typeof(NamedPolicyRecord))!;
            Check(Serializer.Serialize(value, generated) == expected, "named independent exact wire/member names");
            Check(Serializer.Deserialize<NamedPolicyRecord>(expected, generated)!.Map["my_key"] == 17, "named literal key read");
            foreach (var policy in new XmlNamingPolicy?[] { null, XmlNamingPolicy.CamelCase })
            {
                var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
                var supplied = create(options);
                Check(ReferenceEquals(options, supplied.Options) && options.IsReadOnly &&
                      ReferenceEquals(supplied, options.TypeInfoResolver) && ReferenceEquals(policy, options.DictionaryKeyPolicy), "named supplied authority");
                Check(ReferenceEquals(info, supplied.GetTypeInfo(typeof(NamedPolicyRecord))), "named shared definitions");
                string key = policy is null ? "MyKey" : "myKey";
                Check(Serializer.Serialize(value, supplied) == expected.Replace("my_key", key, StringComparison.Ordinal), "named supplied wire");
                var operation = new XmlSerializerOptions(options);
                Check(!operation.IsReadOnly && ReferenceEquals(policy, operation.DictionaryKeyPolicy) &&
                      ReferenceEquals(supplied, operation.TypeInfoResolver), "named mutable copy/resolver");
                operation.DictionaryKeyPolicy = XmlNamingPolicy.KebabCaseUpper;
                Check(Serializer.Serialize(value, operation, info) == expected.Replace("my_key", "MY-KEY", StringComparison.Ordinal) &&
                      ReferenceEquals(policy, options.DictionaryKeyPolicy), "named operation authority without definition overlay");
            }
        }
        Check(ReferenceEquals(XmlNamingPolicy.SnakeCaseLower, PackageNamedDefaultContext.Default.Options.DictionaryKeyPolicy) &&
              ReferenceEquals(XmlNamingPolicy.SnakeCaseLower, PackageNamedMetadataContext.Default.Options.DictionaryKeyPolicy), "named static defaults both modes");
        Console.WriteLine("PACKAGE_GENERATED_NAMED_KEY_POLICY_OK modes=2");
    }
    private sealed class PackageKeyPolicy : XmlNamingPolicy
    { public int Calls; public override string ConvertName(string name) { Calls++; return "key:" + name; } }
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
    private static void Values(object? value) => Check(value is Record { Id: 11, Later: 17, Name: "tea & coffee 😀" }, "actual read values");
    private static void Trace(params string[] expected)
    { Check(Record.Events.SequenceEqual(expected), "callback order/values"); Record.Events.Clear(); }
    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (XmlException error)
        { Check(error.ToString().Contains(reason, StringComparison.Ordinal), "Wrong XML rejection: " + error); return; }
        throw new InvalidOperationException("Expected XML rejection: " + reason);
    }
}

[XmlRoot("record")]
[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public class Record : IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized
{
    public static List<string> Events { get; } = [];
    public static int Constructed { get; private set; }
    public Record() => Constructed++;
    [XmlElement("later")] [XmlPropertyOrder(1)] public int Later { get; set; }
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("name")] [XmlPropertyOrder(-1)] public string Name { get; set; } = "";
    public void OnSerializing() => Events.Add($"serializing:{Id}:{Later}");
    public void OnSerialized() => Events.Add($"serialized:{Id}:{Later}");
    public void OnDeserializing() => Events.Add($"deserializing:{Id}:{Later}");
    public void OnDeserialized() => Events.Add($"deserialized:{Id}:{Later}");
}
[XmlSourceGenerationOptions(MaxDepth = 8, PropertyNameCaseInsensitive = true)]
[XmlSerializable(typeof(Record), TypeInfoPropertyName = "RecordInfo")]
public partial class PackageContext : XmlSerializerContext;

[XmlRoot("named")]
public class NamedPolicyRecord
{
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("MyMap")] public Dictionary<string, int> Map { get; set; } = new();
}
[XmlSourceGenerationOptions(DictionaryKeyPolicy = XmlKnownNamingPolicy.SnakeCaseLower)]
[XmlSerializable(typeof(NamedPolicyRecord))]
public partial class PackageNamedDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, DictionaryKeyPolicy = XmlKnownNamingPolicy.SnakeCaseLower)]
[XmlSerializable(typeof(NamedPolicyRecord))]
public partial class PackageNamedMetadataContext : XmlSerializerContext;
