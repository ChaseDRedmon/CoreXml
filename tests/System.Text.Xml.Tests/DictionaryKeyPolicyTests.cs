using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Xml;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class DictionaryKeyPolicyTests
{
    [Fact]
    public void Public_contract_defaults_freezes_copies_and_queries_without_executing_policy()
    {
        var options = new XmlSerializerOptions();
        Assert.Null(options.DictionaryKeyPolicy);
        var type = typeof(XmlNamingPolicy);
        Assert.True(type.IsPublic && type.IsAbstract && !type.IsSealed);
        Assert.Equal(typeof(object), type.BaseType);
        var constructor = Assert.Single(type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        Assert.True(constructor.IsFamily); Assert.Empty(constructor.GetParameters());
        var method = Assert.Single(type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly));
        Assert.Equal("ConvertName", method.Name); Assert.True(method.IsAbstract); Assert.Equal(typeof(string), method.ReturnType);
        var parameter = Assert.Single(method.GetParameters());
        Assert.Equal("name", parameter.Name); Assert.Equal(typeof(string), parameter.ParameterType);
        Assert.False(parameter.IsOptional); Assert.False(parameter.HasDefaultValue);
        var nullable = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.NotNull, nullable.Create(parameter).ReadState);
        Assert.Equal(NullabilityState.NotNull, nullable.Create(method.ReturnParameter).ReadState);
        var property = typeof(XmlSerializerOptions).GetProperty(nameof(XmlSerializerOptions.DictionaryKeyPolicy))!;
        Assert.Equal(typeof(XmlNamingPolicy), property.PropertyType);
        Assert.True(property.GetMethod!.IsPublic && property.SetMethod!.IsPublic);
        Assert.Equal(NullabilityState.Nullable, nullable.Create(property).ReadState);
        Assert.Equal(NullabilityState.Nullable, nullable.Create(property).WriteState);
        var staticProperties = type.GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(p => p.Name is not (nameof(XmlNamingPolicy.PascalCase) or nameof(XmlNamingPolicy.KebabCaseLower) or nameof(XmlNamingPolicy.KebabCaseUpper) or nameof(XmlNamingPolicy.SnakeCaseLower) or nameof(XmlNamingPolicy.SnakeCaseUpper))).ToArray();
        Assert.DoesNotContain(staticProperties, p => !string.Equals(p.Name, nameof(XmlNamingPolicy.CamelCase), StringComparison.Ordinal));
        Assert.Equal(nameof(XmlNamingPolicy.CamelCase), Assert.Single(staticProperties).Name);
        Assert.DoesNotContain(method.GetCustomAttributes(), a => a is System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute or System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute);
        Assert.Null(XmlSerializerOptions.Default.DictionaryKeyPolicy);
        var policy = new DelegatePolicy(s => s);
        options.DictionaryKeyPolicy = policy;
        var copy = new XmlSerializerOptions(options);
        Assert.Same(policy, copy.DictionaryKeyPolicy);
        Assert.False(copy.IsReadOnly);
        copy.DictionaryKeyPolicy = null;
        Assert.Same(policy, options.DictionaryKeyPolicy);
        Assert.Equal(0, policy.Calls);
        var used = Options(policy); _ = Serializer.Serialize("no dictionary", used);
        Assert.True(used.IsReadOnly); Assert.Throws<InvalidOperationException>(() => used.DictionaryKeyPolicy = null);
        _ = options.GetTypeInfo(typeof(Dictionary<string, string>));
        Assert.Equal(0, policy.Calls);
        Assert.Throws<InvalidOperationException>(() => options.DictionaryKeyPolicy = null);
        Assert.Equal(0, policy.Calls);
    }

    [Fact]
    public void Root_nested_sibling_dictionaries_transform_once_in_enumeration_order()
    {
        var calls = new List<string>();
        var policy = new DelegatePolicy(s => { calls.Add(s); return "p-" + s; });
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        var root = new Dictionary<string, Dictionary<string, string?>>(StringComparer.Ordinal)
        {
            ["first"] = new(StringComparer.Ordinal) { ["a"] = "1", ["b"] = "2" },
            ["second"] = new(StringComparer.Ordinal) { ["a"] = "3" }
        };
        string xml = Serializer.Serialize(root, options);
        Assert.Equal(new[] { "first", "a", "b", "second", "a" }, calls, StringComparer.Ordinal);
        Assert.Equal(5, policy.Calls);
        Assert.Contains("key=\"p-first\"", xml); Assert.Contains("key=\"p-a\"", xml);
        Assert.Contains("key=\"p-second\"", xml); Assert.Equal(2, System.Xml.Linq.XDocument.Parse(xml).Descendants("Entry").Count(e => string.Equals((string?)e.Attribute("key"), "p-a", StringComparison.Ordinal)));
    }

    [Fact]
    public void Policy_is_write_only_literal_read_and_is_applied_again_on_repeated_write()
    {
        var policy = new DelegatePolicy(s => "x" + s);
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        var value = new Dictionary<string, string?>(StringComparer.Ordinal) { ["key"] = "v" };
        string first = Serializer.Serialize(value, options);
        Assert.Equal("xkey", Assert.Single(Serializer.Deserialize<Dictionary<string, string?>>(first, options)!).Key);
        string repeated = Serializer.Serialize(Serializer.Deserialize<Dictionary<string, string?>>(first, options)!, options);
        Assert.Contains("key=\"xxkey\"", repeated);
        Assert.Equal(2, policy.Calls);
    }

    [Fact]
    public void Null_empty_non_dictionary_and_dictionary_converter_bypass_policy_but_child_converter_does_not()
    {
        var policy = new DelegatePolicy(s => s.ToUpperInvariant());
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        Assert.Contains("xsi:nil=\"true\"", Serializer.Serialize<Dictionary<string, string?>?>(null, options));
        Assert.Contains("<Dictionary", Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal), options));
        _ = Serializer.Serialize("plain", options);
        Assert.Equal(0, policy.Calls);

        var opaque = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        opaque.Converters.Add(new DictionaryConverter());
        Assert.Contains("opaque", Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["key"] = "v" }, opaque));
        Assert.Equal(0, policy.Calls);

        var child = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        child.Converters.Add(new StringConverter());
        _ = Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["key"] = "v" }, child);
        Assert.Equal(1, policy.Calls);
    }

    [Fact]
    public void Attribute_values_allow_empty_unicode_and_markup_and_roundtrip_as_literals()
    {
        var policy = new DelegatePolicy(s => s switch { "empty" => "", "markup" => "a&<\"", "unicode" => "Δ😀", _ => "1 key:xsi:nil\r\n\t" });
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        var value = new Dictionary<string, string?>(StringComparer.Ordinal) { ["empty"] = "1", ["markup"] = "2", ["unicode"] = "3", ["not-name"] = "4" };
        string xml = Serializer.Serialize(value, options);
        Assert.Contains("key=\"\"", xml); Assert.Contains("a&amp;&lt;&quot;", xml); Assert.Contains("Δ😀", xml);
        var read = Serializer.Deserialize<Dictionary<string, string?>>(xml, options)!;
        Assert.Equal(new[] { "", "a&<\"", "Δ😀", "1 key:xsi:nil\r\n\t" }, read.Keys, StringComparer.Ordinal);
        Assert.Equal(4, policy.Calls);
    }

    [Fact]
    public void Null_return_throw_and_collision_fail_before_second_entry_child_with_prior_effects_retained()
    {
        var nullPolicy = new DelegatePolicy(_ => null!);
        var nullError = Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["a"] = "v" }, Options(nullPolicy)));
        Assert.Equal("The dictionary key naming policy returned null.", nullError.Message);

        var failure = new ApplicationException("policy sentinel");
        var throwing = new DelegatePolicy(s => string.Equals(s, "b", StringComparison.Ordinal) ? throw failure : s);
        using var output = new MemoryStream();
        Assert.Same(failure, Assert.Throws<ApplicationException>(() => Serializer.Serialize(output,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["a"] = "v", ["b"] = "w" }, Options(throwing))));
        Assert.True(output.CanWrite); Assert.Contains("key=\"a\"", System.Text.Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(new[] { "a", "b" }, throwing.Seen);

        var collision = new DelegatePolicy(_ => "same");
        var error = Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Serialize(
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["a"] = "first", ["b"] = "second" }, Options(collision)));
        Assert.Equal("Dictionary key naming policy produced duplicate key 'same'.", error.Message);
        Assert.Equal(new[] { "a", "b" }, collision.Seen);
    }

    [Fact]
    public void Collisions_are_ordinal_independent_of_property_name_case_and_unicode_normalization()
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, DictionaryKeyPolicy = new DelegatePolicy(s => s) };
        var value = new Dictionary<string, string?>(StringComparer.Ordinal) { ["A"] = "1", ["a"] = "2", ["é"] = "3", ["e\u0301"] = "4" };
        string xml = Serializer.Serialize(value, options);
        var read = Serializer.Deserialize<Dictionary<string, string?>>(xml, options)!;
        Assert.Equal(value.Keys, read.Keys); Assert.Equal(value.Values, read.Values);
        var collision = new XmlSerializerOptions { DictionaryKeyPolicy = new DelegatePolicy(s => s.ToLowerInvariant()) };
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["A"] = "1", ["a"] = "2" }, collision));
    }

    [Fact]
    public void Entry_depth_precedes_policy_and_value_depth_follows_policy()
    {
        var policy = new DelegatePolicy(s => s);
        var options = new XmlSerializerOptions { MaxDepth = 1, DictionaryKeyPolicy = policy };
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["key"] = "value" }, options));
        Assert.Equal(0, policy.Calls);
        options = new XmlSerializerOptions { MaxDepth = 2, DictionaryKeyPolicy = policy };
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["key"] = "value" }, options));
        Assert.Equal(1, policy.Calls);
    }

    [Fact]
    public void Generated_context_supplied_options_and_shared_metadata_use_actual_policy()
    {
        var first = new XmlSerializerOptions { DictionaryKeyPolicy = new DelegatePolicy(s => "one-" + s) };
        var second = new XmlSerializerOptions { DictionaryKeyPolicy = new DelegatePolicy(s => "two-" + s) };
        var a = new TestContext(first); var b = new TestContext(second);
        var value = new Record { Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["key"] = new() { Name = "child" } } };
        string x = Serializer.Serialize(value, first, a.Record);
        string y = Serializer.Serialize(value, second, a.Record);
        Assert.Contains("key=\"one-key\"", x); Assert.Contains("key=\"two-key\"", y);
        Assert.Same(a.Record, b.Record);
    }

    [Fact]
    public void Safely_published_options_support_parallel_use_with_thread_safe_policy()
    {
        var policy = new DelegatePolicy(s => s, concurrent: true);
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        options.MakeReadOnly();
        Parallel.For(0, 32, i => Assert.Contains("key=\"k" + i + "\"", Serializer.Serialize(
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["k" + i] = "v" }, options)));
        Assert.Equal(32, policy.Calls);
    }

    [Fact]
    public void Null_policy_preserves_legacy_bad_enumerator_key_cast_after_entry_start()
    {
        var dictionary = new TrackedDictionary { Entries = [new DictionaryEntry(7, 1)] };
        using var actual = new MemoryStream(); using var native = new MemoryStream();
        Assert.Throws<InvalidCastException>(() => Serializer.Serialize(actual, dictionary));
        Assert.Throws<InvalidCastException>(() =>
        {
            using var writer = XmlWriter.Create(native, new XmlWriterSettings { Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true, CloseOutput = false });
            writer.WriteStartElement(nameof(TrackedDictionary)); writer.WriteStartElement("Entry", "");
            writer.WriteAttributeString("key", (string)dictionary.Entries[0].Key);
        });
        Assert.Equal(native.ToArray(), actual.ToArray()); Assert.Contains("<Entry", Encoding.UTF8.GetString(actual.ToArray()));
        Assert.Equal(1, dictionary.Disposals); Assert.True(actual.CanWrite);
        var policy = new DelegatePolicy(s => s);
        Assert.Throws<InvalidCastException>(() => Serializer.Serialize(dictionary, Options(policy)));
        dictionary.Entries = [new DictionaryEntry(null!, 1)];
        Assert.Equal("key", Assert.Throws<ArgumentNullException>(() => Serializer.Serialize(dictionary, Options(policy))).ParamName);
        Assert.Equal(0, policy.Calls);
        Assert.Contains("key=\"\"", Serializer.Serialize(dictionary));
    }

    [Fact]
    public void Enumerator_is_disposed_for_each_completed_or_failed_traversal_prefix()
    {
        foreach (string mode in new[] { "success", "policy", "null", "collision", "child", "move", "current", "dispose", "mask" })
        {
            var sentinel = new ApplicationException(mode);
            var dictionary = new TrackedDictionary { Entries = [new DictionaryEntry("a", 1), new DictionaryEntry("b", 2)] };
            if (string.Equals(mode, "move", StringComparison.Ordinal)) dictionary.MoveFailure = sentinel;
            if (string.Equals(mode, "current", StringComparison.Ordinal)) dictionary.CurrentFailure = sentinel;
            if (mode is "dispose" or "mask") dictionary.DisposeFailure = sentinel;
            var policy = new DelegatePolicy(s => string.Equals(s, "b", StringComparison.Ordinal) && string.Equals(mode, "null", StringComparison.Ordinal) ? null! : string.Equals(s, "b", StringComparison.Ordinal) && string.Equals(mode, "mask", StringComparison.Ordinal) ? throw new InvalidOperationException("primary") : string.Equals(s, "b", StringComparison.Ordinal) && string.Equals(mode, "policy", StringComparison.Ordinal) ? throw sentinel : string.Equals(mode, "collision", StringComparison.Ordinal) ? "same" : s);
            var options = Options(policy); var child = new CountingIntConverter(string.Equals(mode, "child", StringComparison.Ordinal) ? sentinel : null); options.Converters.Add(child);
            using var output = new MemoryStream();
            if (string.Equals(mode, "success", StringComparison.Ordinal)) Serializer.Serialize(output, dictionary, options);
            else if (string.Equals(mode, "collision", StringComparison.Ordinal)) Assert.Equal("Dictionary key naming policy produced duplicate key 'same'.", Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(output, dictionary, options)).Message);
            else if (string.Equals(mode, "null", StringComparison.Ordinal)) Assert.Equal("The dictionary key naming policy returned null.", Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(output, dictionary, options)).Message);
            else Assert.Same(sentinel, Assert.Throws<ApplicationException>(() => Serializer.Serialize(output, dictionary, options)));
            Assert.Equal(1, dictionary.Enumerations); Assert.Equal(1, dictionary.Disposals); Assert.True(output.CanWrite);
            Assert.Equal(string.Equals(mode, "current", StringComparison.Ordinal) ? 0 : mode is "child" or "move" ? 1 : 2, policy.Calls);
            Assert.Equal(string.Equals(mode, "current", StringComparison.Ordinal) ? 0 : mode is "success" or "dispose" ? 2 : 1, child.Writes);
            if (string.Equals(mode, "collision", StringComparison.Ordinal)) Assert.DoesNotContain(">2<", Encoding.UTF8.GetString(output.ToArray()));
        }
    }

    [Fact]
    public void Native_character_checks_apply_to_policy_results_without_name_restrictions()
    {
        foreach (string invalid in new[] { "\u0001", "\ud800" })
        {
            using var output = new MemoryStream(); using var native = new MemoryStream();
            var policy = new DelegatePolicy(_ => invalid);
            Assert.Throws<ArgumentException>(() => Serializer.Serialize(output, new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }, Options(policy)));
            Assert.Throws<ArgumentException>(() =>
            {
                using var writer = XmlWriter.Create(native, new XmlWriterSettings { CheckCharacters = true, CloseOutput = false });
                writer.WriteStartElement("r"); writer.WriteAttributeString("key", invalid);
            });
            Assert.Equal(1, policy.Calls); Assert.True(output.CanWrite);
        }
    }

    [Fact]
    public void Literal_read_security_structure_and_duplicate_child_timing_do_not_call_policy()
    {
        var policy = new DelegatePolicy(_ => throw new ApplicationException("not on read"));
        var options = Options(policy); var child = new CountingIntConverter(); options.Converters.Add(child);
        const string duplicate = "<Dictionary><Entry key='a'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry></Dictionary>";
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(duplicate, options));
        Assert.Equal(1, child.Reads); // Duplicate Entry is rejected before its Value converter runs.
        foreach (string xml in new[] { "<Dictionary><Entry><Value>1</Value></Entry></Dictionary>", "<Dictionary><Entry key='a'><Wrong>1</Wrong></Entry></Dictionary>", "<Dictionary><Entry key='a'><Value>1</Value><Value>2</Value></Entry></Dictionary>" })
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(xml, options));
        const string entity = "<!DOCTYPE Dictionary [<!ENTITY k 'xy'>]><Dictionary><Entry key='&k;'><Value>1</Value></Entry></Dictionary>";
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(entity, Options(policy)));
        var allowed = Options(policy); allowed.AllowDtd = true; allowed.MaxCharactersFromEntities = 2;
        Assert.Equal("xy", Assert.Single(Serializer.Deserialize<Dictionary<string, int>>(entity, allowed)!).Key);
        var limited = Options(policy); limited.AllowDtd = true; limited.MaxCharactersFromEntities = 1;
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(entity, limited));
        var external = Options(policy); external.AllowDtd = true;
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>("<!DOCTYPE Dictionary SYSTEM 'file:///must-not-read-key-policy'><Dictionary/>", external));
        Assert.Equal(0, policy.Calls);
    }

    [Fact]
    public void Manual_typed_and_base_definitions_keep_actual_options_and_do_not_own_policy()
    {
        var info = new XmlTypeInfo<Dictionary<string, int>>("map", () => new(StringComparer.Ordinal), []);
        var value = new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 };
        var first = Options(new DelegatePolicy(s => "one-" + s)); var second = Options(new DelegatePolicy(s => "two-" + s));
        string a = Serializer.Serialize(value, first, info);
        string b = Serializer.Serialize((object)value, second, (XmlTypeInfo)info);
        Assert.Contains("<map>", a); Assert.Contains("key=\"one-a\"", a); Assert.Contains("key=\"two-a\"", b);
        Assert.Equal("one-a", Assert.Single(Serializer.Deserialize(a.AsSpan(), first, info)!).Key);
        var read = (Dictionary<string, int>)Serializer.Deserialize(b, second, (XmlTypeInfo)info)!;
        Assert.Equal("two-a", Assert.Single(read).Key);
        Assert.Equal("map", info.RootName.Name); Assert.Empty(info.Properties);
    }

    [Fact]
    public void Reflection_generated_context_external_options_and_warm_definitions_agree()
    {
        var value = new Record { Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["key"] = new() { Name = "child" } } };
        var context = new TestContext(Options(new DelegatePolicy(s => "mapped-" + s)));
        var reflection = Options(new DelegatePolicy(s => "mapped-" + s));
        var external = Options(new DelegatePolicy(s => "mapped-" + s)); external.TypeInfoResolver = context;
        Assert.Same(context.Record, external.GetTypeInfo(typeof(Record))); Assert.Same(context.Record, external.GetTypeInfo(typeof(Record)));
        string xml = Serializer.Serialize(value, reflection);
        Assert.Equal(xml, Serializer.Serialize(value, context)); Assert.Equal(xml, Serializer.Serialize(value, external));
        Assert.Equal(xml, Serializer.Serialize(value, external, context.Record));
        Assert.Equal("child", Serializer.Deserialize<Record>(xml, context)!.Map["mapped-key"].Name);
        Assert.Equal("key", Assert.Single(value.Map).Key);
    }

    [Fact]
    public void Copy_of_frozen_options_shares_only_configuration_collaborator_not_guards_or_caches()
    {
        var policy = new DelegatePolicy(s => s); var source = Options(policy); source.MakeReadOnly();
        var copy = new XmlSerializerOptions(source); Assert.Same(policy, copy.DictionaryKeyPolicy); Assert.False(copy.IsReadOnly);
        var sourceInfo = source.GetTypeInfo(typeof(Record)); var copyInfo = copy.GetTypeInfo(typeof(Record));
        Assert.NotSame(sourceInfo, copyInfo); Assert.Equal(0, policy.Calls);
        Assert.Throws<InvalidOperationException>(() => copy.DictionaryKeyPolicy = null);
        var mutable = new XmlSerializerOptions(source); mutable.DictionaryKeyPolicy = null;
        Assert.Same(policy, source.DictionaryKeyPolicy); Assert.Null(mutable.DictionaryKeyPolicy);
    }

    [Fact]
    public void Traversal_cycle_failure_and_unsupported_nonstring_keys_keep_existing_boundaries()
    {
        var policy = new DelegatePolicy(s => s); var options = Options(policy);
        var cycle = new Dictionary<string, object?>(StringComparer.Ordinal); cycle["cycle"] = cycle;
        Assert.Equal("A reference cycle was detected.", Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(cycle, options)).Message);
        Assert.Equal(1, policy.Calls);
        Assert.Contains("key=\"safe\"", Serializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal) { ["safe"] = null }, options));
        Assert.Equal("XML dictionary keys must be strings.", Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new Dictionary<int, string>(), options)).Message);
        Assert.Equal(2, policy.Calls);
    }

    [Fact]
    public void Current_write_transport_and_acquisition_routes_share_one_dictionary_engine()
    {
        var policy = new DelegatePolicy(s => "p-" + s); var options = Options(policy); var context = new TestContext(options);
        var value = new Dictionary<string, int>(StringComparer.Ordinal) { ["key"] = 1 }; var type = typeof(Dictionary<string, int>);
        var info = new XmlTypeInfo<Dictionary<string, int>>("Dictionary", () => new(StringComparer.Ordinal), []);
        string Capture(Action<Stream> write) { using var stream = new MemoryStream(); write(stream); Assert.True(stream.CanWrite); return Encoding.UTF8.GetString(stream.ToArray()); }
        Func<string>[] writes = [
            () => Serializer.Serialize(value, options), () => Serializer.Serialize((object)value, type, options),
            () => Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(value, options)), () => Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes((object)value, type, options)),
            () => Capture(s => Serializer.Serialize(s, value, options)), () => Capture(s => Serializer.Serialize(s, (object)value, type, options)),
            () => Serializer.Serialize(value, context), () => Serializer.Serialize((object)value, type, context),
            () => Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(value, context)), () => Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes((object)value, type, context)),
            () => Capture(s => Serializer.Serialize(s, value, context)), () => Capture(s => Serializer.Serialize(s, (object)value, type, context)),
            () => Serializer.Serialize(value, options, info), () => Serializer.Serialize((object)value, options, (XmlTypeInfo)info),
            () => Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(value, options, info)), () => Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes((object)value, options, (XmlTypeInfo)info)),
            () => Capture(s => Serializer.Serialize(s, value, options, info)), () => Capture(s => Serializer.Serialize(s, (object)value, options, (XmlTypeInfo)info))
        ];
        foreach (var write in writes) Assert.Equal("<Dictionary><Entry key=\"p-key\"><Value>1</Value></Entry></Dictionary>", write());
        Assert.Equal(18, policy.Calls); Assert.Equal("key", Assert.Single(value).Key);
    }

    private static XmlSerializerOptions Options(XmlNamingPolicy policy) => new() { DictionaryKeyPolicy = policy };

    private sealed class CountingIntConverter(Exception? failure = null) : XmlConverter<int>
    {
        public int Writes, Reads;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options)
        {
            Writes++; if (failure is not null) throw failure; writer.WriteString(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private sealed class TrackedDictionary : Dictionary<string, int>, IDictionary
    {
        public DictionaryEntry[] Entries = [];
        public int Enumerations, Disposals;
        public Exception? MoveFailure, CurrentFailure, DisposeFailure;
        public TrackedDictionary() { }
        IDictionaryEnumerator IDictionary.GetEnumerator() { Enumerations++; return new Cursor(this); }
        private sealed class Cursor(TrackedDictionary owner) : IDictionaryEnumerator, IDisposable
        {
            private int _index = -1;
            public DictionaryEntry Entry => owner.Entries[_index];
            public object Key => Entry.Key;
            public object? Value => Entry.Value;
            public object Current => owner.CurrentFailure is { } e ? throw e : Entry;
            public bool MoveNext() { if (_index == 0 && owner.MoveFailure is { } e) throw e; return ++_index < owner.Entries.Length; }
            public void Reset() => throw new NotSupportedException();
            public void Dispose() { owner.Disposals++; if (owner.DisposeFailure is { } e) throw e; }
        }
    }

    private sealed class DelegatePolicy(Func<string, string> convert, bool concurrent = false) : XmlNamingPolicy
    {
        private readonly ConcurrentQueue<string> _threadSafeSeen = new();
        private readonly List<string> _seen = [];
        public IReadOnlyList<string> Seen => concurrent ? _threadSafeSeen.ToArray() : _seen;
        public int Calls => concurrent ? _threadSafeSeen.Count : _seen.Count;
        public override string ConvertName(string name)
        {
            if (concurrent) _threadSafeSeen.Enqueue(name); else _seen.Add(name);
            return convert(name);
        }
    }

    private sealed class DictionaryConverter : XmlConverter<Dictionary<string, string?>>
    {
        public override Dictionary<string, string?> Read(CoreXmlReader reader, XmlSerializerOptions options) => new(StringComparer.Ordinal);
        public override void Write(CoreXmlWriter writer, Dictionary<string, string?> value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }

    private sealed class StringConverter : XmlConverter<string>
    {
        public override string Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) => writer.WriteString(value);
    }
}
