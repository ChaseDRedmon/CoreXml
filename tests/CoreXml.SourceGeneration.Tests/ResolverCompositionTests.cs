using System.Text;
using CoreXml;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Serializer = CoreXml.XmlSerializer;
using JsonMetadata = System.Text.Json.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ResolverCompositionTests
{
    private static XmlTypeInfo PlainInfo() => new(typeof(CompositionPlain), "composition", () => new CompositionPlain(), []);
    private static IXmlTypeInfoResolver Combine(IXmlTypeInfoResolver?[] source, bool span) =>
        span ? XmlTypeInfoResolver.Combine(source.AsSpan()) : XmlTypeInfoResolver.Combine(source);

    [Test]
    public void Null_array_is_distinct_from_a_null_entry_or_default_span()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlTypeInfoResolver.Combine((IXmlTypeInfoResolver?[])null!)).ParamName.ShouldBe("resolvers");
        XmlTypeInfoResolver.Combine((IXmlTypeInfoResolver?)null).GetTypeInfo(typeof(CompositionPlain)).ShouldBeNull();
        XmlTypeInfoResolver.Combine(default(ReadOnlySpan<IXmlTypeInfoResolver?>)).GetTypeInfo(typeof(CompositionPlain)).ShouldBeNull();
    }
    [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)] [TestCase(4)] [TestCase(5)]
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
        resolver.ShouldNotBeNull(); resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeNull();
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new CompositionPlain(), options));
        options.IsReadOnly.ShouldBeTrue();
        Serializer.Serialize(1, options).ShouldContain("1",Shouldly.Case.Sensitive);
    }
    [TestCase(false)] [TestCase(true)]
    public void Null_type_is_rejected_before_any_child_including_empty_combinations(bool empty)
    {
        int calls = 0;
        var resolver = empty ? XmlTypeInfoResolver.Combine() : XmlTypeInfoResolver.Combine(new Probe(_ => { calls++; return null; }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => resolver.GetTypeInfo(null!)).ParamName.ShouldBe("type");
        calls.ShouldBe(0);
    }
    [TestCase(-1)] [TestCase(0)] [TestCase(1)] [TestCase(2)]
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
            trace.ShouldBeEmpty(); nativeTrace.ShouldBeEmpty();
            resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(hit < 0 ? null : info);
            native.GetTypeInfo(typeof(CompositionPlain), jsonOptions).ShouldBeSameAs(hit < 0 ? null : nativeInfo);
            trace.ShouldBe(nativeTrace); trace.ShouldBe(Enumerable.Range(0, hit < 0 ? 3 : hit + 1));
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Caller_storage_is_snapshotted_and_a_span_slice_excludes_neighbors(bool span)
    {
        int calls = 0; var info = PlainInfo();
        var first = new Probe(_ => { calls++; return info; });
        var forbidden = new Probe(_ => throw new InvalidOperationException("outside snapshot"));
        IXmlTypeInfoResolver?[] source = [forbidden, first, null, forbidden];
        var resolver = span ? XmlTypeInfoResolver.Combine(source.AsSpan(1, 2)) : XmlTypeInfoResolver.Combine(source[1..3]);
        calls.ShouldBe(0); Array.Fill(source, forbidden);
        resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(info); calls.ShouldBe(1);
        resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(info); calls.ShouldBe(2);
        if (!span)
        {
            IXmlTypeInfoResolver?[] direct = [first]; var fromArray = XmlTypeInfoResolver.Combine(direct);
            direct[0] = forbidden; fromArray.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(info);
        }
    }

    [Test]
    public void Nested_combinations_preserve_duplicates_order_and_early_exception_stopping()
    {
        var trace = new List<string>(); var info = PlainInfo(); int duplicateCalls = 0;
        var repeated = new Probe(_ => { trace.Add("duplicate"); return ++duplicateCalls == 2 ? info : null; });
        var error = new IOException("child");
        var throwing = new Probe(_ => { trace.Add("throw"); throw error; });
        var chain = XmlTypeInfoResolver.Combine(XmlTypeInfoResolver.Combine(null, repeated), null,
            XmlTypeInfoResolver.Combine(repeated, throwing));
        trace.ShouldBeEmpty(); chain.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(info);
        trace.ShouldBe(["duplicate", "duplicate"]);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => XmlTypeInfoResolver.Combine(XmlTypeInfoResolver.Combine(throwing), repeated).GetTypeInfo(typeof(CompositionPlain))).ShouldBeSameAs(error);
        trace.ShouldBe(["duplicate", "duplicate", "throw"]);
    }

    [Test]
    public void Deep_own_composition_is_flat_and_does_not_query_children_while_building()
    {
        int calls = 0; var info = PlainInfo();
        IXmlTypeInfoResolver resolver = new Probe(_ => { calls++; return info; });
        for (int i = 0; i < 20_000; i++) resolver = XmlTypeInfoResolver.Combine(resolver);
        calls.ShouldBe(0); resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(info); calls.ShouldBe(1);
    }

    [Test]
    public void Direct_exception_identity_is_preserved_without_caching_or_later_queries()
    {
        int calls = 0, later = 0; var error = new IOException("child");
        var resolver = XmlTypeInfoResolver.Combine(new Probe(_ => { calls++; throw error; }), new Probe(_ => { later++; return PlainInfo(); }));
        for (int i = 0; i < 2; i++) ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => resolver.GetTypeInfo(typeof(CompositionPlain))).ShouldBeSameAs(error);
        calls.ShouldBe(2); later.ShouldBe(0);
    }

    [Test]
    public void Wrong_type_is_a_hit_not_a_miss_and_shared_options_validation_rejects_it()
    {
        var wrong = ConstructorContext.Default.Entry; int first = 0, later = 0;
        var resolver = XmlTypeInfoResolver.Combine(new Probe(_ => { first++; return wrong; }), new Probe(_ => { later++; return PlainInfo(); }));
        resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(wrong); first.ShouldBe(1);
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new CompositionPlain(), options)).Message.ShouldContain("different type",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<CompositionPlain>("<composition/>", options)).Message.ShouldContain("different type",Shouldly.Case.Sensitive);
        first.ShouldBe(2); later.ShouldBe(0);
    }
    [TestCase("miss")] [TestCase("throw")] [TestCase("wrong")]
    public void Failures_are_cached_per_options_type_not_by_the_combiner(string kind)
    {
        int calls = 0, later = 0; bool repaired = false; var info = PlainInfo(); var error = new IOException("child");
        var resolver = XmlTypeInfoResolver.Combine(new Probe(_ =>
        {
            calls++; if (repaired) return info;
            if (string.Equals(kind, "throw", StringComparison.Ordinal)) throw error;
            return string.Equals(kind, "wrong", StringComparison.Ordinal) ? ConstructorContext.Default.Entry : null;
        }), new Probe(_ => { later++; return null; }));
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = TestRecord.Exception(() => Serializer.Serialize(new CompositionPlain(), options)); first.ShouldNotBeNull();
        first.GetType().ShouldBe(string.Equals(kind, "miss", StringComparison.Ordinal) ? typeof(NotSupportedException) : string.Equals(kind, "throw", StringComparison.Ordinal) ? typeof(IOException) : typeof(InvalidOperationException));
        if (string.Equals(kind, "throw", StringComparison.Ordinal)) first.ShouldBeSameAs(error);
        repaired = true;
        TestRecord.Exception(() => Serializer.Serialize(new CompositionPlain(), options)).ShouldBeSameAs(first);
        calls.ShouldBe(1); later.ShouldBe(string.Equals(kind, "miss", StringComparison.Ordinal) ? 1 : 0);
        resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(info); calls.ShouldBe(2);
        Serializer.Serialize(new CompositionPlain(), new XmlSerializerOptions { TypeInfoResolver = resolver }).ShouldContain("composition",Shouldly.Case.Sensitive);
        calls.ShouldBe(3);
    }

    [Test]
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
            Serializer.Deserialize<CompositionPlain>(Serializer.Serialize(new CompositionPlain(), options), options).ShouldNotBeNull();
            Serializer.Deserialize<ConstructorModel>(Serializer.Serialize(new ConstructorModel { Value = i }, options), options)!.Value.ShouldBe(i);
        });
        plain.ShouldBe(1); model.ShouldBe(1);
        Serializer.Serialize(new CompositionPlain(), new XmlSerializerOptions { TypeInfoResolver = resolver }); plain.ShouldBe(2);
        resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(info); plain.ShouldBe(3);
    }

    [Test]
    public void Two_generated_contexts_use_external_options_across_all_eight_routes_without_rebinding_children()
    {
        var first = TestContext.Default; var second = ConstructorContext.Default;
        var combined = XmlTypeInfoResolver.Combine(first, second);
        var options = new XmlSerializerOptions { TypeInfoResolver = combined, IgnoreNullValues = true }; options.Converters.Add(new OffsetIntConverter());
        var value = new ConstructorModel { Value = 7 };
        string xml = Serializer.Serialize(value, options); xml.ShouldContain("107",Shouldly.Case.Sensitive); xml.ShouldNotContain("Label",Shouldly.Case.Sensitive);
        Serializer.Serialize(value, typeof(ConstructorModel), options).ShouldBe(xml);
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, options); Encoding.UTF8.GetString(bytes).ShouldBe(xml);
        using var output = new MemoryStream(); Serializer.Serialize(output, value, options); output.CanWrite.ShouldBeTrue(); output.ToArray().ShouldBe(bytes);
        Serializer.Deserialize<ConstructorModel>(xml, options)!.Value.ShouldBe(7);
        Serializer.Deserialize(xml, typeof(ConstructorModel), options).ShouldBeOfType<ConstructorModel>().Value.ShouldBe(7);
        using var input = new MemoryStream(bytes); Serializer.Deserialize<ConstructorModel>(input, options)!.Value.ShouldBe(7); input.CanRead.ShouldBeTrue();
        Serializer.Deserialize<ConstructorModel>(bytes.AsSpan(), options)!.Value.ShouldBe(7);
        combined.GetTypeInfo(typeof(Record)).ShouldBeSameAs(first.Record); combined.GetTypeInfo(typeof(ConstructorModel)).ShouldBeSameAs(second.Entry);
        Serializer.Deserialize<Record>(Serializer.Serialize(new Record { Children = [new Child { Name = "c" }] }, options), options)!.Children[0].Name.ShouldBe("c");
        options.TypeInfoResolver.ShouldBeSameAs(combined); options.IsReadOnly.ShouldBeTrue();
        first.Options.ShouldNotBeSameAs(options); second.Options.ShouldNotBeSameAs(options);
        first.Options.TypeInfoResolver.ShouldBeSameAs(first); second.Options.TypeInfoResolver.ShouldBeSameAs(second);
        Serializer.Serialize(value, second).ShouldContain(">7<", Shouldly.Case.Sensitive);
    }

    [Test]
    public void Nested_object_contracts_can_come_from_different_children()
    {
        var envelope = new XmlTypeInfo(typeof(CompositionEnvelope), "envelope", () => new CompositionEnvelope(),
            [new XmlPropertyInfo("child", typeof(ConstructorModel), v => ((CompositionEnvelope)v).Child, (v, x) => ((CompositionEnvelope)v).Child = (ConstructorModel?)x)]);
        var combined = XmlTypeInfoResolver.Combine(new Probe(t => t == typeof(CompositionEnvelope) ? envelope : null), ConstructorContext.Default);
        var options = new XmlSerializerOptions { TypeInfoResolver = combined };
        var copy = Serializer.Deserialize<CompositionEnvelope>(Serializer.Serialize(new CompositionEnvelope { Child = new ConstructorModel { Value = 9 } }, options), options);
        copy!.Child!.Value.ShouldBe(9);
    }

    [Test]
    public void Unknown_objects_require_explicit_reflection_but_builtin_and_collection_routes_still_work()
    {
        var generated = XmlTypeInfoResolver.Combine(TestContext.Default, ConstructorContext.Default);
        var options = new XmlSerializerOptions { TypeInfoResolver = generated };
        generated.GetTypeInfo(typeof(CompositionFallback)).ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new CompositionFallback(), options));
        Serializer.Deserialize<int[]>(Serializer.Serialize(new[] { 1, 2 }, options), options).ShouldBe(new[] { 1, 2 });
        var fallback = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(generated, ReflectionXmlTypeInfoResolver.Instance) };
        Serializer.Deserialize<CompositionFallback>(Serializer.Serialize(new CompositionFallback { Value = 12 }, fallback), fallback)!.Value.ShouldBe(12);
    }

    [Test]
    public void Explicit_reflection_exceptions_are_not_reinterpreted_as_misses()
    {
        int later = 0;
        var resolver = XmlTypeInfoResolver.Combine(ReflectionXmlTypeInfoResolver.Instance, new Probe(_ => { later++; return PlainInfo(); }));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => resolver.GetTypeInfo(typeof(IDisposable))); later.ShouldBe(0);
    }

    [Test]
    public void Acyclic_same_options_different_type_reentry_uses_the_existing_cache()
    {
        XmlSerializerOptions? options = null; int calls = 0; var info = PlainInfo();
        var resolver = XmlTypeInfoResolver.Combine(new Probe(t =>
        {
            if (t != typeof(CompositionPlain)) return null;
            calls++; Serializer.Serialize(new ConstructorModel(), options!); return info;
        }), ConstructorContext.Default);
        options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Serializer.Serialize(new CompositionPlain(), options); calls.ShouldBe(1);
        Serializer.Deserialize<CompositionPlain>("<composition/>", options).ShouldNotBeNull(); calls.ShouldBe(1);
    }

    [Test]
    public void Same_options_type_callback_reentry_faults_and_remains_cached_without_retrying_later_children()
    {
        XmlSerializerOptions? options = null; int calls = 0, later = 0;
        var resolver = XmlTypeInfoResolver.Combine(new Probe(_ => { calls++; Serializer.Serialize(new CompositionPlain(), options!); return PlainInfo(); }),
            new Probe(_ => { later++; return PlainInfo(); }));
        options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new CompositionPlain(), options));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new CompositionPlain(), options)).ShouldBeSameAs(error);
        calls.ShouldBe(1); later.ShouldBe(0);
    }

    [Test]
    public void A_wrong_factory_result_is_rejected_not_replaced_by_a_later_contract()
    {
        int queries = 0, factories = 0, later = 0;
        var info = new XmlTypeInfo(typeof(CompositionPlain), "composition", () => { factories++; return new object(); }, []);
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(new Probe(_ => { queries++; return info; }), new Probe(_ => { later++; return PlainInfo(); })) };
        for (int i = 0; i < 2; i++) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<CompositionPlain>("<composition/>", options)).Message.ShouldContain("factory produced a different type",Shouldly.Case.Sensitive);
        queries.ShouldBe(1); factories.ShouldBe(2); later.ShouldBe(0);
    }
    [TestCase("dtd")] [TestCase("depth")] [TestCase("document")] [TestCase("entity")] [TestCase("external")] [TestCase("external-subset")]
    public void Composed_options_preserve_Stream_deserialization_and_TextReader_security_with_nonowning_sources(string policy)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (bool modified in new[] { false, true })
        {
            var info = PlainInfo(); var source = XmlTypeInfoResolver.Combine(new Probe(_ => info));
            var options = new XmlSerializerOptions { TypeInfoResolver = modified ? source.WithAddedModifier(i => Rename(i, i.RootName.Name, i.RootName.Namespace)) : source }; string xml, message;
            switch (policy)
            {
                case "dtd": xml = "<!DOCTYPE composition [<!ENTITY e 'value'>]><composition>&e;</composition>"; message = "DTD"; break;
                case "depth": options.MaxDepth = 1; xml = "<composition><child/></composition>"; message = "XML element nesting limit exceeded."; break;
                case "document": options.MaxCharactersInDocument = 32; xml = "<composition>" + new string('x', 64) + "</composition>"; message = "XML document character limit exceeded."; break;
                case "entity": options.AllowDtd = true; options.MaxCharactersFromEntities = 4; xml = "<!DOCTYPE composition [<!ENTITY e '12345'>]><composition>&e;</composition>"; message = "XML expanded entity character limit exceeded."; break;
                case "external": options.AllowDtd = true; xml = "<!DOCTYPE composition [<!ENTITY e SYSTEM 'urn:blocked'>]><composition>&e;</composition>"; message = "External XML entities and DTDs are not permitted."; break;
                default: options.AllowDtd = true; xml = "<!DOCTYPE composition SYSTEM 'urn:blocked'><composition/>"; message = "External XML entities and DTDs are not permitted."; break;
            }
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml)); using var text = new StringReader(xml);
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                if (bytes) Serializer.Deserialize<CompositionPlain>(stream, options);
                else { using var reader = options.CreateReader(text); while (reader.Read()) { } }
            });
            if (policy is "depth" or "document" or "entity")
            {
                var cause = error.InnerException.ShouldBeOfType<CoreXml.Internal.Reader.ParserFailure>();
                cause.RawMessage.ShouldBe(message);
                cause.Code.ShouldBe(policy switch
                {
                    "depth" => CoreXml.Internal.Reader.ParserErrorCode.ElementNestingLimit,
                    "document" => CoreXml.Internal.Reader.ParserErrorCode.DocumentLimit,
                    _ => CoreXml.Internal.Reader.ParserErrorCode.EntityLimit
                });
            }
            error.Message.ShouldContain(message,Shouldly.Case.Sensitive); options.IsReadOnly.ShouldBeTrue();
            if (bytes) stream.CanRead.ShouldBeTrue(); else text.Peek().ShouldBeInRange(-1,char.MaxValue);
        }
    }

    [Test]
    public void Modifier_API_is_one_non_generic_Func_extension_with_ordered_argument_guards()
    {
        var method = typeof(XmlTypeInfoResolver).GetMethods().Where(m => string.Equals(m.Name, "WithAddedModifier", StringComparison.Ordinal)).ShouldHaveSingleItem();
        (method.IsPublic && method.IsStatic).ShouldBeTrue(); method.IsGenericMethod.ShouldBeFalse();
        method.ReturnType.ShouldBe(typeof(IXmlTypeInfoResolver));
        method.GetParameters().Select(p => p.ParameterType).ShouldBe(new[] { typeof(IXmlTypeInfoResolver), typeof(Func<XmlTypeInfo, XmlTypeInfo>) });
        method.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), false).ShouldBeTrue();
        var nullable = new System.Reflection.NullabilityInfoContext();
        nullable.Create(method.ReturnParameter).ReadState.ShouldBe(System.Reflection.NullabilityState.NotNull);
        method.GetParameters().ShouldAllMatch(p => nullable.Create(p).ReadState.ShouldBe(System.Reflection.NullabilityState.NotNull));
        method.GetCustomAttributes(false).Any(a => a is System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute or System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlTypeInfoResolver.WithAddedModifier(null!, null!)).ParamName.ShouldBe("resolver");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new Probe(_ => null).WithAddedModifier(null!)).ParamName.ShouldBe("modifier");
        int calls = 0;
        var resolver = new Probe(_ => { calls++; return PlainInfo(); }).WithAddedModifier(i => { calls++; return i; });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => resolver.GetTypeInfo(null!)).ParamName.ShouldBe("type"); calls.ShouldBe(0);
    }

    [Test]
    public void Modifier_registration_is_pure_branching_snapshots_keep_order_and_exact_intermediate_identity()
    {
        var original = PlainInfo(); var middle = Rename(original, "middle"); var left = Rename(original, "left"); var right = Rename(original, "right");
        var trace = new List<string>();
        var source = new Probe(_ => { trace.Add("source"); return original; });
        var first = source.WithAddedModifier(i => { i.ShouldBeSameAs(original); trace.Add("first"); return middle; });
        var a = first.WithAddedModifier(i => { i.ShouldBeSameAs(middle); trace.Add("left"); return left; });
        var b = first.WithAddedModifier(i => { i.ShouldBeSameAs(middle); trace.Add("right"); return right; });
        trace.ShouldBeEmpty();
        a.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(left); trace.ShouldBe(["source", "first", "left"]); trace.Clear();
        b.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(right); trace.ShouldBe(["source", "first", "right"]); trace.Clear();
        first.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(middle); trace.ShouldBe(["source", "first"]);
        source.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(original); original.RootName.Name.ShouldBe("composition");
    }

    [Test]
    public void Deep_contiguous_modifier_registration_queries_iteratively_and_preserves_duplicate_callbacks()
    {
        int sourceCalls = 0, callbacks = 0; var info = PlainInfo();
        IXmlTypeInfoResolver resolver = new Probe(_ => { sourceCalls++; return info; });
        Func<XmlTypeInfo, XmlTypeInfo> same = i => { callbacks++; return i; };
        for (int i = 0; i < 2048; i++) resolver = resolver.WithAddedModifier(same);
        sourceCalls.ShouldBe(0); callbacks.ShouldBe(0);
        resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(info); sourceCalls.ShouldBe(1); callbacks.ShouldBe(2048);
    }
    [TestCase("miss")] [TestCase("throw")] [TestCase("wrong")]
    public void Modifier_source_misses_errors_and_wrong_types_never_reach_callbacks(string kind)
    {
        int calls = 0, callbacks = 0; var error = new IOException("source");
        var resolver = new Probe(_ => { calls++; if (string.Equals(kind, "throw", StringComparison.Ordinal)) throw error; return string.Equals(kind, "miss", StringComparison.Ordinal) ? null : ConstructorContext.Default.Entry; })
            .WithAddedModifier(i => { callbacks++; return PlainInfo(); });
        for (int i = 0; i < 2; i++)
        {
            if (string.Equals(kind, "miss", StringComparison.Ordinal)) resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeNull();
            else if (string.Equals(kind, "throw", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => resolver.GetTypeInfo(typeof(CompositionPlain))).ShouldBeSameAs(error);
            else ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => resolver.GetTypeInfo(typeof(CompositionPlain))).Message.ShouldContain("different type",Shouldly.Case.Sensitive);
        }
        calls.ShouldBe(2); callbacks.ShouldBe(0);
    }
    [TestCase("null")] [TestCase("wrong")] [TestCase("throw")] [TestCase("invalid")]
    public void Invalid_modifier_results_and_exceptions_stop_without_retrying_later_modifiers_or_resolvers(string kind)
    {
        int calls = 0, callbacks = 0, after = 0, fallback = 0; var info = PlainInfo(); var error = new IOException("modifier");
        var modified = new Probe(_ => { calls++; return info; }).WithAddedModifier(i => {
            callbacks++;
            return kind switch { "null" => null!, "wrong" => ConstructorContext.Default.Entry, "throw" => throw error,
                _ => Rename(i, "bad:name") };
        }).WithAddedModifier(i => { after++; return i; });
        var resolver = XmlTypeInfoResolver.Combine(modified, new Probe(_ => { fallback++; return info; }));
        for (int i = 0; i < 2; i++)
        {
            if (string.Equals(kind, "throw", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => resolver.GetTypeInfo(typeof(CompositionPlain))).ShouldBeSameAs(error);
            else if (string.Equals(kind, "invalid", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => resolver.GetTypeInfo(typeof(CompositionPlain)));
            else ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => resolver.GetTypeInfo(typeof(CompositionPlain))).Message.ShouldContain(string.Equals(kind, "null", StringComparison.Ordinal) ? "returned null" : "different type",Shouldly.Case.Sensitive);
        }
        calls.ShouldBe(2); callbacks.ShouldBe(2); after.ShouldBe(0); fallback.ShouldBe(0);
    }

    [Test]
    public void Whole_combination_and_individual_branch_modifiers_do_not_cross_boundaries()
    {
        var trace = new List<string>(); var original = PlainInfo(); var branch = Rename(original, "branch"); var whole = Rename(original, "whole");
        var miss = new Probe(_ => { trace.Add("miss"); return null; }).WithAddedModifier(i => throw new InvalidOperationException("miss callback"));
        var hit = new Probe(_ => { trace.Add("hit"); return original; }).WithAddedModifier(i => { i.ShouldBeSameAs(original); trace.Add("branch"); return branch; });
        var resolver = XmlTypeInfoResolver.Combine(XmlTypeInfoResolver.Combine(miss, hit).WithAddedModifier(i => {
            i.ShouldBeSameAs(branch); trace.Add("whole"); return whole;
        }), new Probe(_ => throw new InvalidOperationException("later resolver")));
        trace.ShouldBeEmpty(); resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(whole);
        trace.ShouldBe(["miss", "hit", "branch", "whole"]);
        hit.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(branch);
    }
    [TestCase("miss")] [TestCase("null")] [TestCase("wrong")] [TestCase("throw")]
    public void Modifier_failures_remain_cached_after_repair_but_direct_queries_and_fresh_options_retry(string kind)
    {
        int calls = 0, callbacks = 0; bool repaired = false; var info = PlainInfo(); var error = new IOException("modifier");
        var resolver = new Probe(_ => { calls++; return string.Equals(kind, "miss", StringComparison.Ordinal) && !repaired ? null : info; }).WithAddedModifier(i => {
            callbacks++; if (repaired) return i;
            return kind switch { "null" => null!, "wrong" => ConstructorContext.Default.Entry, "throw" => throw error, _ => i };
        });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = TestRecord.Exception(() => Serializer.Serialize(new CompositionPlain(), options)); first.ShouldNotBeNull();
        first.GetType().ShouldBe(string.Equals(kind, "miss", StringComparison.Ordinal) ? typeof(NotSupportedException) : string.Equals(kind, "throw", StringComparison.Ordinal) ? typeof(IOException) : typeof(InvalidOperationException));
        if (string.Equals(kind, "throw", StringComparison.Ordinal)) first.ShouldBeSameAs(error);
        repaired = true;
        TestRecord.Exception(() => Serializer.Deserialize<CompositionPlain>("<composition/>", options)).ShouldBeSameAs(first);
        calls.ShouldBe(1); callbacks.ShouldBe(string.Equals(kind, "miss", StringComparison.Ordinal) ? 0 : 1);
        resolver.GetTypeInfo(typeof(CompositionPlain)).ShouldBeSameAs(info); calls.ShouldBe(2);
        Serializer.Deserialize<CompositionPlain>(Serializer.Serialize(new CompositionPlain(), new XmlSerializerOptions { TypeInfoResolver = resolver }), new XmlSerializerOptions { TypeInfoResolver = resolver }).ShouldNotBeNull();
        calls.ShouldBe(4);
    }

    [Test]
    public void Successful_modifier_results_are_cached_only_by_the_existing_options_owner()
    {
        int calls = 0, callbacks = 0; string name = "first";
        var resolver = new Probe(_ => { calls++; return PlainInfo(); }).WithAddedModifier(i => { callbacks++; return Rename(i, name); });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        string first = Serializer.Serialize(new CompositionPlain(), options); first.ShouldContain("first",Shouldly.Case.Sensitive);
        name = "second"; Serializer.Serialize(new CompositionPlain(), options).ShouldBe(first); calls.ShouldBe(1); callbacks.ShouldBe(1);
        resolver.GetTypeInfo(typeof(CompositionPlain))!.RootName.Name.ShouldBe("second");
        Serializer.Serialize(new CompositionPlain(), new XmlSerializerOptions { TypeInfoResolver = resolver }).ShouldContain("second",Shouldly.Case.Sensitive);
        calls.ShouldBe(3); callbacks.ShouldBe(3);
    }

    [Test]
    public void Two_contexts_registering_the_same_type_keep_original_identity_and_independent_external_options()
    {
        var a = MetadataNamedContext.Default; var b = MetadataDefaultContext.Default;
        var originalA = a.Entry; var originalB = b.MetadataRecord; originalB.ShouldNotBeSameAs(originalA);
        var left = new XmlSerializerOptions { TypeInfoResolver = a.WithAddedModifier(i => Rename(i, "left", "urn:left")) };
        var right = new XmlSerializerOptions { TypeInfoResolver = b.WithAddedModifier(i => Rename(i, "right", "urn:right")), IgnoreNullValues = true };
        var value = new MetadataRecord { Value = 7 };
        string x = Serializer.Serialize(value, left), y = Serializer.Serialize(value, right);
        System.Xml.Linq.XElement.Parse(x).Name.ShouldBe(System.Xml.Linq.XName.Get("left", "urn:left"));
        System.Xml.Linq.XElement.Parse(y).Name.ShouldBe(System.Xml.Linq.XName.Get("right", "urn:right"));
        Serializer.Deserialize<MetadataRecord>(x, left)!.Value.ShouldBe(7); Serializer.Deserialize<MetadataRecord>(y, right)!.Value.ShouldBe(7);
        x.ShouldContain("Label",Shouldly.Case.Sensitive); y.ShouldNotContain("Label",Shouldly.Case.Sensitive);
        a.Entry.ShouldBeSameAs(originalA); a.GetTypeInfo(typeof(MetadataRecord)).ShouldBeSameAs(originalA);
        b.MetadataRecord.ShouldBeSameAs(originalB); b.GetTypeInfo(typeof(MetadataRecord)).ShouldBeSameAs(originalB);
        originalA.RootName.Name.ShouldBe("wire"); originalB.RootName.Name.ShouldBe("wire");
        a.Options.TypeInfoResolver.ShouldBeSameAs(a); b.Options.TypeInfoResolver.ShouldBeSameAs(b);
        a.Options.ShouldNotBeSameAs(left); b.Options.ShouldNotBeSameAs(right);
        System.Xml.Linq.XElement.Parse(Serializer.Serialize(value, a)).Name.LocalName.ShouldBe("wire");
    }

    [Test]
    public void Untyped_replacement_controls_all_eight_routes_and_self_recursion_without_mutating_generated_metadata()
    {
        var context = TestContext.Default; var original = context.Child; int callbacks = 0;
        var resolver = context.WithAddedModifier(i => {
            callbacks++; if (i.Type != typeof(Child)) return i;
            return new XmlTypeInfo(typeof(Child), "changed", original.CreateObject, [
                new XmlPropertyInfo("code", typeof(string), o => ((Child)o).Name, (o, v) => ((Child)o).Name = (string)v!, XmlMemberKind.Attribute, "urn:code", true),
                new XmlPropertyInfo("tail", typeof(Child), o => ((Child)o).Next, (o, v) => ((Child)o).Next = (Child?)v, namespaceUri: "urn:tail")
            ], "urn:changed");
        });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var value = new Child { Name = "<&Ω", Next = new Child { Name = "inner" } };
        string xml = Serializer.Serialize(value, options); var root = System.Xml.Linq.XElement.Parse(xml);
        root.Name.ShouldBe(System.Xml.Linq.XName.Get("changed", "urn:changed"));
        root.Attribute(System.Xml.Linq.XName.Get("code", "urn:code"))!.Value.ShouldBe(value.Name);
        root.Element(System.Xml.Linq.XName.Get("tail", "urn:tail"))!.Attribute(System.Xml.Linq.XName.Get("code", "urn:code"))!.Value.ShouldBe("inner");
        Serializer.Serialize(value, typeof(Child), options).ShouldBe(xml);
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, options); bytes.ShouldBe(Encoding.UTF8.GetBytes(xml));
        using var output = new MemoryStream(); Serializer.Serialize(output, value, options); output.CanWrite.ShouldBeTrue(); output.ToArray().ShouldBe(bytes);
        Check(Serializer.Deserialize<Child>(xml, options)); Check(Serializer.Deserialize(xml, typeof(Child), options).ShouldBeOfType<Child>());
        using var input = new MemoryStream(bytes); Check(Serializer.Deserialize<Child>(input, options)); input.CanRead.ShouldBeTrue();
        Check(Serializer.Deserialize<Child>(bytes.AsSpan(), options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Child>("<changed xmlns='urn:changed'/>", options));
        Serializer.Deserialize<Child>("<changed xmlns='urn:changed' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options).ShouldBeNull();
        callbacks.ShouldBe(1); context.Child.ShouldBeSameAs(original); context.GetTypeInfo(typeof(Child)).ShouldBeSameAs(original);
        original.RootName.Name.ShouldBe("Child"); original.Properties[0].Name.ShouldBe("Name");
        void Check(Child? copy) { copy.ShouldNotBeNull(); copy.Name.ShouldBe(value.Name); var next = copy.Next.ShouldBeOfType<Child>(); next.Name.ShouldBe("inner"); next.Next.ShouldBeNull(); }
    }

    [Test]
    public void Modifier_lookup_never_invokes_factories_and_wrong_factory_results_are_not_fallback_signals()
    {
        int callbacks = 0, factories = 0, later = 0;
        var modified = new Probe(_ => PlainInfo()).WithAddedModifier(i => {
            callbacks++; return new XmlTypeInfo(i.Type, "factory", () => { factories++; return new object(); }, []);
        });
        modified.GetTypeInfo(typeof(CompositionPlain)).ShouldNotBeNull(); factories.ShouldBe(0);
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(modified, new Probe(_ => { later++; return PlainInfo(); })) };
        for (int i = 0; i < 2; i++) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<CompositionPlain>("<factory/>", options)).Message.ShouldContain("factory produced a different type",Shouldly.Case.Sensitive);
        callbacks.ShouldBe(2); factories.ShouldBe(2); later.ShouldBe(0);
    }
    [TestCase(false)] [TestCase(true)]
    public void Modifier_reentry_uses_existing_same_entry_failure_and_acyclic_other_type_resolution(bool same)
    {
        XmlSerializerOptions? options = null; int calls = 0;
        var resolver = XmlTypeInfoResolver.Combine(new Probe(t => t == typeof(CompositionPlain) ? PlainInfo() : null), ConstructorContext.Default)
            .WithAddedModifier(i => { if (i.Type == typeof(CompositionPlain)) { calls++; Serializer.Serialize(same ? (object)new CompositionPlain() : new ConstructorModel(), same ? typeof(CompositionPlain) : typeof(ConstructorModel), options!); } return i; });
        options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        if (same)
        {
            var failure = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new CompositionPlain(), options));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new CompositionPlain(), options)).ShouldBeSameAs(failure);
        }
        else Serializer.Deserialize<CompositionPlain>(Serializer.Serialize(new CompositionPlain(), options), options).ShouldNotBeNull();
        calls.ShouldBe(1);
    }

    [Test]
    public void Parallel_shared_options_resolve_and_transform_each_type_once_then_support_warm_reads()
    {
        int plain = 0, model = 0;
        var resolver = XmlTypeInfoResolver.Combine(new Probe(t => t == typeof(CompositionPlain) ? PlainInfo() : null), ConstructorContext.Default)
            .WithAddedModifier(i => { if (i.Type == typeof(CompositionPlain)) Interlocked.Increment(ref plain); else if (i.Type == typeof(ConstructorModel)) Interlocked.Increment(ref model); return Rename(i, "parallel" + i.Type.Name); });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; options.MakeReadOnly();
        for (int pass = 0; pass < 2; pass++) Parallel.For(0, 32, i => {
            Serializer.Deserialize<CompositionPlain>(Serializer.Serialize(new CompositionPlain(), options), options).ShouldNotBeNull();
            Serializer.Deserialize<ConstructorModel>(Serializer.Serialize(new ConstructorModel { Value = i }, options), options)!.Value.ShouldBe(i);
        });
        plain.ShouldBe(1); model.ShouldBe(1);
    }

    [Test]
    public void Modifier_does_not_add_hidden_reflection_or_override_builtin_converter_and_container_paths()
    {
        int callbacks = 0;
        var missing = XmlTypeInfoResolver.Combine().WithAddedModifier(i => { callbacks++; return i; });
        var options = new XmlSerializerOptions { TypeInfoResolver = missing }; options.Converters.Add(new OffsetIntConverter());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new CompositionFallback(), options));
        callbacks.ShouldBe(0);
        Serializer.Deserialize<string>(Serializer.Serialize("text", options), options).ShouldBe("text");
        Serializer.Serialize(1, options).ShouldContain("101",Shouldly.Case.Sensitive);
        Serializer.Deserialize<int[]>(Serializer.Serialize(new[] { 1, 2 }, options), options).ShouldBe(new[] { 1, 2 });
        callbacks.ShouldBe(0);
        var reflected = new XmlSerializerOptions { TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance.WithAddedModifier(i => Rename(i, "reflected")) };
        Serializer.Deserialize<CompositionFallback>(Serializer.Serialize(new CompositionFallback { Value = 12 }, reflected), reflected)!.Value.ShouldBe(12);
    }

    private static XmlTypeInfo Rename(XmlTypeInfo info, string name, string ns = "") => new(info.Type, name, info.CreateObject, info.Properties, ns);

    private sealed class Probe(Func<Type, XmlTypeInfo?> query) : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => query(type); }
    private sealed class NativeProbe(Func<Type, System.Text.Json.JsonSerializerOptions, JsonMetadata.JsonTypeInfo?> query) : JsonMetadata.IJsonTypeInfoResolver
    { public JsonMetadata.JsonTypeInfo? GetTypeInfo(Type type, System.Text.Json.JsonSerializerOptions options) => query(type, options); }
    private sealed class OffsetIntConverter : CoreXml.Serialization.XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
}

public class CompositionPlain;
public class CompositionEnvelope { public ConstructorModel? Child { get; set; } }
public class CompositionFallback { public int Value { get; set; } }
