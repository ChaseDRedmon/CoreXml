using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Xml;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DictionaryKeyPolicyTests
{
    [Test]
    public void Public_contract_defaults_freezes_copies_and_queries_without_executing_policy()
    {
        var options = new XmlSerializerOptions();
        options.DictionaryKeyPolicy.ShouldBeNull();
        var type = typeof(XmlNamingPolicy);
        (type.IsPublic && type.IsAbstract && !type.IsSealed).ShouldBeTrue();
        type.BaseType.ShouldBe(typeof(object));
        var constructor = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).ShouldHaveSingleItem();
        constructor.IsFamily.ShouldBeTrue(); constructor.GetParameters().ShouldBeEmpty();
        var method = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).ShouldHaveSingleItem();
        method.Name.ShouldBe("ConvertName"); method.IsAbstract.ShouldBeTrue(); method.ReturnType.ShouldBe(typeof(string));
        var parameter = method.GetParameters().ShouldHaveSingleItem();
        parameter.Name.ShouldBe("name"); parameter.ParameterType.ShouldBe(typeof(string));
        parameter.IsOptional.ShouldBeFalse(); parameter.HasDefaultValue.ShouldBeFalse();
        var nullable = new NullabilityInfoContext();
        nullable.Create(parameter).ReadState.ShouldBe(NullabilityState.NotNull);
        nullable.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.NotNull);
        var property = typeof(XmlSerializerOptions).GetProperty(nameof(XmlSerializerOptions.DictionaryKeyPolicy))!;
        property.PropertyType.ShouldBe(typeof(XmlNamingPolicy));
        (property.GetMethod!.IsPublic && property.SetMethod!.IsPublic).ShouldBeTrue();
        nullable.Create(property).ReadState.ShouldBe(NullabilityState.Nullable);
        nullable.Create(property).WriteState.ShouldBe(NullabilityState.Nullable);
        var staticProperties = type.GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(p => p.Name is not (nameof(XmlNamingPolicy.PascalCase) or nameof(XmlNamingPolicy.KebabCaseLower) or nameof(XmlNamingPolicy.KebabCaseUpper) or nameof(XmlNamingPolicy.SnakeCaseLower) or nameof(XmlNamingPolicy.SnakeCaseUpper))).ToArray();
        staticProperties.Any(p => !string.Equals(p.Name, nameof(XmlNamingPolicy.CamelCase), StringComparison.Ordinal)).ShouldBeFalse();
        staticProperties.ShouldHaveSingleItem().Name.ShouldBe(nameof(XmlNamingPolicy.CamelCase));
        method.GetCustomAttributes().Any(a => a is System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute or System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute).ShouldBeFalse();
        XmlSerializerOptions.Default.DictionaryKeyPolicy.ShouldBeNull();
        var policy = new DelegatePolicy(s => s);
        options.DictionaryKeyPolicy = policy;
        var copy = new XmlSerializerOptions(options);
        copy.DictionaryKeyPolicy.ShouldBeSameAs(policy);
        copy.IsReadOnly.ShouldBeFalse();
        copy.DictionaryKeyPolicy = null;
        options.DictionaryKeyPolicy.ShouldBeSameAs(policy);
        policy.Calls.ShouldBe(0);
        var used = Options(policy); _ = Serializer.Serialize("no dictionary", used);
        used.IsReadOnly.ShouldBeTrue(); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => used.DictionaryKeyPolicy = null);
        _ = options.GetTypeInfo(typeof(Dictionary<string, string>));
        policy.Calls.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.DictionaryKeyPolicy = null);
        policy.Calls.ShouldBe(0);
    }

    [Test]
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
        NUnit.Framework.Assert.That(calls, Is.EqualTo(new[] { "first", "a", "b", "second", "a" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        policy.Calls.ShouldBe(5);
        xml.ShouldContain("key=\"p-first\"",Shouldly.Case.Sensitive); xml.ShouldContain("key=\"p-a\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("key=\"p-second\"",Shouldly.Case.Sensitive); System.Xml.Linq.XDocument.Parse(xml).Descendants("Entry").Count(e => string.Equals((string?)e.Attribute("key"), "p-a", StringComparison.Ordinal)).ShouldBe(2);
    }

    [Test]
    public void Policy_is_write_only_literal_read_and_is_applied_again_on_repeated_write()
    {
        var policy = new DelegatePolicy(s => "x" + s);
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        var value = new Dictionary<string, string?>(StringComparer.Ordinal) { ["key"] = "v" };
        string first = Serializer.Serialize(value, options);
        (Serializer.Deserialize<Dictionary<string, string?>>(first, options)!).ShouldHaveSingleItem().Key.ShouldBe("xkey");
        string repeated = Serializer.Serialize(Serializer.Deserialize<Dictionary<string, string?>>(first, options)!, options);
        repeated.ShouldContain("key=\"xxkey\"",Shouldly.Case.Sensitive);
        policy.Calls.ShouldBe(2);
    }

    [Test]
    public void Null_empty_non_dictionary_and_dictionary_converter_bypass_policy_but_child_converter_does_not()
    {
        var policy = new DelegatePolicy(s => s.ToUpperInvariant());
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        Serializer.Serialize<Dictionary<string, string?>?>(null, options).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal), options).ShouldContain("<Dictionary",Shouldly.Case.Sensitive);
        _ = Serializer.Serialize("plain", options);
        policy.Calls.ShouldBe(0);

        var opaque = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        opaque.Converters.Add(new DictionaryConverter());
        Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["key"] = "v" }, opaque).ShouldContain("opaque",Shouldly.Case.Sensitive);
        policy.Calls.ShouldBe(0);

        var child = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        child.Converters.Add(new StringConverter());
        _ = Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["key"] = "v" }, child);
        policy.Calls.ShouldBe(1);
    }

    [Test]
    public void Attribute_values_allow_empty_unicode_and_markup_and_roundtrip_as_literals()
    {
        var policy = new DelegatePolicy(s => s switch { "empty" => "", "markup" => "a&<\"", "unicode" => "Δ😀", _ => "1 key:xsi:nil\r\n\t" });
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        var value = new Dictionary<string, string?>(StringComparer.Ordinal) { ["empty"] = "1", ["markup"] = "2", ["unicode"] = "3", ["not-name"] = "4" };
        string xml = Serializer.Serialize(value, options);
        xml.ShouldContain("key=\"\"",Shouldly.Case.Sensitive); xml.ShouldContain("a&amp;&lt;&quot;",Shouldly.Case.Sensitive); xml.ShouldContain("Δ😀",Shouldly.Case.Sensitive);
        var read = Serializer.Deserialize<Dictionary<string, string?>>(xml, options)!;
        NUnit.Framework.Assert.That(read.Keys, Is.EqualTo(new[] { "", "a&<\"", "Δ😀", "1 key:xsi:nil\r\n\t" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        policy.Calls.ShouldBe(4);
    }

    [Test]
    public void Null_return_throw_and_collision_fail_before_second_entry_child_with_prior_effects_retained()
    {
        var nullPolicy = new DelegatePolicy(_ => null!);
        var nullError = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["a"] = "v" }, Options(nullPolicy)));
        nullError.Message.ShouldBe("The dictionary key naming policy returned null.");

        var failure = new ApplicationException("policy sentinel");
        var throwing = new DelegatePolicy(s => string.Equals(s, "b", StringComparison.Ordinal) ? throw failure : s);
        using var output = new MemoryStream();
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => Serializer.Serialize(output,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["a"] = "v", ["b"] = "w" }, Options(throwing))).ShouldBeSameAs(failure);
        output.CanWrite.ShouldBeTrue(); System.Text.Encoding.UTF8.GetString(output.ToArray()).ShouldContain("key=\"a\"",Shouldly.Case.Sensitive);
        throwing.Seen.ShouldBe(new[] { "a", "b" });

        var collision = new DelegatePolicy(_ => "same");
        var error = ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Serialize(
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["a"] = "first", ["b"] = "second" }, Options(collision)));
        error.Message.ShouldBe("Dictionary key naming policy produced duplicate key 'same'.");
        collision.Seen.ShouldBe(new[] { "a", "b" });
    }

    [Test]
    public void Collisions_are_ordinal_independent_of_property_name_case_and_unicode_normalization()
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, DictionaryKeyPolicy = new DelegatePolicy(s => s) };
        var value = new Dictionary<string, string?>(StringComparer.Ordinal) { ["A"] = "1", ["a"] = "2", ["é"] = "3", ["e\u0301"] = "4" };
        string xml = Serializer.Serialize(value, options);
        var read = Serializer.Deserialize<Dictionary<string, string?>>(xml, options)!;
        read.Keys.ShouldBe(value.Keys); read.Values.ShouldBe(value.Values);
        var collision = new XmlSerializerOptions { DictionaryKeyPolicy = new DelegatePolicy(s => s.ToLowerInvariant()) };
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["A"] = "1", ["a"] = "2" }, collision));
    }

    [Test]
    public void Entry_depth_precedes_policy_and_value_depth_follows_policy()
    {
        var policy = new DelegatePolicy(s => s);
        var options = new XmlSerializerOptions { MaxDepth = 1, DictionaryKeyPolicy = policy };
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["key"] = "value" }, options));
        policy.Calls.ShouldBe(0);
        options = new XmlSerializerOptions { MaxDepth = 2, DictionaryKeyPolicy = policy };
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["key"] = "value" }, options));
        policy.Calls.ShouldBe(1);
    }

    [Test]
    public void Generated_context_supplied_options_and_shared_metadata_use_actual_policy()
    {
        var first = new XmlSerializerOptions { DictionaryKeyPolicy = new DelegatePolicy(s => "one-" + s) };
        var second = new XmlSerializerOptions { DictionaryKeyPolicy = new DelegatePolicy(s => "two-" + s) };
        var a = new TestContext(first); var b = new TestContext(second);
        var value = new Record { Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["key"] = new() { Name = "child" } } };
        string x = Serializer.Serialize(value, first, a.Record);
        string y = Serializer.Serialize(value, second, a.Record);
        x.ShouldContain("key=\"one-key\"",Shouldly.Case.Sensitive); y.ShouldContain("key=\"two-key\"",Shouldly.Case.Sensitive);
        b.Record.ShouldBeSameAs(a.Record);
    }

    [Test]
    public void Safely_published_options_support_parallel_use_with_thread_safe_policy()
    {
        var policy = new DelegatePolicy(s => s, concurrent: true);
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
        options.MakeReadOnly();
        Parallel.For(0, 32, i => Serializer.Serialize(
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["k" + i] = "v" }, options).ShouldContain("key=\"k" + i + "\"",Shouldly.Case.Sensitive));
        policy.Calls.ShouldBe(32);
    }

    [Test]
    public void Null_policy_preserves_legacy_bad_enumerator_key_cast_after_entry_start()
    {
        var dictionary = new TrackedDictionary { Entries = [new DictionaryEntry(7, 1)] };
        using var actual = new MemoryStream(); using var native = new MemoryStream();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidCastException>(() => Serializer.Serialize(actual, dictionary));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidCastException>(() =>
        {
            using var writer = XmlWriter.Create(native, new XmlWriterSettings { Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true, CloseOutput = false });
            writer.WriteStartElement(nameof(TrackedDictionary)); writer.WriteStartElement("Entry", "");
            writer.WriteAttributeString("key", (string)dictionary.Entries[0].Key);
        });
        actual.ToArray().ShouldBe(native.ToArray()); Encoding.UTF8.GetString(actual.ToArray()).ShouldContain("<Entry",Shouldly.Case.Sensitive);
        dictionary.Disposals.ShouldBe(1); actual.CanWrite.ShouldBeTrue();
        var policy = new DelegatePolicy(s => s);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidCastException>(() => Serializer.Serialize(dictionary, Options(policy)));
        dictionary.Entries = [new DictionaryEntry(null!, 1)];
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Serializer.Serialize(dictionary, Options(policy))).ParamName.ShouldBe("key");
        policy.Calls.ShouldBe(0);
        Serializer.Serialize(dictionary).ShouldContain("key=\"\"",Shouldly.Case.Sensitive);
    }

    [Test]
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
            else if (string.Equals(mode, "collision", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(output, dictionary, options)).Message.ShouldBe("Dictionary key naming policy produced duplicate key 'same'.");
            else if (string.Equals(mode, "null", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(output, dictionary, options)).Message.ShouldBe("The dictionary key naming policy returned null.");
            else ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => Serializer.Serialize(output, dictionary, options)).ShouldBeSameAs(sentinel);
            dictionary.Enumerations.ShouldBe(1); dictionary.Disposals.ShouldBe(1); output.CanWrite.ShouldBeTrue();
            policy.Calls.ShouldBe(string.Equals(mode, "current", StringComparison.Ordinal) ? 0 : mode is "child" or "move" ? 1 : 2);
            child.Writes.ShouldBe(string.Equals(mode, "current", StringComparison.Ordinal) ? 0 : mode is "success" or "dispose" ? 2 : 1);
            if (string.Equals(mode, "collision", StringComparison.Ordinal)) Encoding.UTF8.GetString(output.ToArray()).ShouldNotContain(">2<",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void Native_character_checks_apply_to_policy_results_without_name_restrictions()
    {
        foreach (string invalid in new[] { "\u0001", "\ud800" })
        {
            using var output = new MemoryStream(); using var native = new MemoryStream();
            var policy = new DelegatePolicy(_ => invalid);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Serializer.Serialize(output, new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }, Options(policy)));
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            {
                using var writer = XmlWriter.Create(native, new XmlWriterSettings { CheckCharacters = true, CloseOutput = false });
                writer.WriteStartElement("r"); writer.WriteAttributeString("key", invalid);
            });
            policy.Calls.ShouldBe(1); output.CanWrite.ShouldBeTrue();
        }
    }

    [Test]
    public void Literal_read_security_structure_and_duplicate_child_timing_do_not_call_policy()
    {
        var policy = new DelegatePolicy(_ => throw new ApplicationException("not on read"));
        var options = Options(policy); var child = new CountingIntConverter(); options.Converters.Add(child);
        const string duplicate = "<Dictionary><Entry key='a'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry></Dictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(duplicate, options));
        child.Reads.ShouldBe(1); // Duplicate Entry is rejected before its Value converter runs.
        foreach (string xml in new[] { "<Dictionary><Entry><Value>1</Value></Entry></Dictionary>", "<Dictionary><Entry key='a'><Wrong>1</Wrong></Entry></Dictionary>", "<Dictionary><Entry key='a'><Value>1</Value><Value>2</Value></Entry></Dictionary>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(xml, options));
        const string entity = "<!DOCTYPE Dictionary [<!ENTITY k 'xy'>]><Dictionary><Entry key='&k;'><Value>1</Value></Entry></Dictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(entity, Options(policy)));
        var allowed = Options(policy); allowed.AllowDtd = true; allowed.MaxCharactersFromEntities = 2;
        (Serializer.Deserialize<Dictionary<string, int>>(entity, allowed)!).ShouldHaveSingleItem().Key.ShouldBe("xy");
        var limited = Options(policy); limited.AllowDtd = true; limited.MaxCharactersFromEntities = 1;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(entity, limited));
        var external = Options(policy); external.AllowDtd = true;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>("<!DOCTYPE Dictionary SYSTEM 'file:///must-not-read-key-policy'><Dictionary/>", external));
        policy.Calls.ShouldBe(0);
    }

    [Test]
    public void Manual_typed_and_base_definitions_keep_actual_options_and_do_not_own_policy()
    {
        var info = new XmlTypeInfo<Dictionary<string, int>>("map", () => new(StringComparer.Ordinal), []);
        var value = new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 };
        var first = Options(new DelegatePolicy(s => "one-" + s)); var second = Options(new DelegatePolicy(s => "two-" + s));
        string a = Serializer.Serialize(value, first, info);
        string b = Serializer.Serialize((object)value, second, (XmlTypeInfo)info);
        a.ShouldContain("<map>",Shouldly.Case.Sensitive); a.ShouldContain("key=\"one-a\"",Shouldly.Case.Sensitive); b.ShouldContain("key=\"two-a\"",Shouldly.Case.Sensitive);
        (Serializer.Deserialize(a.AsSpan(), first, info)!).ShouldHaveSingleItem().Key.ShouldBe("one-a");
        var read = (Dictionary<string, int>)Serializer.Deserialize(b, second, (XmlTypeInfo)info)!;
        read.ShouldHaveSingleItem().Key.ShouldBe("two-a");
        info.RootName.Name.ShouldBe("map"); info.Properties.ShouldBeEmpty();
    }

    [Test]
    public void Reflection_generated_context_external_options_and_warm_definitions_agree()
    {
        var value = new Record { Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["key"] = new() { Name = "child" } } };
        var context = new TestContext(Options(new DelegatePolicy(s => "mapped-" + s)));
        var reflection = Options(new DelegatePolicy(s => "mapped-" + s));
        var external = Options(new DelegatePolicy(s => "mapped-" + s)); external.TypeInfoResolver = context;
        external.GetTypeInfo(typeof(Record)).ShouldBeSameAs(context.Record); external.GetTypeInfo(typeof(Record)).ShouldBeSameAs(context.Record);
        string xml = Serializer.Serialize(value, reflection);
        Serializer.Serialize(value, context).ShouldBe(xml); Serializer.Serialize(value, external).ShouldBe(xml);
        Serializer.Serialize(value, external, context.Record).ShouldBe(xml);
        Serializer.Deserialize<Record>(xml, context)!.Map["mapped-key"].Name.ShouldBe("child");
        value.Map.ShouldHaveSingleItem().Key.ShouldBe("key");
    }

    [Test]
    public void Copy_of_frozen_options_shares_only_configuration_collaborator_not_guards_or_caches()
    {
        var policy = new DelegatePolicy(s => s); var source = Options(policy); source.MakeReadOnly();
        var copy = new XmlSerializerOptions(source); copy.DictionaryKeyPolicy.ShouldBeSameAs(policy); copy.IsReadOnly.ShouldBeFalse();
        var sourceInfo = source.GetTypeInfo(typeof(Record)); var copyInfo = copy.GetTypeInfo(typeof(Record));
        copyInfo.ShouldNotBeSameAs(sourceInfo); policy.Calls.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => copy.DictionaryKeyPolicy = null);
        var mutable = new XmlSerializerOptions(source); mutable.DictionaryKeyPolicy = null;
        source.DictionaryKeyPolicy.ShouldBeSameAs(policy); mutable.DictionaryKeyPolicy.ShouldBeNull();
    }

    [Test]
    public void Traversal_cycle_failure_and_unsupported_nonstring_keys_keep_existing_boundaries()
    {
        var policy = new DelegatePolicy(s => s); var options = Options(policy);
        var cycle = new Dictionary<string, object?>(StringComparer.Ordinal); cycle["cycle"] = cycle;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(cycle, options)).Message.ShouldBe("A reference cycle was detected.");
        policy.Calls.ShouldBe(1);
        Serializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal) { ["safe"] = null }, options).ShouldContain("key=\"safe\"",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new Dictionary<int, string>(), options)).Message.ShouldBe("XML dictionary keys must be strings.");
        policy.Calls.ShouldBe(2);
    }

    [Test]
    public void Current_write_transport_and_acquisition_routes_share_one_dictionary_engine()
    {
        var policy = new DelegatePolicy(s => "p-" + s); var options = Options(policy); var context = new TestContext(options);
        var value = new Dictionary<string, int>(StringComparer.Ordinal) { ["key"] = 1 }; var type = typeof(Dictionary<string, int>);
        var info = new XmlTypeInfo<Dictionary<string, int>>("Dictionary", () => new(StringComparer.Ordinal), []);
        string Capture(Action<Stream> write) { using var stream = new MemoryStream(); write(stream); stream.CanWrite.ShouldBeTrue(); return Encoding.UTF8.GetString(stream.ToArray()); }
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
        foreach (var write in writes) write().ShouldBe("<Dictionary><Entry key=\"p-key\"><Value>1</Value></Entry></Dictionary>");
        policy.Calls.ShouldBe(18); value.ShouldHaveSingleItem().Key.ShouldBe("key");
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
