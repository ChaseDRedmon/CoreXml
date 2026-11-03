using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;
using JsonMetadata = System.Text.Json.Serialization.Metadata;

namespace SystemTextXml.Tests;

public sealed class ResolverCompositionTests
{
    private static XmlTypeInfo PlainInfo() => new(typeof(CompositionPlain), "composition", () => new CompositionPlain(), []);
    private static IXmlTypeInfoResolver Combine(IXmlTypeInfoResolver?[] source, bool span) =>
        span ? XmlTypeInfoResolver.Combine(source.AsSpan()) : XmlTypeInfoResolver.Combine(source);

    [Fact]
    public void Null_array_is_distinct_from_a_null_entry_or_default_span()
    {
        Assert.Equal("resolvers", Assert.Throws<ArgumentNullException>(() => XmlTypeInfoResolver.Combine((IXmlTypeInfoResolver?[])null!)).ParamName);
        Assert.Null(XmlTypeInfoResolver.Combine((IXmlTypeInfoResolver?)null).GetTypeInfo(typeof(CompositionPlain)));
        Assert.Null(XmlTypeInfoResolver.Combine(default(ReadOnlySpan<IXmlTypeInfoResolver?>)).GetTypeInfo(typeof(CompositionPlain)));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void Empty_and_null_only_registrations_miss_without_reflection(int shape)
    {
        var resolver = shape switch
        {
            0 => XmlTypeInfoResolver.Combine(),
            1 => XmlTypeInfoResolver.Combine(Array.Empty<IXmlTypeInfoResolver?>()),
            2 => XmlTypeInfoResolver.Combine(default(ReadOnlySpan<IXmlTypeInfoResolver?>)),
            3 => XmlTypeInfoResolver.Combine(new IXmlTypeInfoResolver?[] { null, null }),
            4 => XmlTypeInfoResolver.Combine(new IXmlTypeInfoResolver?[] { null, null }.AsSpan()),
            _ => XmlTypeInfoResolver.Combine(new IXmlTypeInfoResolver?[] { null }.AsSpan(0, 0))
        };
        Assert.NotNull(resolver); Assert.Null(resolver.GetTypeInfo(typeof(CompositionPlain)));
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new CompositionPlain(), options));
        Assert.True(options.IsReadOnly);
        Assert.Contains("1", Serializer.Serialize(1, options));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Null_type_is_rejected_before_any_child_including_empty_combinations(bool empty)
    {
        int calls = 0;
        var resolver = empty ? XmlTypeInfoResolver.Combine() : XmlTypeInfoResolver.Combine(new Probe(_ => { calls++; return null; }));
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => resolver.GetTypeInfo(null!)).ParamName);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(-1)] [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void Both_overloads_match_native_order_null_skipping_first_hit_and_identity(int hit)
    {
        foreach (bool span in new[] { false, true })
        {
            var trace = new List<int>(); var nativeTrace = new List<int>(); var info = PlainInfo();
            var jsonOptions = new System.Text.Json.JsonSerializerOptions();
            var nativeInfo = new JsonMetadata.DefaultJsonTypeInfoResolver().GetTypeInfo(typeof(CompositionPlain), jsonOptions);
            var children = Enumerable.Range(0, 3).Select(i => new Probe(_ => { trace.Add(i); return i == hit ? info : null; })).ToArray();
            var nativeChildren = Enumerable.Range(0, 3).Select(i => new NativeProbe((_, _) => { nativeTrace.Add(i); return i == hit ? nativeInfo : null; })).ToArray();
            IXmlTypeInfoResolver?[] source = [null, children[0], children[1], null, children[2], null];
            JsonMetadata.IJsonTypeInfoResolver?[] nativeSource = [null, nativeChildren[0], nativeChildren[1], null, nativeChildren[2], null];
            var resolver = Combine(source, span);
            var native = span ? JsonMetadata.JsonTypeInfoResolver.Combine(nativeSource.AsSpan()) : JsonMetadata.JsonTypeInfoResolver.Combine(nativeSource);
            Assert.Empty(trace); Assert.Empty(nativeTrace);
            Assert.Same(hit < 0 ? null : info, resolver.GetTypeInfo(typeof(CompositionPlain)));
            Assert.Same(hit < 0 ? null : nativeInfo, native.GetTypeInfo(typeof(CompositionPlain), jsonOptions));
            Assert.Equal(nativeTrace, trace); Assert.Equal(Enumerable.Range(0, hit < 0 ? 3 : hit + 1), trace);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Caller_storage_is_snapshotted_and_a_span_slice_excludes_neighbors(bool span)
    {
        int calls = 0; var info = PlainInfo();
        var first = new Probe(_ => { calls++; return info; });
        var forbidden = new Probe(_ => throw new InvalidOperationException("outside snapshot"));
        IXmlTypeInfoResolver?[] source = [forbidden, first, null, forbidden];
        var resolver = span ? XmlTypeInfoResolver.Combine(source.AsSpan(1, 2)) : XmlTypeInfoResolver.Combine(source[1..3]);
        Assert.Equal(0, calls); Array.Fill(source, forbidden);
        Assert.Same(info, resolver.GetTypeInfo(typeof(CompositionPlain))); Assert.Equal(1, calls);
        Assert.Same(info, resolver.GetTypeInfo(typeof(CompositionPlain))); Assert.Equal(2, calls);
        if (!span)
        {
            IXmlTypeInfoResolver?[] direct = [first]; var fromArray = XmlTypeInfoResolver.Combine(direct);
            direct[0] = forbidden; Assert.Same(info, fromArray.GetTypeInfo(typeof(CompositionPlain)));
        }
    }

    [Fact]
    public void Nested_combinations_preserve_duplicates_order_and_early_exception_stopping()
    {
        var trace = new List<string>(); var info = PlainInfo(); int duplicateCalls = 0;
        var repeated = new Probe(_ => { trace.Add("duplicate"); return ++duplicateCalls == 2 ? info : null; });
        var error = new IOException("child");
        var throwing = new Probe(_ => { trace.Add("throw"); throw error; });
        var chain = XmlTypeInfoResolver.Combine(XmlTypeInfoResolver.Combine(null, repeated), null,
            XmlTypeInfoResolver.Combine(repeated, throwing));
        Assert.Empty(trace); Assert.Same(info, chain.GetTypeInfo(typeof(CompositionPlain)));
        Assert.Equal(["duplicate", "duplicate"], trace);
        Assert.Same(error, Assert.Throws<IOException>(() => XmlTypeInfoResolver.Combine(XmlTypeInfoResolver.Combine(throwing), repeated).GetTypeInfo(typeof(CompositionPlain))));
        Assert.Equal(["duplicate", "duplicate", "throw"], trace);
    }

    [Fact]
    public void Deep_own_composition_is_flat_and_does_not_query_children_while_building()
    {
        int calls = 0; var info = PlainInfo();
        IXmlTypeInfoResolver resolver = new Probe(_ => { calls++; return info; });
        for (int i = 0; i < 20_000; i++) resolver = XmlTypeInfoResolver.Combine(resolver);
        Assert.Equal(0, calls); Assert.Same(info, resolver.GetTypeInfo(typeof(CompositionPlain))); Assert.Equal(1, calls);
    }

    [Fact]
    public void Direct_exception_identity_is_preserved_without_caching_or_later_queries()
    {
        int calls = 0, later = 0; var error = new IOException("child");
        var resolver = XmlTypeInfoResolver.Combine(new Probe(_ => { calls++; throw error; }), new Probe(_ => { later++; return PlainInfo(); }));
        for (int i = 0; i < 2; i++) Assert.Same(error, Assert.Throws<IOException>(() => resolver.GetTypeInfo(typeof(CompositionPlain))));
        Assert.Equal(2, calls); Assert.Equal(0, later);
    }

    [Fact]
    public void Wrong_type_is_a_hit_not_a_miss_and_shared_options_validation_rejects_it()
    {
        var wrong = ConstructorContext.Default.Entry; int first = 0, later = 0;
        var resolver = XmlTypeInfoResolver.Combine(new Probe(_ => { first++; return wrong; }), new Probe(_ => { later++; return PlainInfo(); }));
        Assert.Same(wrong, resolver.GetTypeInfo(typeof(CompositionPlain))); Assert.Equal(1, first);
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Assert.Contains("different type", Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(new CompositionPlain(), options)).Message);
        Assert.Contains("different type", Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<CompositionPlain>("<composition/>", options)).Message);
        Assert.Equal(2, first); Assert.Equal(0, later);
    }

    [Theory]
    [InlineData("miss")] [InlineData("throw")] [InlineData("wrong")]
    public void Failures_are_cached_per_options_type_not_by_the_combiner(string kind)
    {
        int calls = 0, later = 0; bool repaired = false; var info = PlainInfo(); var error = new IOException("child");
        var resolver = XmlTypeInfoResolver.Combine(new Probe(_ =>
        {
            calls++; if (repaired) return info;
            if (kind == "throw") throw error;
            return kind == "wrong" ? ConstructorContext.Default.Entry : null;
        }), new Probe(_ => { later++; return null; }));
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = Xunit.Record.Exception(() => Serializer.Serialize(new CompositionPlain(), options)); Assert.NotNull(first);
        Assert.Equal(kind == "miss" ? typeof(NotSupportedException) : kind == "throw" ? typeof(IOException) : typeof(InvalidOperationException), first.GetType());
        if (kind == "throw") Assert.Same(error, first);
        repaired = true;
        Assert.Same(first, Xunit.Record.Exception(() => Serializer.Serialize(new CompositionPlain(), options)));
        Assert.Equal(1, calls); Assert.Equal(kind == "miss" ? 1 : 0, later);
        Assert.Same(info, resolver.GetTypeInfo(typeof(CompositionPlain))); Assert.Equal(2, calls);
        Assert.Contains("composition", Serializer.Serialize(new CompositionPlain(), new XmlSerializerOptions { TypeInfoResolver = resolver }));
        Assert.Equal(3, calls);
    }

    [Fact]
    public void Successful_cache_is_per_options_and_type_and_shared_frozen_options_allow_parallel_use()
    {
        int plain = 0, model = 0; var info = PlainInfo();
        var resolver = XmlTypeInfoResolver.Combine(new Probe(t =>
        {
            if (t == typeof(CompositionPlain)) { Interlocked.Increment(ref plain); return info; }
            if (t == typeof(ConstructorModel)) { Interlocked.Increment(ref model); return ConstructorContext.Default.Entry; }
            return null;
        }));
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; options.MakeReadOnly();
        Parallel.For(0, 32, i =>
        {
            Assert.NotNull(Serializer.Deserialize<CompositionPlain>(Serializer.Serialize(new CompositionPlain(), options), options));
            Assert.Equal(i, Serializer.Deserialize<ConstructorModel>(Serializer.Serialize(new ConstructorModel { Value = i }, options), options)!.Value);
        });
        Assert.Equal(1, plain); Assert.Equal(1, model);
        Serializer.Serialize(new CompositionPlain(), new XmlSerializerOptions { TypeInfoResolver = resolver }); Assert.Equal(2, plain);
        Assert.Same(info, resolver.GetTypeInfo(typeof(CompositionPlain))); Assert.Equal(3, plain);
    }

    [Fact]
    public void Two_generated_contexts_use_external_options_across_all_eight_routes_without_rebinding_children()
    {
        var first = TestContext.Default; var second = ConstructorContext.Default;
        var combined = XmlTypeInfoResolver.Combine(first, second);
        var options = new XmlSerializerOptions { TypeInfoResolver = combined, IgnoreNullValues = true }; options.Converters.Add(new OffsetIntConverter());
        var value = new ConstructorModel { Value = 7 };
        string xml = Serializer.Serialize(value, options); Assert.Contains("107", xml); Assert.DoesNotContain("Label", xml);
        Assert.Equal(xml, Serializer.Serialize(value, typeof(ConstructorModel), options));
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, options); Assert.Equal(xml, Encoding.UTF8.GetString(bytes));
        using var output = new MemoryStream(); Serializer.Serialize(output, value, options); Assert.True(output.CanWrite); Assert.Equal(bytes, output.ToArray());
        Assert.Equal(7, Serializer.Deserialize<ConstructorModel>(xml, options)!.Value);
        Assert.Equal(7, Assert.IsType<ConstructorModel>(Serializer.Deserialize(xml, typeof(ConstructorModel), options)).Value);
        using var input = new MemoryStream(bytes); Assert.Equal(7, Serializer.Deserialize<ConstructorModel>(input, options)!.Value); Assert.True(input.CanRead);
        Assert.Equal(7, Serializer.Deserialize<ConstructorModel>(bytes.AsSpan(), options)!.Value);
        Assert.Same(first.Record, combined.GetTypeInfo(typeof(Record))); Assert.Same(second.Entry, combined.GetTypeInfo(typeof(ConstructorModel)));
        Assert.Equal("c", Serializer.Deserialize<Record>(Serializer.Serialize(new Record { Children = [new Child { Name = "c" }] }, options), options)!.Children[0].Name);
        Assert.Same(combined, options.TypeInfoResolver); Assert.True(options.IsReadOnly);
        Assert.NotSame(options, first.Options); Assert.NotSame(options, second.Options);
        Assert.Same(first, first.Options.TypeInfoResolver); Assert.Same(second, second.Options.TypeInfoResolver);
        Assert.Contains(">7<", Serializer.Serialize(value, second));
    }

    [Fact]
    public void Nested_object_contracts_can_come_from_different_children()
    {
        var envelope = new XmlTypeInfo(typeof(CompositionEnvelope), "envelope", () => new CompositionEnvelope(),
            [new XmlPropertyInfo("child", typeof(ConstructorModel), v => ((CompositionEnvelope)v).Child, (v, x) => ((CompositionEnvelope)v).Child = (ConstructorModel?)x)]);
        var combined = XmlTypeInfoResolver.Combine(new Probe(t => t == typeof(CompositionEnvelope) ? envelope : null), ConstructorContext.Default);
        var options = new XmlSerializerOptions { TypeInfoResolver = combined };
        var copy = Serializer.Deserialize<CompositionEnvelope>(Serializer.Serialize(new CompositionEnvelope { Child = new ConstructorModel { Value = 9 } }, options), options);
        Assert.Equal(9, copy!.Child!.Value);
    }

    [Fact]
    public void Unknown_objects_require_explicit_reflection_but_builtin_and_collection_routes_still_work()
    {
        var generated = XmlTypeInfoResolver.Combine(TestContext.Default, ConstructorContext.Default);
        var options = new XmlSerializerOptions { TypeInfoResolver = generated };
        Assert.Null(generated.GetTypeInfo(typeof(CompositionFallback)));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new CompositionFallback(), options));
        Assert.Equal(new[] { 1, 2 }, Serializer.Deserialize<int[]>(Serializer.Serialize(new[] { 1, 2 }, options), options));
        var fallback = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(generated, ReflectionXmlTypeInfoResolver.Instance) };
        Assert.Equal(12, Serializer.Deserialize<CompositionFallback>(Serializer.Serialize(new CompositionFallback { Value = 12 }, fallback), fallback)!.Value);
    }

    [Fact]
    public void Explicit_reflection_exceptions_are_not_reinterpreted_as_misses()
    {
        int later = 0;
        var resolver = XmlTypeInfoResolver.Combine(ReflectionXmlTypeInfoResolver.Instance, new Probe(_ => { later++; return PlainInfo(); }));
        Assert.Throws<NotSupportedException>(() => resolver.GetTypeInfo(typeof(IDisposable))); Assert.Equal(0, later);
    }

    [Fact]
    public void Acyclic_same_options_different_type_reentry_uses_the_existing_cache()
    {
        XmlSerializerOptions? options = null; int calls = 0; var info = PlainInfo();
        var resolver = XmlTypeInfoResolver.Combine(new Probe(t =>
        {
            if (t != typeof(CompositionPlain)) return null;
            calls++; Serializer.Serialize(new ConstructorModel(), options!); return info;
        }), ConstructorContext.Default);
        options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Serializer.Serialize(new CompositionPlain(), options); Assert.Equal(1, calls);
        Assert.NotNull(Serializer.Deserialize<CompositionPlain>("<composition/>", options)); Assert.Equal(1, calls);
    }

    [Fact]
    public void Same_options_type_callback_reentry_faults_and_remains_cached_without_retrying_later_children()
    {
        XmlSerializerOptions? options = null; int calls = 0, later = 0;
        var resolver = XmlTypeInfoResolver.Combine(new Probe(_ => { calls++; Serializer.Serialize(new CompositionPlain(), options!); return PlainInfo(); }),
            new Probe(_ => { later++; return PlainInfo(); }));
        options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var error = Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(new CompositionPlain(), options));
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(new CompositionPlain(), options)));
        Assert.Equal(1, calls); Assert.Equal(0, later);
    }

    [Fact]
    public void A_wrong_factory_result_is_rejected_not_replaced_by_a_later_contract()
    {
        int queries = 0, factories = 0, later = 0;
        var info = new XmlTypeInfo(typeof(CompositionPlain), "composition", () => { factories++; return new object(); }, []);
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(new Probe(_ => { queries++; return info; }), new Probe(_ => { later++; return PlainInfo(); })) };
        for (int i = 0; i < 2; i++) Assert.Contains("factory produced a different type", Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<CompositionPlain>("<composition/>", options)).Message);
        Assert.Equal(1, queries); Assert.Equal(2, factories); Assert.Equal(0, later);
    }

    [Theory]
    [InlineData("dtd")] [InlineData("depth")] [InlineData("document")] [InlineData("entity")] [InlineData("external")] [InlineData("external-subset")]
    public void Composed_options_preserve_Stream_deserialization_and_TextReader_security_with_nonowning_sources(string policy)
    {
        foreach (bool bytes in new[] { false, true })
        {
            var info = PlainInfo(); var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(new Probe(_ => info)) }; string xml, message;
            switch (policy)
            {
                case "dtd": xml = "<!DOCTYPE composition [<!ENTITY e 'value'>]><composition>&e;</composition>"; message = "DTD"; break;
                case "depth": options.MaxDepth = 1; xml = "<composition><child/></composition>"; message = "XML depth exceeds the limit of 1"; break;
                case "document": options.MaxCharactersInDocument = 32; xml = "<composition>" + new string('x', 64) + "</composition>"; message = "MaxCharactersInDocument"; break;
                case "entity": options.AllowDtd = true; options.MaxCharactersFromEntities = 4; xml = "<!DOCTYPE composition [<!ENTITY e '12345'>]><composition>&e;</composition>"; message = "MaxCharactersFromEntities"; break;
                case "external": options.AllowDtd = true; xml = "<!DOCTYPE composition [<!ENTITY e SYSTEM 'urn:blocked'>]><composition>&e;</composition>"; message = "External XML entities and DTDs are not permitted."; break;
                default: options.AllowDtd = true; xml = "<!DOCTYPE composition SYSTEM 'urn:blocked'><composition/>"; message = "External XML entities and DTDs are not permitted."; break;
            }
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml)); using var text = new StringReader(xml);
            var error = Assert.Throws<XmlException>(() =>
            {
                if (bytes) Serializer.Deserialize<CompositionPlain>(stream, options);
                else { using var reader = options.CreateReader(text); while (reader.Read()) { } }
            });
            Assert.Contains(message, error.Message); Assert.True(options.IsReadOnly);
            if (bytes) Assert.True(stream.CanRead); else Assert.InRange(text.Peek(), -1, char.MaxValue);
        }
    }

    private sealed class Probe(Func<Type, XmlTypeInfo?> query) : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => query(type); }
    private sealed class NativeProbe(Func<Type, System.Text.Json.JsonSerializerOptions, JsonMetadata.JsonTypeInfo?> query) : JsonMetadata.IJsonTypeInfoResolver
    { public JsonMetadata.JsonTypeInfo? GetTypeInfo(Type type, System.Text.Json.JsonSerializerOptions options) => query(type, options); }
    private sealed class OffsetIntConverter : System.Text.Xml.Serialization.XmlConverter<int>
    {
        public override int Read(XmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(XmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
}

public class CompositionPlain;
public class CompositionEnvelope { public ConstructorModel? Child { get; set; } }
public class CompositionFallback { public int Value { get; set; } }
