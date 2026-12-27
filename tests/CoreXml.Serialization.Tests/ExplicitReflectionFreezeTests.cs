using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class ExplicitReflectionFreezeTests
{
    private const string ReadOnlyMessage = "Options are read-only after their first use.";
    private const string ReflectionWarning = "Populating an unconfigured XML type-info resolver may reflect over members removed by trimming.";
    private const string DynamicCodeWarning = "Populating an unconfigured XML type-info resolver may require runtime code generation.";

    [Test]
    public void Public_shape_and_trimming_annotations_are_exact_and_parameterless_api_is_unchanged()
    {
        var type = typeof(XmlSerializerOptions);
        var oldMethod = type.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => string.Equals(m.Name, "MakeReadOnly", StringComparison.Ordinal) && m.GetParameters().Length == 0).ShouldHaveSingleItem();
        oldMethod.ReturnType.ShouldBe(typeof(void));
        oldMethod.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
        oldMethod.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();
        var method = type.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => string.Equals(m.Name, "MakeReadOnly", StringComparison.Ordinal) && m.GetParameters().Length == 1).ShouldHaveSingleItem();
        method.ReturnType.ShouldBe(typeof(void));
        var parameter = method.GetParameters().ShouldHaveSingleItem();
        parameter.Name.ShouldBe("populateMissingResolver"); parameter.ParameterType.ShouldBe(typeof(bool));
        parameter.IsOptional.ShouldBeFalse(); parameter.HasDefaultValue.ShouldBeFalse();
        var nullable = new NullabilityInfoContext();
        nullable.Create(parameter).ReadState.ShouldBe(NullabilityState.NotNull);
        method.GetGenericArguments().ShouldBeEmpty();
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message.ShouldBe(ReflectionWarning);
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message.ShouldBe(DynamicCodeWarning);

        var options = new XmlSerializerOptions(); options.MakeReadOnly();
        options.IsReadOnly.ShouldBeTrue(); options.TypeInfoResolver.ShouldBeNull();
    }
    [TestCase(false)]
    [TestCase(true)]
    public void False_matches_parameterless_for_fresh_and_pre_frozen_null_resolver_options(bool freezeFirst)
    {
        var parameterless = new XmlSerializerOptions();
        var explicitFalse = new XmlSerializerOptions();
        if (freezeFirst) { parameterless.MakeReadOnly(); explicitFalse.MakeReadOnly(); }
        parameterless.MakeReadOnly(); explicitFalse.MakeReadOnly(false);
        explicitFalse.IsReadOnly.ShouldBe(parameterless.IsReadOnly);
        parameterless.TypeInfoResolver.ShouldBeNull(); explicitFalse.TypeInfoResolver.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => explicitFalse.MakeReadOnly(true)).Message.ShouldBe(ReadOnlyMessage);
        explicitFalse.TypeInfoResolver.ShouldBeNull();
    }

    [Test]
    public void False_freezes_existing_converter_view_and_rejects_real_mutations()
    {
        var old = new XmlSerializerOptions(); var explicitFalse = new XmlSerializerOptions();
        var oldConverter = new OffsetConverter(); var newConverter = new OffsetConverter();
        old.Converters.Add(oldConverter); explicitFalse.Converters.Add(oldConverter);
        var held = explicitFalse.Converters;
        old.MakeReadOnly(); explicitFalse.MakeReadOnly(false);
        explicitFalse.Converters.ShouldBeSameAs(held); held.ShouldHaveSingleItem(); held[0].ShouldBeSameAs(oldConverter);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => held.Add(newConverter));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => held[0] = newConverter);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => held.RemoveAt(0));
        old.Converters.ShouldHaveSingleItem(); held.ShouldHaveSingleItem(); held[0].ShouldBeSameAs(oldConverter);
    }

    [Test]
    public void True_populates_only_missing_mutable_resolver_without_discovery_and_freezes()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly(true);
        options.IsReadOnly.ShouldBeTrue(); options.TypeInfoResolver.ShouldBeSameAs(ReflectionXmlTypeInfoResolver.Instance);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.WriteIndented = true);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.Converters.Add(new OffsetConverter()));
    }

    [Test]
    public void Frozen_null_true_fails_before_installing_fallback_and_preserves_state()
    {
        var options = new XmlSerializerOptions { WriteIndented = true };
        options.MakeReadOnly();
        var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.MakeReadOnly(true));
        error.Message.ShouldBe(ReadOnlyMessage); options.IsReadOnly.ShouldBeTrue(); options.TypeInfoResolver.ShouldBeNull();
        options.WriteIndented.ShouldBeTrue(); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.AllowDtd = true);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Existing_resolver_is_retained_by_identity_without_queries(bool freezeFirst)
    {
        var resolver = new Probe(_ => throw new InvalidOperationException("must not query during freeze"));
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        if (freezeFirst) options.MakeReadOnly();
        options.MakeReadOnly(true);
        options.IsReadOnly.ShouldBeTrue(); options.TypeInfoResolver.ShouldBeSameAs(resolver); resolver.Calls.ShouldBe(0);
        if (!freezeFirst) options.MakeReadOnly(false);
        options.TypeInfoResolver.ShouldBeSameAs(resolver); resolver.Calls.ShouldBe(0);
    }

    [Test]
    public void Freeze_does_not_invoke_model_factories_or_converter_and_later_roundtrip_uses_reflection()
    {
        Model.Constructions = 0; var converter = new OffsetConverter();
        var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        options.MakeReadOnly(true);
        Model.Constructions.ShouldBe(0); converter.Reads.ShouldBe(0); converter.Writes.ShouldBe(0);
        var value = new Model { Value = 11, Label = "é🙂" }; value.Trace.Clear();
        const string wire = "<wire><Value>17</Value><Label>é🙂</Label></wire>";
        Serializer.Serialize(value, options).ShouldBe(wire);
        NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "before-write", "after-write" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var copy = Serializer.Deserialize<Model>(wire, options)!;
        copy.Value.ShouldBe(11); copy.Label.ShouldBe("é🙂");
        NUnit.Framework.Assert.That(copy.Trace, Is.EqualTo(new[] { "before-read", "after-read" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        Model.Constructions.ShouldBe(2); converter.Writes.ShouldBe(1); converter.Reads.ShouldBe(1);
    }
    [TestCase("paramless")]
    [TestCase("false")]
    [TestCase("query")]
    [TestCase("try")]
    [TestCase("reader")]
    [TestCase("scalar")]
    public void Old_or_first_use_routes_freeze_null_without_retrofitting(string route)
    {
        var options = new XmlSerializerOptions();
        switch (route)
        {
            case "paramless": options.MakeReadOnly(); break;
            case "false": options.MakeReadOnly(false); break;
            case "query": options.GetTypeInfo(typeof(Model)).ShouldBeOfType<XmlTypeInfo>(); break;
            case "try": options.TryGetTypeInfo(typeof(Model), out var found).ShouldBeTrue(); found.ShouldNotBeNull(); break;
            case "reader": using (var reader = options.CreateReader(new StringReader("<r/>"))) while (reader.Read()) { } break;
            default: Serializer.Serialize(17, typeof(int), options).ShouldBe(Serializer.Serialize(17)); break;
        }
        options.IsReadOnly.ShouldBeTrue(); options.TypeInfoResolver.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.MakeReadOnly(true)).Message.ShouldBe(ReadOnlyMessage);
        options.TypeInfoResolver.ShouldBeNull();
    }
    [TestCase("success")]
    [TestCase("miss")]
    [TestCase("wrong")]
    [TestCase("exception")]
    public void Configured_resolver_freeze_does_not_query_and_preserves_cached_result_or_failure(string state)
    {
        var info = new XmlTypeInfo(typeof(Model), "custom", () => new Model(), []);
        var failure = new InvalidOperationException("resolver sentinel");
        int calls = 0;
        var resolver = new Probe(type =>
        {
            calls++;
            return state switch
            {
                "success" => info,
                "miss" => null,
                "wrong" => new XmlTypeInfo(typeof(string), "wrong", null, []),
                _ => throw failure
            };
        });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Exception? first = null;
        if (string.Equals(state, "success", StringComparison.Ordinal)) options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info);
        else if (string.Equals(state, "miss", StringComparison.Ordinal))
        {
            first = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => options.GetTypeInfo(typeof(Model)));
            first.Message.ShouldBe($"No XML contract was supplied for '{typeof(Model)}'.");
        }
        else
        {
            first = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.GetTypeInfo(typeof(Model)));
            if (string.Equals(state, "wrong", StringComparison.Ordinal)) first.Message.ShouldBe("Resolver returned metadata for a different type.");
            else first.ShouldBeSameAs(failure);
        }
        calls.ShouldBe(1);
        options.MakeReadOnly(true); options.MakeReadOnly(false);
        options.TypeInfoResolver.ShouldBeSameAs(resolver); calls.ShouldBe(1);
        if (string.Equals(state, "success", StringComparison.Ordinal)) options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info);
        else TestRecord.Exception(() => options.GetTypeInfo(typeof(Model))).ShouldBeSameAs(first);
        calls.ShouldBe(1);
    }

    [Test]
    public void Copy_from_configured_frozen_options_is_mutable_has_fresh_cache_and_shares_resolver()
    {
        var resolverInfo = new XmlTypeInfo(typeof(Model), "copied", () => new Model(), []);
        var resolver = new Probe(_ => resolverInfo);
        var source = new XmlSerializerOptions { TypeInfoResolver = resolver };
        source.GetTypeInfo(typeof(Model)).ShouldBeSameAs(resolverInfo);
        source.MakeReadOnly(true);
        var copy = new XmlSerializerOptions(source);
        source.IsReadOnly.ShouldBeTrue(); copy.IsReadOnly.ShouldBeFalse(); copy.TypeInfoResolver.ShouldBeSameAs(resolver); resolver.Calls.ShouldBe(1);
        copy.GetTypeInfo(typeof(Model)).ShouldBeSameAs(resolverInfo);
        copy.GetTypeInfo(typeof(Model)).ShouldBeSameAs(resolverInfo);
        resolver.Calls.ShouldBe(2); source.GetTypeInfo(typeof(Model)).ShouldBeSameAs(resolverInfo);
        resolver.Calls.ShouldBe(2); source.MakeReadOnly(true);
        copy.IsReadOnly.ShouldBeTrue(); copy.MakeReadOnly(false); copy.MakeReadOnly(true);
        resolver.Calls.ShouldBe(2);
    }

    [Test]
    public void Dtd_policy_and_borrowed_stream_lifetime_remain_unchanged_after_explicit_freeze()
    {
        var options = new XmlSerializerOptions(); options.MakeReadOnly(true);
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE r [<!ENTITY x 'v'>]><r>&x;</r>"));
        var error = ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() =>
        {
            using var reader = options.CreateReader(stream);
            while (reader.Read()) { }
        });
        error.Message.ShouldContain("DTD",Shouldly.Case.Sensitive); stream.CanRead.ShouldBeTrue(); options.AllowDtd.ShouldBeFalse();
        using var normal = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<r/>"));
        using (var reader = options.CreateReader(normal)) while (reader.Read()) { }
        normal.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Concurrent_repeated_freeze_and_metadata_query_publish_one_contract()
    {
        int calls = 0; var info = new XmlTypeInfo(typeof(Model), "parallel", () => new Model(), []);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Probe(_ => { Interlocked.Increment(ref calls); return info; }) };
        options.MakeReadOnly(true);
        var results = new XmlTypeInfo[32];
        Parallel.For(0, results.Length, i =>
        {
            if ((i & 1) == 0) options.MakeReadOnly(true); else options.MakeReadOnly(false);
            results[i] = options.GetTypeInfo(typeof(Model));
        });
        options.IsReadOnly.ShouldBeTrue(); results.ShouldAllMatch(result => result.ShouldBeSameAs(info)); calls.ShouldBe(1);
    }

    [Test]
    public void Default_cannot_be_retrofitted_and_populated_copies_keep_the_singleton()
    {
        var defaults = XmlSerializerOptions.Default;
        defaults.IsReadOnly.ShouldBeTrue(); defaults.TypeInfoResolver.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => defaults.MakeReadOnly(true)).Message.ShouldBe(ReadOnlyMessage);
        defaults.TypeInfoResolver.ShouldBeNull(); defaults.MakeReadOnly(false);
        var source = new XmlSerializerOptions(); source.MakeReadOnly(true);
        var original = source.GetTypeInfo(typeof(Model));
        var copy = new XmlSerializerOptions(source);
        copy.IsReadOnly.ShouldBeFalse(); copy.TypeInfoResolver.ShouldBeSameAs(ReflectionXmlTypeInfoResolver.Instance);
        copy.GetTypeInfo(typeof(Model)).ShouldNotBeSameAs(original);
        source.GetTypeInfo(typeof(Model)).ShouldBeSameAs(original);
    }

    [Test]
    public void Context_owner_and_supplied_options_are_preserved_without_a_reflection_overlay()
    {
        var supplied = new XmlSerializerOptions { MaxDepth = 23 };
        var context = new TestContext(supplied);
        var info = context.GetTypeInfo(typeof(Child));
        supplied.MakeReadOnly(true); supplied.MakeReadOnly(false);
        context.Options.ShouldBeSameAs(supplied); supplied.TypeInfoResolver.ShouldBeSameAs(context);
        supplied.GetTypeInfo(typeof(Child)).ShouldBeSameAs(info); supplied.MaxDepth.ShouldBe(23);
        var populated = new XmlSerializerOptions(); populated.MakeReadOnly(true);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new TestContext(populated));
        populated.TypeInfoResolver.ShouldBeSameAs(ReflectionXmlTypeInfoResolver.Instance);
    }

    [Test]
    public void Explicit_population_does_not_invoke_converter_or_relax_native_quotas_and_external_denial()
    {
        var converter = new OffsetConverter();
        var options = new XmlSerializerOptions { AllowDtd = true, MaxCharactersInDocument = 128, MaxCharactersFromEntities = 16, MaxDepth = 4 };
        options.Converters.Add(converter); options.MakeReadOnly(true);
        converter.Reads.ShouldBe(0); converter.Writes.ShouldBe(0);
        options.MaxCharactersInDocument.ShouldBe(128); options.MaxCharactersFromEntities.ShouldBe(16); options.MaxDepth.ShouldBe(4);
        using var external = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:stx:blocked'>]><r>&e;</r>"));
        var error = ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Drain(external));
        error.ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive); external.CanRead.ShouldBeTrue();
        using var oversized = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<r>" + new string('x', 256) + "</r>"));
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Drain(oversized)); oversized.CanRead.ShouldBeTrue();
        converter.Reads.ShouldBe(0); converter.Writes.ShouldBe(0);
        void Drain(Stream stream) { using var reader = options.CreateReader(stream); while (reader.Read()) { } }
    }

    private sealed class Probe(Func<Type, XmlTypeInfo?> get) : IXmlTypeInfoResolver
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref _calls); return get(type); }
    }

    private sealed class OffsetConverter : XmlConverter<int>
    {
        private int _reads, _writes;
        public int Reads => Volatile.Read(ref _reads);
        public int Writes => Volatile.Read(ref _writes);
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
        { Interlocked.Increment(ref _reads); return reader.ReadElementContentAsInt() - 6; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options)
        { Interlocked.Increment(ref _writes); writer.WriteValue(value + 6); }
    }

    [XmlRoot("wire")]
    public sealed class Model : IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized
    {
        public static int Constructions;
        [XmlIgnore]
        public List<string> Trace { get; } = [];
        public int Value { get; set; }
        public string? Label { get; set; }
        public Model() => Interlocked.Increment(ref Constructions);
        public void OnSerializing() => Trace.Add("before-write");
        public void OnSerialized() => Trace.Add("after-write");
        public void OnDeserializing() => Trace.Add("before-read");
        public void OnDeserialized() => Trace.Add("after-read");
    }
}
