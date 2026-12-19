
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Serializer = System.Text.Xml.XmlSerializer;

public static partial class Program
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
        Reject<XmlProcessingException>(() => Serializer.Deserialize<Record>(wire.Replace("<later>", "<extra/><later>"), context), "Unmapped XML member '{}extra'.");
        var fourth = new PackageContext(new XmlSerializerOptions(supplied) { TypeInfoResolver = null, XmlEdition = Xml10Edition.Fourth });
        RejectFourthEditionDtd(wire, fourth);
        var dtd = new PackageContext(new XmlSerializerOptions { AllowDtd = true });
        Record.Events.Clear();
        Values(Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e 'tea &amp; coffee 😀'>]>" +
            wire.Replace("tea &amp; coffee 😀", "&e;"), dtd));
        Trace("deserializing:0:0", "deserialized:11:17");
        Reject<XmlProcessingException>(() => Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e SYSTEM 'urn:stx:blocked'>]>" +
            wire.Replace("tea &amp; coffee 😀", "&e;"), dtd), "External XML entities and DTDs are not permitted.");
        // The failed external read above may leave its before-read callback; start a new phase.
        Record.Events.Clear();
        Check(Environment.Version.ToString() == "10.0.16", "application runtime");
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
        Reject<XmlProcessingException>(() => Serializer.Deserialize<Record>(alias, context), "Unmapped XML member '{}iD'.");
        Trace("deserializing:0:0");
        Reject<XmlProcessingException>(() => Serializer.Deserialize<Record>(alias, context.Options, info), "Unmapped XML member '{}iD'.");
        Trace("deserializing:0:0");
        before = Record.Constructed;
        Values(Serializer.Deserialize<Record>(alias, new XmlSerializerOptions { PropertyNameCaseInsensitive = true }, info));
        Check(Record.Constructed == before + 1, "explicit enabled metadata factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Check(Serializer.Serialize(value, generated) == wire, "case setting leaves write names/order unchanged");
        Trace("serializing:11:17", "serialized:11:17");
        var fourthGenerated = new PackageContext(new XmlSerializerOptions(generated.Options) { TypeInfoResolver = null, XmlEdition = Xml10Edition.Fourth });
        RejectFourthEditionDtd(wire, fourthGenerated);
        Check(Record.Events.Count == 0, "generated DTD denial precedes model hooks");
        foreach (var candidate in new[] { context, generated })
        {
            Check(candidate.Options.XmlEdition == Xml10Edition.Fifth, "original options retain default Fifth edition");
            before = Record.Constructed;
            try
            {
                Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e 'x'>]>" + wire, candidate);
                throw new InvalidOperationException("Expected candidate DTD rejection");
            }
            catch (XmlProcessingException error)
            {
                Check(error.GetType() == typeof(XmlProcessingException) && error.LineNumber == 1 && error.LinePosition == 10 &&
                      error.Message == new XmlProcessingException("DTD processing is prohibited.", null, 1, 10).Message &&
                      error.InnerException is XmlProcessingException cause &&
                      cause.GetType().FullName == "System.Text.Xml.Internal.Reader.ParserFailure" &&
                      cause.LineNumber == 1 && cause.LinePosition == 10 && cause.Message == error.Message,
                      "exact normalized candidate DTD rejection and preserved cause");
            }
            Check(Record.Constructed == before && Record.Events.Count == 0, "candidate DTD denial precedes factory/model hooks");
        }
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
        SafetyProbe();
        FormattingProbe();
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
    private static void SafetyProbe()
    {
        string n = Environment.NewLine;
        const string compact = "<layout><payload><value>leaf</value></payload><after>done</after></layout>";
        string indented = "<layout>" + n + "  <payload>" + n + "    <value>leaf</value>" + n +
            "  </payload>" + n + "  <after>done</after>" + n + "</layout>";
        Func<XmlSerializerOptions?, XmlSerializerContext>[] factories = [
            options => new PackageLayoutDefaultContext(options),
            options => new PackageLayoutMetadataContext(options)
        ];
        foreach (var create in factories)
        {
            var generated = create(null);
            var info = generated.GetTypeInfo(typeof(PackageLayoutRecord))!;
            Check(generated.Options.WriteIndented && generated.Options.IsReadOnly &&
                  ReferenceEquals(generated, generated.Options.TypeInfoResolver), "layout generated defaults/freeze");
            LayoutWire(new PackageLayoutRecord(), generated, indented);
            foreach (bool indent in new[] { false, true })
            {
                var ordinaryOptions = new XmlSerializerOptions { WriteIndented = indent };
                var ordinary = create(ordinaryOptions);
                Check(ReferenceEquals(ordinaryOptions, ordinary.Options) && ordinaryOptions.IsReadOnly &&
                      ordinaryOptions.WriteIndented == indent && ReferenceEquals(ordinary, ordinaryOptions.TypeInfoResolver) &&
                      ReferenceEquals(info, ordinary.GetTypeInfo(typeof(PackageLayoutRecord))), "layout supplied authority/definitions");
                LayoutWire(new PackageLayoutRecord(), ordinary, indent ? indented : compact);
                var operation = new XmlSerializerOptions(ordinaryOptions) { WriteIndented = !indent };
                Check(Serializer.Serialize(new PackageLayoutRecord(), operation, info) == (indent ? compact : indented) &&
                      ordinaryOptions.WriteIndented == indent, "layout explicit operation authority without overlay");

                var options = new XmlSerializerOptions { WriteIndented = indent };
                options.Converters.Add(new LayoutPayloadConverter(options));
                var supplied = create(options);
                Check(ReferenceEquals(options, supplied.Options) && options.WriteIndented == indent && options.IsReadOnly,
                      "opaque actual supplied options");
                (string Kind, string Wire, string[] Nodes)[] cases = [
                    ("child", "<child />tail", ["Element:child:", "Text:#text:tail"]),
                    ("text", "head<child />", ["Text:#text:head", "Element:child:"]),
                    ("space", " \t", ["Whitespace:#whitespace: \t"]),
                    ("cdata", "<![CDATA[<&😀]]>", ["CDATA:#cdata-section:<&😀"]),
                    ("misc", "<!--note--><?probe value?><child />", ["Comment:#comment:note", "ProcessingInstruction:probe:value", "Element:child:"]),
                    ("raw", "<raw xml:space=\"default\"><leaf /></raw>tail", ["Element:raw:", "Element:leaf:", "Text:#text:tail"])
                ];
                foreach (var item in cases)
                {
                    var value = new PackageLayoutRecord { Payload = new() { Value = item.Kind } };
                    string expected = "<layout>" + (indent ? n + "  " : "") + "<payload>" + item.Wire +
                        "</payload>" + (indent ? n + "  " : "") + "<after>done</after>" + (indent ? n : "") + "</layout>";
                    string actual = LayoutWire(value, supplied, expected);
                    string opaqueRoot = Serializer.Serialize(value.Payload, options, supplied.GetTypeInfo(typeof(PackageLayoutPayload))!);
                    Check(opaqueRoot == "<payload>" + item.Wire + "</payload>" &&
                          LayoutNodes(LayoutDocument(opaqueRoot).DocumentElement!).SequenceEqual(item.Nodes), "opaque root wire/parsed nodes");
                    Check(LayoutNodes(LayoutDocument(actual).DocumentElement!["payload"]!).SequenceEqual(item.Nodes),
                          "opaque independent parsed nodes/values");
                    var external = new XmlSerializerOptions(options) { WriteIndented = !indent };
                    // A new converter checks the actual operation options, not the context owner's options.
                    external.Converters.Clear(); external.Converters.Add(new LayoutPayloadConverter(external));
                    string operationWire = "<layout>" + (!indent ? n + "  " : "") + "<payload>" + item.Wire +
                        "</payload>" + (!indent ? n + "  " : "") + "<after>done</after>" + (!indent ? n : "") + "</layout>";
                    Check(Serializer.Serialize(value, external, info) == operationWire && options.WriteIndented == indent,
                          "opaque explicit options/definition authority");
                    value.Space = "preserve";
                    value.Payload.Space = "default";
                    string preserved = "<layout xml:space=\"preserve\"><payload xml:space=\"default\">" + item.Wire +
                        "</payload><after>done</after></layout>";
                    actual = LayoutWire(value, supplied, preserved);
                    Check(LayoutNodes(LayoutDocument(actual).DocumentElement!["payload"]!).SequenceEqual(item.Nodes),
                          "opaque default remains opaque inside inherited preserve");
                    Check(Serializer.Serialize(value, external, info) == preserved, "opaque explicit operation preserve");
                }

                const string logical = "A\rB\nC\r\n<&\"😀";
                const string attribute = "A&#xD;B&#xA;C&#xD;&#xA;&lt;&amp;&quot;😀";
                const string text = "A&#xD;B\nC&#xD;\n&lt;&amp;\"😀";
                var escaped = new PackageLayoutRecord { Stamp = logical, After = logical };
                string escapedWire = "<layout stamp=\"" + attribute + "\">" + (indent ? n + "  " : "") +
                    "<payload>" + (indent ? n + "    " : "") + "<value>leaf</value>" + (indent ? n + "  " : "") +
                    "</payload>" + (indent ? n + "  " : "") + "<after>" + text + "</after>" + (indent ? n : "") + "</layout>";
                var document = LayoutDocument(LayoutWire(escaped, ordinary, escapedWire));
                var root = document.DocumentElement!;
                Check(root.GetAttribute("stamp") == logical && root["after"]!.InnerText == logical,
                      "scalar/attribute CR LF CRLF escaping values");
                var map = new Dictionary<string, string> { [logical] = logical };
                string mapWire = "<Dictionary>" + (indent ? n + "  " : "") + "<Entry key=\"" + attribute + "\">" +
                    (indent ? n + "    " : "") + "<Value>" + text + "</Value>" + (indent ? n + "  " : "") +
                    "</Entry>" + (indent ? n : "") + "</Dictionary>";
                string actualMap = Serializer.Serialize(map, ordinary);
                Check(actualMap == mapWire, "dictionary exact escaped wire");
                var entry = LayoutDocument(actualMap).DocumentElement!["Entry"]!;
                Check(entry.GetAttribute("key") == logical && entry["Value"]!.InnerText == logical,
                      "dictionary parsed key/value CR LF CRLF");
            }
            (string? Root, string? Child, string Wire)[] scopes = [
                ("preserve", null, "<layout xml:space=\"preserve\"><payload><value>leaf</value></payload><after>done</after></layout>"),
                ("preserve", "default", "<layout xml:space=\"preserve\"><payload xml:space=\"default\">" + n + "    <value>leaf</value>" + n + "  </payload><after>done</after></layout>"),
                (null, "preserve", "<layout>" + n + "  <payload xml:space=\"preserve\"><value>leaf</value></payload>" + n + "  <after>done</after>" + n + "</layout>"),
                ("default", null, "<layout xml:space=\"default\">" + n + "  <payload>" + n + "    <value>leaf</value>" + n + "  </payload>" + n + "  <after>done</after>" + n + "</layout>")
            ];
            foreach (var scope in scopes)
            {
                var value = new PackageLayoutRecord { Space = scope.Root, Payload = new() { Space = scope.Child } };
                var document = LayoutDocument(LayoutWire(value, generated, scope.Wire));
                var root = document.DocumentElement!;
                Check(root["payload"]!["value"]!.InnerText == "leaf" && root["after"]!.InnerText == "done",
                      "scope parsed ordinary values/sibling restoration");
            }
        }
        Check(PackageLayoutDefaultContext.Default.Options.WriteIndented && PackageLayoutMetadataContext.Default.Options.WriteIndented,
              "layout static generated true defaults both modes");
        Console.WriteLine("PACKAGE_SAFE_INDENTED_CONTENT_OK");
    }
    private static void FormattingProbe()
    {
        const string compact = "<layout><payload><value>leaf</value></payload><after>done</after></layout>";
        const string defaults = "<layout>\r\n\t<payload>\r\n\t\t<value>leaf</value>\r\n\t</payload>\r\n\t<after>done</after>\r\n</layout>";
        string Known(bool indent, string n, string pad) => indent
            ? "<layout>" + n + pad + "<payload>" + n + pad + pad + "<value>leaf</value>" + n + pad +
                "</payload>" + n + pad + "<after>done</after>" + n + "</layout>"
            : compact;
        Func<XmlSerializerOptions?, XmlSerializerContext>[] factories = [
            options => new PackageFormatDefaultContext(options),
            options => new PackageFormatMetadataContext(options)
        ];
        XmlSerializerContext[][] contexts = [
            [new PackageFormatDefaultContext(), new PackageFormatDefaultContext(null), PackageFormatDefaultContext.Default],
            [new PackageFormatMetadataContext(), new PackageFormatMetadataContext(null), PackageFormatMetadataContext.Default]
        ];
        var lazyOptions = typeof(XmlSerializerContext).GetField("_options", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        for (int mode = 0; mode < factories.Length; mode++)
        {
            var create = factories[mode];
            var info = contexts[mode][0].GetTypeInfo(typeof(PackageLayoutRecord))!;
            foreach (var generated in contexts[mode])
            {
                Check(ReferenceEquals(info, generated.GetTypeInfo(typeof(PackageLayoutRecord))) &&
                      lazyOptions.GetValue(generated) is null, "format metadata before lazy options");
                var options = generated.Options;
                Check(options.WriteIndented && options.IndentCharacter == '\t' && options.IndentSize == 1 &&
                      options.NewLine == "\r\n" && options.IsReadOnly && ReferenceEquals(options, generated.Options) &&
                      ReferenceEquals(generated, options.TypeInfoResolver), "format zero/null/static defaults identity/freeze");
                LayoutWire(new PackageLayoutRecord(), generated, defaults);
            }
            Check(!ReferenceEquals(contexts[mode][0].Options, contexts[mode][1].Options) &&
                  !ReferenceEquals(contexts[mode][1].Options, contexts[mode][2].Options), "format fresh lazy defaults");
            var generalOptions = new XmlSerializerOptions();
            var general = create(generalOptions);
            Check(ReferenceEquals(generalOptions, general.Options) && !generalOptions.WriteIndented &&
                  generalOptions.IndentCharacter == ' ' && generalOptions.IndentSize == 2 &&
                  generalOptions.NewLine == Environment.NewLine && generalOptions.IsReadOnly &&
                  ReferenceEquals(general, generalOptions.TypeInfoResolver) &&
                  ReferenceEquals(info, general.GetTypeInfo(typeof(PackageLayoutRecord))), "format supplied General bypass without merging");
            LayoutWire(new PackageLayoutRecord(), general, compact);
            foreach (var setting in new[] { (Indent: false, Character: '\t', Size: 1, NewLine: "\r\n"),
                         (Indent: true, Character: '\t', Size: 127, NewLine: "\r\n"),
                         (Indent: true, Character: ' ', Size: 0, NewLine: "\n") })
            {
                bool indent = setting.Indent;
                string n = setting.NewLine, pad = new(setting.Character, setting.Size);
                var options = new XmlSerializerOptions { WriteIndented = indent, IndentCharacter = setting.Character,
                    IndentSize = setting.Size, NewLine = n };
                var ordinary = create(options);
                Check(ReferenceEquals(options, ordinary.Options) && options.IsReadOnly &&
                      ReferenceEquals(ordinary, options.TypeInfoResolver) && ReferenceEquals(info, ordinary.GetTypeInfo(typeof(PackageLayoutRecord))) &&
                      options.WriteIndented == indent && options.IndentCharacter == setting.Character && options.IndentSize == setting.Size &&
                      options.NewLine == n, "format supplied nondefault authority");
                LayoutWire(new PackageLayoutRecord(), ordinary, Known(indent, n, pad));
                var external = new XmlSerializerOptions { TypeInfoResolver = ordinary, WriteIndented = !indent,
                    IndentCharacter = ' ', IndentSize = 1, NewLine = "\n" };
                Check(Serializer.Serialize(new PackageLayoutRecord(), external, info) == Known(!indent, "\n", " ") &&
                      ReferenceEquals(info, external.GetTypeInfo(typeof(PackageLayoutRecord))) && options.WriteIndented == indent &&
                      options.IndentSize == setting.Size && options.NewLine == n, "format actual external operation options same metadata");
                (string? Root, string? Child, string Wire)[] scopes = [
                    ("preserve", null, "<layout xml:space=\"preserve\"><payload><value>leaf</value></payload><after>done</after></layout>"),
                    ("preserve", "default", "<layout xml:space=\"preserve\"><payload xml:space=\"default\">" + (indent ? n + pad + pad : "") + "<value>leaf</value>" + (indent ? n + pad : "") + "</payload><after>done</after></layout>"),
                    (null, "preserve", "<layout>" + (indent ? n + pad : "") + "<payload xml:space=\"preserve\"><value>leaf</value></payload>" + (indent ? n + pad : "") + "<after>done</after>" + (indent ? n : "") + "</layout>"),
                    ("default", null, Known(indent, n, pad).Replace("<layout>", "<layout xml:space=\"default\">", StringComparison.Ordinal))
                ];
                foreach (var scope in scopes)
                {
                    var value = new PackageLayoutRecord { Space = scope.Root, Payload = new() { Space = scope.Child } };
                    var root = LayoutDocument(LayoutWire(value, ordinary, scope.Wire)).DocumentElement!;
                    Check(root["payload"]!["value"]!.InnerText == "leaf" && root["after"]!.InnerText == "done", "format preserve/reset/sibling values");
                    if (scope.Root == "preserve")
                        Check(root.ChildNodes.Cast<XmlNode>().Select(node => node.Name).SequenceEqual(new[] { "payload", "after" }), "format no added preserve nodes");
                    if (scope.Child == "preserve" || (scope.Root == "preserve" && scope.Child is null))
                        Check(LayoutNodes(root["payload"]!).SequenceEqual(new[] { "Element:value:", "Text:#text:leaf" }), "format preserve payload exact nodes");
                }
                var opaqueOptions = new XmlSerializerOptions { WriteIndented = indent, IndentCharacter = setting.Character, IndentSize = setting.Size, NewLine = n };
                opaqueOptions.Converters.Add(new LayoutPayloadConverter(opaqueOptions));
                var opaque = create(opaqueOptions);
                var operation = new XmlSerializerOptions(external);
                operation.Converters.Add(new LayoutPayloadConverter(operation));
                (string Kind, string Wire, string[] Nodes)[] cases = [
                    ("child", "<child />tail", ["Element:child:", "Text:#text:tail"]),
                    ("text", "head<child />", ["Text:#text:head", "Element:child:"]),
                    ("space", " \t", ["Whitespace:#whitespace: \t"]),
                    ("cdata", "<![CDATA[<&😀]]>", ["CDATA:#cdata-section:<&😀"]),
                    ("misc", "<!--note--><?probe value?><child />", ["Comment:#comment:note", "ProcessingInstruction:probe:value", "Element:child:"]),
                    ("raw", "<raw xml:space=\"default\"><leaf /></raw>tail", ["Element:raw:", "Element:leaf:", "Text:#text:tail"])
                ];
                foreach (var item in cases)
                {
                    var value = new PackageLayoutRecord { Payload = new() { Value = item.Kind } };
                    string expected = "<layout>" + (indent ? n + pad : "") + "<payload>" + item.Wire + "</payload>" +
                        (indent ? n + pad : "") + "<after>done</after>" + (indent ? n : "") + "</layout>";
                    string actual = LayoutWire(value, opaque, expected);
                    Check(LayoutNodes(LayoutDocument(actual).DocumentElement!["payload"]!).SequenceEqual(item.Nodes), "format opaque exact nodes");
                    string rootWire = Serializer.Serialize(value.Payload, opaqueOptions, opaque.GetTypeInfo(typeof(PackageLayoutPayload))!);
                    Check(rootWire == "<payload>" + item.Wire + "</payload>" &&
                          LayoutNodes(LayoutDocument(rootWire).DocumentElement!).SequenceEqual(item.Nodes), "format opaque root exact wire/nodes");
                    string externalWire = "<layout>" + (!indent ? "\n " : "") + "<payload>" + item.Wire + "</payload>" +
                        (!indent ? "\n " : "") + "<after>done</after>" + (!indent ? "\n" : "") + "</layout>";
                    Check(Serializer.Serialize(value, operation, info) == externalWire, "format opaque actual external options");
                    value.Space = "preserve"; value.Payload.Space = "default";
                    string preserved = "<layout xml:space=\"preserve\"><payload xml:space=\"default\">" + item.Wire + "</payload><after>done</after></layout>";
                    actual = LayoutWire(value, opaque, preserved);
                    var root = LayoutDocument(actual).DocumentElement!;
                    Check(root.ChildNodes.Cast<XmlNode>().Select(node => node.Name).SequenceEqual(new[] { "payload", "after" }) &&
                          LayoutNodes(root["payload"]!).SequenceEqual(item.Nodes) && Serializer.Serialize(value, operation, info) == preserved,
                          "format opaque preserve/default cannot add nodes");
                }
                const string logical = "A\rB\nC\r\n\t<&\"😀";
                const string attribute = "A&#xD;B&#xA;C&#xD;&#xA;&#x9;&lt;&amp;&quot;😀";
                const string text = "A&#xD;B\nC&#xD;\n\t&lt;&amp;\"😀";
                var escaped = new PackageLayoutRecord { Stamp = logical, After = logical };
                string escapedWire = "<layout stamp=\"" + attribute + "\">" + (indent ? n + pad : "") + "<payload>" +
                    (indent ? n + pad + pad : "") + "<value>leaf</value>" + (indent ? n + pad : "") + "</payload>" +
                    (indent ? n + pad : "") + "<after>" + text + "</after>" + (indent ? n : "") + "</layout>";
                var parsed = LayoutDocument(LayoutWire(escaped, ordinary, escapedWire)).DocumentElement!;
                Check(parsed.GetAttribute("stamp") == logical && parsed["after"]!.InnerText == logical, "format literal/parsed attribute and element values");
                string scalar = Serializer.Serialize(logical, ordinary);
                Check(scalar == "<String>" + text + "</String>" && LayoutDocument(scalar).DocumentElement!.InnerText == logical, "format scalar literal/parsed value");
                var textInfo = new XmlTypeInfo<PackageLayoutPayload>("payload", null, [
                    new XmlPropertyInfo("Value", typeof(string), o => ((PackageLayoutPayload)o).Value, null, XmlMemberKind.Text)]);
                string textHost = Serializer.Serialize(new PackageLayoutPayload { Value = logical }, options, textInfo);
                Check(textHost == "<payload>" + text + "</payload>" && LayoutDocument(textHost).DocumentElement!.InnerText == logical, "format selected Text literal/parsed value");
                string map = Serializer.Serialize(new Dictionary<string, string> { [logical] = logical }, ordinary);
                string mapWire = "<Dictionary>" + (indent ? n + pad : "") + "<Entry key=\"" + attribute + "\">" +
                    (indent ? n + pad + pad : "") + "<Value>" + text + "</Value>" + (indent ? n + pad : "") + "</Entry>" + (indent ? n : "") + "</Dictionary>";
                var entry = LayoutDocument(map).DocumentElement!["Entry"]!;
                Check(map == mapWire && entry.GetAttribute("key") == logical && entry["Value"]!.InnerText == logical, "format dictionary literal/parsed key/value");
            }
        }
        Console.WriteLine("PACKAGE_CONTROLLED_FORMATTING_OK");
    }
    private static string LayoutWire(PackageLayoutRecord value, XmlSerializerContext context, string expected)
    {
        string actual = Serializer.Serialize(value, context);
        Check(actual == expected, "safe layout independent exact wire");
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, context);
        Check(bytes.SequenceEqual(Encoding.UTF8.GetBytes(expected)) &&
              !(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF), "safe layout UTF8/no BOM");
        using var output = new MemoryStream();
        Serializer.Serialize(output, value, context);
        Check(output.CanWrite && output.ToArray().SequenceEqual(bytes), "safe layout borrowed stream bytes/leave open");
        return actual;
    }
    private static XmlDocument LayoutDocument(string wire)
    {
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        document.LoadXml(wire);
        return document;
    }
    private static IEnumerable<string> LayoutNodes(XmlNode host)
    {
        foreach (XmlNode child in host.ChildNodes)
        {
            yield return child.NodeType + ":" + child.Name + ":" + child.Value;
            foreach (string nested in LayoutNodes(child)) yield return nested;
        }
    }
    private sealed class LayoutPayloadConverter(XmlSerializerOptions expectedOptions) : XmlConverter<PackageLayoutPayload>
    {
        public override PackageLayoutPayload? Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(CoreXmlWriter writer, PackageLayoutPayload value, XmlSerializerOptions options)
        {
            Check(writer.Settings is { Indent: false } && ReferenceEquals(options, expectedOptions), "actual owned writer/settings/options");
            if (value.Space is not null) writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", value.Space);
            switch (value.Value)
            {
                case "child": writer.WriteStartElement("child"); writer.WriteEndElement(); writer.WriteString("tail"); break;
                case "text": writer.WriteString("head"); writer.WriteStartElement("child"); writer.WriteEndElement(); break;
                case "space": writer.WriteWhitespace(" \t"); break;
                case "cdata": writer.WriteCData("<&😀"); break;
                case "misc": writer.WriteComment("note"); writer.WriteProcessingInstruction("probe", "value"); writer.WriteStartElement("child"); writer.WriteEndElement(); break;
                case "raw": writer.WriteRaw("<raw xml:space=\"default\"><leaf /></raw>tail"); break;
                default: throw new InvalidOperationException("Unexpected finite payload");
            }
        }
    }
    private sealed class PackageKeyPolicy : XmlNamingPolicy
    { public int Calls; public override string ConvertName(string name) { Calls++; return "key:" + name; } }
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
    private static void Values(object? value) => Check(value is Record { Id: 11, Later: 17, Name: "tea & coffee 😀" }, "actual read values");
    private static void Trace(params string[] expected)
    { Check(Record.Events.SequenceEqual(expected), "callback order/values"); Record.Events.Clear(); }
    private static void Reject<T>(Action action, string reason) where T : Exception
    {
        try { action(); }
        catch (T error) when (error.GetType() == typeof(T))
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

[XmlRoot("layout")]
public class PackageLayoutRecord
{
    [XmlAttribute("space", Namespace = "http://www.w3.org/XML/1998/namespace")] [XmlPropertyOrder(-2)] public string? Space { get; set; }
    [XmlAttribute("stamp")] [XmlPropertyOrder(-1)] public string? Stamp { get; set; }
    [XmlElement("payload")] [XmlPropertyOrder(0)] public PackageLayoutPayload Payload { get; set; } = new();
    [XmlElement("after")] [XmlPropertyOrder(1)] public string After { get; set; } = "done";
}
[XmlRoot("payload")]
public class PackageLayoutPayload
{
    [XmlAttribute("space", Namespace = "http://www.w3.org/XML/1998/namespace")] public string? Space { get; set; }
    [XmlElement("value")] public string Value { get; set; } = "leaf";
}
[XmlSourceGenerationOptions(WriteIndented = true)]
[XmlSerializable(typeof(PackageLayoutRecord))]
public partial class PackageLayoutDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, WriteIndented = true)]
[XmlSerializable(typeof(PackageLayoutRecord))]
public partial class PackageLayoutMetadataContext : XmlSerializerContext;

