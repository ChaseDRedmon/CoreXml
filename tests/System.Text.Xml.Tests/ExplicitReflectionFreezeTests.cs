using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ExplicitReflectionFreezeTests
{
    private const string ReadOnlyMessage = "Options are read-only after their first use.";
    private const string ReflectionWarning = "Populating an unconfigured XML type-info resolver may reflect over members removed by trimming.";
    private const string DynamicCodeWarning = "Populating an unconfigured XML type-info resolver may require runtime code generation.";

    [Fact]
    public void Public_shape_and_trimming_annotations_are_exact_and_parameterless_api_is_unchanged()
    {
        var type = typeof(XmlSerializerOptions);
        var oldMethod = Assert.Single(type.GetMethods(BindingFlags.Public | BindingFlags.Instance), m => string.Equals(m.Name, "MakeReadOnly", StringComparison.Ordinal) && m.GetParameters().Length == 0);
        Assert.Equal(typeof(void), oldMethod.ReturnType);
        Assert.Null(oldMethod.GetCustomAttribute<RequiresUnreferencedCodeAttribute>());
        Assert.Null(oldMethod.GetCustomAttribute<RequiresDynamicCodeAttribute>());
        var method = Assert.Single(type.GetMethods(BindingFlags.Public | BindingFlags.Instance), m => string.Equals(m.Name, "MakeReadOnly", StringComparison.Ordinal) && m.GetParameters().Length == 1);
        Assert.Equal(typeof(void), method.ReturnType);
        var parameter = Assert.Single(method.GetParameters());
        Assert.Equal("populateMissingResolver", parameter.Name); Assert.Equal(typeof(bool), parameter.ParameterType);
        Assert.False(parameter.IsOptional); Assert.False(parameter.HasDefaultValue);
        var nullable = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.NotNull, nullable.Create(parameter).ReadState);
        Assert.Empty(method.GetGenericArguments());
        Assert.Equal(ReflectionWarning, method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal(DynamicCodeWarning, method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);

        var options = new XmlSerializerOptions(); options.MakeReadOnly();
        Assert.True(options.IsReadOnly); Assert.Null(options.TypeInfoResolver);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void False_matches_parameterless_for_fresh_and_pre_frozen_null_resolver_options(bool freezeFirst)
    {
        var parameterless = new XmlSerializerOptions();
        var explicitFalse = new XmlSerializerOptions();
        if (freezeFirst) { parameterless.MakeReadOnly(); explicitFalse.MakeReadOnly(); }
        parameterless.MakeReadOnly(); explicitFalse.MakeReadOnly(false);
        Assert.Equal(parameterless.IsReadOnly, explicitFalse.IsReadOnly);
        Assert.Null(parameterless.TypeInfoResolver); Assert.Null(explicitFalse.TypeInfoResolver);
        Assert.Equal(ReadOnlyMessage, Assert.Throws<InvalidOperationException>(() => explicitFalse.MakeReadOnly(true)).Message);
        Assert.Null(explicitFalse.TypeInfoResolver);
    }

    [Fact]
    public void False_freezes_existing_converter_view_and_rejects_real_mutations()
    {
        var old = new XmlSerializerOptions(); var explicitFalse = new XmlSerializerOptions();
        var oldConverter = new OffsetConverter(); var newConverter = new OffsetConverter();
        old.Converters.Add(oldConverter); explicitFalse.Converters.Add(oldConverter);
        var held = explicitFalse.Converters;
        old.MakeReadOnly(); explicitFalse.MakeReadOnly(false);
        Assert.Same(held, explicitFalse.Converters); Assert.Single(held); Assert.Same(oldConverter, held[0]);
        Assert.Throws<InvalidOperationException>(() => held.Add(newConverter));
        Assert.Throws<InvalidOperationException>(() => held[0] = newConverter);
        Assert.Throws<InvalidOperationException>(() => held.RemoveAt(0));
        Assert.Single(old.Converters); Assert.Single(held); Assert.Same(oldConverter, held[0]);
    }

    [Fact]
    public void True_populates_only_missing_mutable_resolver_without_discovery_and_freezes()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly(true);
        Assert.True(options.IsReadOnly); Assert.Same(ReflectionXmlTypeInfoResolver.Instance, options.TypeInfoResolver);
        Assert.Throws<InvalidOperationException>(() => options.WriteIndented = true);
        Assert.Throws<InvalidOperationException>(() => options.Converters.Add(new OffsetConverter()));
    }

    [Fact]
    public void Frozen_null_true_fails_before_installing_fallback_and_preserves_state()
    {
        var options = new XmlSerializerOptions { WriteIndented = true };
        options.MakeReadOnly();
        var error = Assert.Throws<InvalidOperationException>(() => options.MakeReadOnly(true));
        Assert.Equal(ReadOnlyMessage, error.Message); Assert.True(options.IsReadOnly); Assert.Null(options.TypeInfoResolver);
        Assert.True(options.WriteIndented); Assert.Throws<InvalidOperationException>(() => options.AllowDtd = true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Existing_resolver_is_retained_by_identity_without_queries(bool freezeFirst)
    {
        var resolver = new Probe(_ => throw new InvalidOperationException("must not query during freeze"));
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        if (freezeFirst) options.MakeReadOnly();
        options.MakeReadOnly(true);
        Assert.True(options.IsReadOnly); Assert.Same(resolver, options.TypeInfoResolver); Assert.Equal(0, resolver.Calls);
        if (!freezeFirst) options.MakeReadOnly(false);
        Assert.Same(resolver, options.TypeInfoResolver); Assert.Equal(0, resolver.Calls);
    }

    [Fact]
    public void Freeze_does_not_invoke_model_factories_or_converter_and_later_roundtrip_uses_reflection()
    {
        Model.Constructions = 0; var converter = new OffsetConverter();
        var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        options.MakeReadOnly(true);
        Assert.Equal(0, Model.Constructions); Assert.Equal(0, converter.Reads); Assert.Equal(0, converter.Writes);
        var value = new Model { Value = 11, Label = "é🙂" }; value.Trace.Clear();
        const string wire = "<wire><Value>17</Value><Label>é🙂</Label></wire>";
        Assert.Equal(wire, Serializer.Serialize(value, options));
        Assert.Equal(new[] { "before-write", "after-write" }, value.Trace, StringComparer.Ordinal);
        var copy = Serializer.Deserialize<Model>(wire, options)!;
        Assert.Equal(11, copy.Value); Assert.Equal("é🙂", copy.Label);
        Assert.Equal(new[] { "before-read", "after-read" }, copy.Trace, StringComparer.Ordinal);
        Assert.Equal(2, Model.Constructions); Assert.Equal(1, converter.Writes); Assert.Equal(1, converter.Reads);
    }

    [Theory]
    [InlineData("paramless")]
    [InlineData("false")]
    [InlineData("query")]
    [InlineData("try")]
    [InlineData("reader")]
    [InlineData("scalar")]
    public void Old_or_first_use_routes_freeze_null_without_retrofitting(string route)
    {
        var options = new XmlSerializerOptions();
        switch (route)
        {
            case "paramless": options.MakeReadOnly(); break;
            case "false": options.MakeReadOnly(false); break;
            case "query": Assert.IsType<XmlTypeInfo>(options.GetTypeInfo(typeof(Model))); break;
            case "try": Assert.True(options.TryGetTypeInfo(typeof(Model), out var found)); Assert.NotNull(found); break;
            case "reader": using (var reader = options.CreateReader(new StringReader("<r/>"))) while (reader.Read()) { } break;
            default: Assert.Equal(Serializer.Serialize(17), Serializer.Serialize(17, typeof(int), options)); break;
        }
        Assert.True(options.IsReadOnly); Assert.Null(options.TypeInfoResolver);
        Assert.Equal(ReadOnlyMessage, Assert.Throws<InvalidOperationException>(() => options.MakeReadOnly(true)).Message);
        Assert.Null(options.TypeInfoResolver);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("miss")]
    [InlineData("wrong")]
    [InlineData("exception")]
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
        if (string.Equals(state, "success", StringComparison.Ordinal)) Assert.Same(info, options.GetTypeInfo(typeof(Model)));
        else if (string.Equals(state, "miss", StringComparison.Ordinal))
        {
            first = Assert.Throws<NotSupportedException>(() => options.GetTypeInfo(typeof(Model)));
            Assert.Equal($"No XML contract was supplied for '{typeof(Model)}'.", first.Message);
        }
        else
        {
            first = Assert.Throws<InvalidOperationException>(() => options.GetTypeInfo(typeof(Model)));
            if (string.Equals(state, "wrong", StringComparison.Ordinal)) Assert.Equal("Resolver returned metadata for a different type.", first.Message);
            else Assert.Same(failure, first);
        }
        Assert.Equal(1, calls);
        options.MakeReadOnly(true); options.MakeReadOnly(false);
        Assert.Same(resolver, options.TypeInfoResolver); Assert.Equal(1, calls);
        if (string.Equals(state, "success", StringComparison.Ordinal)) Assert.Same(info, options.GetTypeInfo(typeof(Model)));
        else Assert.Same(first, Xunit.Record.Exception(() => options.GetTypeInfo(typeof(Model))));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Copy_from_configured_frozen_options_is_mutable_has_fresh_cache_and_shares_resolver()
    {
        var resolverInfo = new XmlTypeInfo(typeof(Model), "copied", () => new Model(), []);
        var resolver = new Probe(_ => resolverInfo);
        var source = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Assert.Same(resolverInfo, source.GetTypeInfo(typeof(Model)));
        source.MakeReadOnly(true);
        var copy = new XmlSerializerOptions(source);
        Assert.True(source.IsReadOnly); Assert.False(copy.IsReadOnly); Assert.Same(resolver, copy.TypeInfoResolver); Assert.Equal(1, resolver.Calls);
        Assert.Same(resolverInfo, copy.GetTypeInfo(typeof(Model)));
        Assert.Same(resolverInfo, copy.GetTypeInfo(typeof(Model)));
        Assert.Equal(2, resolver.Calls); Assert.Same(resolverInfo, source.GetTypeInfo(typeof(Model)));
        Assert.Equal(2, resolver.Calls); source.MakeReadOnly(true);
        Assert.True(copy.IsReadOnly); copy.MakeReadOnly(false); copy.MakeReadOnly(true);
        Assert.Equal(2, resolver.Calls);
    }

    [Fact]
    public void Dtd_policy_and_borrowed_stream_lifetime_remain_unchanged_after_explicit_freeze()
    {
        var options = new XmlSerializerOptions(); options.MakeReadOnly(true);
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE r [<!ENTITY x 'v'>]><r>&x;</r>"));
        var error = Assert.Throws<System.Text.Xml.XmlProcessingException>(() =>
        {
            using var reader = options.CreateReader(stream);
            while (reader.Read()) { }
        });
        Assert.Contains("DTD", error.Message); Assert.True(stream.CanRead); Assert.False(options.AllowDtd);
        using var normal = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<r/>"));
        using (var reader = options.CreateReader(normal)) while (reader.Read()) { }
        Assert.True(normal.CanRead);
    }

    [Fact]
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
        Assert.True(options.IsReadOnly); Assert.All(results, result => Assert.Same(info, result)); Assert.Equal(1, calls);
    }

    [Fact]
    public void Default_cannot_be_retrofitted_and_populated_copies_keep_the_singleton()
    {
        var defaults = XmlSerializerOptions.Default;
        Assert.True(defaults.IsReadOnly); Assert.Null(defaults.TypeInfoResolver);
        Assert.Equal(ReadOnlyMessage, Assert.Throws<InvalidOperationException>(() => defaults.MakeReadOnly(true)).Message);
        Assert.Null(defaults.TypeInfoResolver); defaults.MakeReadOnly(false);
        var source = new XmlSerializerOptions(); source.MakeReadOnly(true);
        var original = source.GetTypeInfo(typeof(Model));
        var copy = new XmlSerializerOptions(source);
        Assert.False(copy.IsReadOnly); Assert.Same(ReflectionXmlTypeInfoResolver.Instance, copy.TypeInfoResolver);
        Assert.NotSame(original, copy.GetTypeInfo(typeof(Model)));
        Assert.Same(original, source.GetTypeInfo(typeof(Model)));
    }

    [Fact]
    public void Context_owner_and_supplied_options_are_preserved_without_a_reflection_overlay()
    {
        var supplied = new XmlSerializerOptions { MaxDepth = 23 };
        var context = new TestContext(supplied);
        var info = context.GetTypeInfo(typeof(Child));
        supplied.MakeReadOnly(true); supplied.MakeReadOnly(false);
        Assert.Same(supplied, context.Options); Assert.Same(context, supplied.TypeInfoResolver);
        Assert.Same(info, supplied.GetTypeInfo(typeof(Child))); Assert.Equal(23, supplied.MaxDepth);
        var populated = new XmlSerializerOptions(); populated.MakeReadOnly(true);
        Assert.Throws<InvalidOperationException>(() => new TestContext(populated));
        Assert.Same(ReflectionXmlTypeInfoResolver.Instance, populated.TypeInfoResolver);
    }

    [Fact]
    public void Explicit_population_does_not_invoke_converter_or_relax_native_quotas_and_external_denial()
    {
        var converter = new OffsetConverter();
        var options = new XmlSerializerOptions { AllowDtd = true, MaxCharactersInDocument = 128, MaxCharactersFromEntities = 16, MaxDepth = 4 };
        options.Converters.Add(converter); options.MakeReadOnly(true);
        Assert.Equal(0, converter.Reads); Assert.Equal(0, converter.Writes);
        Assert.Equal(128, options.MaxCharactersInDocument); Assert.Equal(16, options.MaxCharactersFromEntities); Assert.Equal(4, options.MaxDepth);
        using var external = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:stx:blocked'>]><r>&e;</r>"));
        var error = Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Drain(external));
        Assert.Contains("External XML entities and DTDs are not permitted.", error.ToString()); Assert.True(external.CanRead);
        using var oversized = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<r>" + new string('x', 256) + "</r>"));
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Drain(oversized)); Assert.True(oversized.CanRead);
        Assert.Equal(0, converter.Reads); Assert.Equal(0, converter.Writes);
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
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options)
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