[XmlSourceGenerationOptions(WriteIndented = true, IndentCharacter = '\t', IndentSize = 1, NewLine = "\r\n")]
[XmlSerializable(typeof(PackageLayoutRecord))]
public partial class PackageFormatDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, WriteIndented = true, IndentCharacter = '\t', IndentSize = 1, NewLine = "\r\n")]
[XmlSerializable(typeof(PackageLayoutRecord))]
public partial class PackageFormatMetadataContext : XmlSerializerContext;

public static partial class Program
{
    private static void RejectFourthEditionDtd(string wire, PackageContext context)
    {
        Check(context.Options.XmlEdition == Xml10Edition.Fourth && context.Options.IsReadOnly &&
              ReferenceEquals(context, context.Options.TypeInfoResolver) &&
              ReferenceEquals(context.RecordInfo, PackageContext.Default.RecordInfo), "copied Fourth edition context identity/freeze");
        int before = Record.Constructed;
        var priorEvents = Record.Events.ToArray();
        try
        {
            Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e 'x'>]>" + wire, context);
            throw new InvalidOperationException("Expected Fourth edition DTD rejection");
        }
        catch (XmlProcessingException error)
        {
            Check(error.GetType() == typeof(XmlProcessingException) && error.LineNumber == 1 && error.LinePosition == 10 &&
                  error.Message == new XmlProcessingException("DTD processing is prohibited.", null, 1, 10).Message &&
                  error.InnerException is XmlProcessingException cause &&
                  cause.GetType().FullName == "System.Text.Xml.Internal.Reader.ParserFailure" &&
                  cause.LineNumber == 1 && cause.LinePosition == 10 && cause.Message == error.Message,
                  "exact owned Fourth edition DTD rejection and preserved cause");
        }
        Check(Record.Constructed == before && Record.Events.SequenceEqual(priorEvents), "Fourth edition DTD denial precedes factory/model hooks");
    }
}
