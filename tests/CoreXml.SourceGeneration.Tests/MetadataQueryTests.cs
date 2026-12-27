using System.Reflection;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class MetadataQueryTests
{
    private static XmlTypeInfo Info(Type type, string root = "query") => new(type, root, () => Activator.CreateInstance(type)!, []);
    private static Probe Resolver(Func<Type, XmlTypeInfo?> get) => new(get);
    private sealed class Probe(Func<Type, XmlTypeInfo?> get) : IXmlTypeInfoResolver
    {
        public int Calls;
        public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Calls); return get(type); }
    }
    public sealed class Model { public int Value { get; set; } }
    private static XmlTypeInfo ValueInfo(string root = "query", Action? created = null) => new(typeof(Model), root,
        () => { created?.Invoke(); return new Model { Value = -1 }; },
        [new("Value", typeof(int), o => ((Model)o).Value, (o, v) => ((Model)o).Value = (int)v!)]);
    private sealed class Other { }
    private sealed class Converter : XmlConverter<Model>
    {
        public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { reader.ReadElementContentAsString(); return new(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }

    [Test]
    public void Public_shape_and_trimming_annotations_match_explicit_metadata_routes()
    {
        var method = typeof(XmlSerializerOptions).GetMethod(nameof(XmlSerializerOptions.GetTypeInfo), [typeof(Type)])!;
        method.IsPublic.ShouldBeTrue(); method.IsStatic.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(XmlTypeInfo));
        var parameter = method.GetParameters().ShouldHaveSingleItem(); parameter.Name.ShouldBe("type"); parameter.ParameterType.ShouldBe(typeof(Type));
        parameter.IsOptional.ShouldBeFalse(); parameter.HasDefaultValue.ShouldBeFalse();
        var nullability = new NullabilityInfoContext();
        nullability.Create(parameter).ReadState.ShouldBe(NullabilityState.NotNull);
        nullability.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.NotNull);
        method.GetGenericArguments().ShouldBeEmpty();
        var explicitRoute = typeof(Serializer).GetMethods().Single(m => string.Equals(m.Name, nameof(Serializer.Serialize), StringComparison.Ordinal) && m.GetParameters() is var p && p.Length == 3 && p[2].ParameterType == typeof(XmlTypeInfo));
        foreach (var attribute in new[] { typeof(System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute), typeof(System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute) })
            method.GetCustomAttribute(attribute)!.GetType().GetProperty("Message")!.GetValue(method.GetCustomAttribute(attribute)).ShouldBe(explicitRoute.GetCustomAttribute(attribute)!.GetType().GetProperty("Message")!.GetValue(explicitRoute.GetCustomAttribute(attribute)));
    }

    [Test]
    public void Null_type_throws_before_freeze_and_has_type_parameter_name()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => throw new Exception("must not query")) };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => options.GetTypeInfo(null!)).ParamName.ShouldBe("type");
        options.IsReadOnly.ShouldBeFalse(); options.WriteIndented = true;
    }
    [TestCase("void")] [TestCase("open")] [TestCase("parameter")] [TestCase("byref")] [TestCase("pointer")] [TestCase("byreflike")]
    public void Invalid_roots_are_rejected_before_freeze_or_resolver(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => { calls++; return null; }) };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => options.GetTypeInfo(type)).Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
        options.IsReadOnly.ShouldBeFalse(); calls.ShouldBe(0); options.WriteIndented = true;
    }
    [TestCase("void")] [TestCase("open")] [TestCase("parameter")] [TestCase("byref")] [TestCase("pointer")] [TestCase("byreflike")]
    public void Invalid_roots_leave_already_frozen_options_and_cache_untouched(string kind)
    {
        var good = Info(typeof(Model)); int calls = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => { calls++; return good; }) };
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(good); calls.ShouldBe(1);
        Type invalid = kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => options.GetTypeInfo(invalid)); options.IsReadOnly.ShouldBeTrue(); calls.ShouldBe(1);
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(good); calls.ShouldBe(1);
    }

    [Test]
    public void First_valid_query_freezes_before_resolver_and_caches_exact_identity()
    {
        XmlSerializerOptions? options = null; bool frozenDuringCallback = false; var info = Info(typeof(Model));
        var resolver = Resolver(_ => { frozenDuringCallback = options!.IsReadOnly; return info; });
        options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info); frozenDuringCallback.ShouldBeTrue();
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info); resolver.Calls.ShouldBe(1);
    }

    [Test]
    public void Query_first_success_is_shared_with_serializer_lookup()
    {
        int created = 0; var info = ValueInfo(created: () => created++); var resolver = Resolver(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info); created.ShouldBe(0);
        const string wire = "<query><Value>11</Value></query>";
        Serializer.Serialize(new Model { Value = 11 }, options).ShouldBe(wire); resolver.Calls.ShouldBe(1);
        Serializer.Deserialize<Model>(wire, options)!.Value.ShouldBe(11); created.ShouldBe(1);
    }

    [Test]
    public void Serializer_first_success_is_shared_with_public_query()
    {
        var info = ValueInfo(); var resolver = Resolver(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Serializer.Serialize(new Model { Value = 17 }, options).ShouldBe("<query><Value>17</Value></query>");
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info); resolver.Calls.ShouldBe(1);
    }

    [Test]
    public void Missing_resolver_result_is_cached_and_public_query_does_not_reflect_fallback()
    {
        var resolver = Resolver(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = TestRecord.Exception(() => options.GetTypeInfo(typeof(Model)));
        first.ShouldBeOfType<NotSupportedException>(); TestRecord.Exception(() => Serializer.Serialize(new Model(), options)).ShouldBeSameAs(first);
        resolver.Calls.ShouldBe(1);
    }

    [Test]
    public void Wrong_type_metadata_failure_is_cached_and_shared_with_serializer()
    {
        var wrong = Info(typeof(Other)); var resolver = Resolver(_ => wrong); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.GetTypeInfo(typeof(Model)));
        TestRecord.Exception(() => Serializer.Serialize(new Model(), options)).ShouldBeSameAs(first); resolver.Calls.ShouldBe(1);
    }
    [TestCase("typed")] [TestCase("io")]
    public void Resolver_exceptions_are_cached_exactly_without_coercion_and_shared(string kind)
    {
        Exception expected = string.Equals(kind, "io", StringComparison.Ordinal) ? new IOException("resolver io") : new NotSupportedException("user resolver");
        var resolver = Resolver(_ => throw expected); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = TestRecord.Exception(() => options.GetTypeInfo(typeof(Model)));
        first.ShouldBeSameAs(expected); TestRecord.Exception(() => Serializer.Serialize(new Model(), options)).ShouldBeSameAs(first); resolver.Calls.ShouldBe(1);
    }
    [TestCase("miss")] [TestCase("wrong")] [TestCase("io")]
    public void Cached_failure_does_not_repair_source_and_copy_retries_with_fresh_cache(string kind)
    {
        bool repaired = false; var originalError = new IOException("source error"); var resolver = Resolver(_ =>
            !repaired ? kind switch { "miss" => null, "wrong" => Info(typeof(Other)), _ => throw originalError } : Info(typeof(Model)));
        var source = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var error = TestRecord.Exception(() => source.GetTypeInfo(typeof(Model))); error.ShouldNotBeNull();
        repaired = true; TestRecord.Exception(() => source.GetTypeInfo(typeof(Model))).ShouldBeSameAs(error);
        var copy = new XmlSerializerOptions(source); copy.GetTypeInfo(typeof(Model)).Type.ShouldBeSameAs(typeof(Model));
        resolver.Calls.ShouldBe(2); source.IsReadOnly.ShouldBeTrue(); copy.IsReadOnly.ShouldBeTrue();
    }

    [Test]
    public void Explicit_miss_remains_authoritative()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => null) };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => options.GetTypeInfo(typeof(Model)));
    }

    [Test]
    public void Context_public_entry_returns_actual_owned_metadata_and_keeps_original_options()
    {
        var context = new OwnedOptionsContext(); var original = context.Options;
        original.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeSameAs(context.GetTypeInfo(typeof(ContextOptionsModel))); context.Options.ShouldBeSameAs(original);
        original.TypeInfoResolver.ShouldBeSameAs(context);
    }

    [Test]
    public void Independent_options_reuse_context_definition_without_rebinding_context()
    {
        var context = new OwnedOptionsContext(); var original = context.Options; var external = new XmlSerializerOptions { TypeInfoResolver = context };
        external.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeSameAs(context.GetTypeInfo(typeof(ContextOptionsModel))); external.TypeInfoResolver.ShouldBeSameAs(context);
        context.Options.ShouldBeSameAs(original); context.Options.ShouldNotBeSameAs(external);
    }

    [Test]
    public void Independent_options_can_override_context_metadata_through_ordered_combination()
    {
        var context = new OwnedOptionsContext(); var original = context.Options.GetTypeInfo(typeof(ContextOptionsModel));
        var replacement = new XmlTypeInfo(typeof(ContextOptionsModel), "alternative", () => new ContextOptionsModel(),
            [new("v", typeof(int), o => ((ContextOptionsModel)o).Value, (o, v) => ((ContextOptionsModel)o).Value = (int)v!)]);
        var resolver = XmlTypeInfoResolver.Combine(new Probe(t => t == typeof(ContextOptionsModel) ? replacement : null), context);
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        options.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeSameAs(replacement);
        const string wire = "<alternative><v>11</v></alternative>";
        Serializer.Serialize(new ContextOptionsModel { Value = 11 }, options).ShouldBe(wire);
        Serializer.Deserialize<ContextOptionsModel>(wire, options)!.Value.ShouldBe(11);
        context.Options.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeSameAs(original);
    }

    [Test]
    public void Lookup_does_not_dispatch_metadata_delegates()
    {
        int factory = 0, get = 0, set = 0, predicate = 0, lifecycle = 0, conversion = 0;
        var info = new XmlTypeInfo(typeof(Model), "effects", () => { factory++; return new Model(); },
            [new XmlPropertyInfo("Value", typeof(int), _ => { get++; return 1; }, (_, _) => set++, XmlMemberKind.Element, "", false, 0, (_, _) => { predicate++; return true; })], "",
            _ => lifecycle++, _ => lifecycle++, _ => lifecycle++, _ => lifecycle++);
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => info) }; options.Converters.Add(new EffectConverter(() => conversion++));
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info);
        ((factory, get, set, predicate, lifecycle, conversion)).ShouldBe((0, 0, 0, 0, 0, 0));
    }

    private sealed class EffectConverter(Action call) : XmlConverter<Model>
    {
        public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { call(); return new Model(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) { call(); writer.WriteString("opaque"); }
    }

    [Test]
    public void Public_query_invokes_selected_modifier_but_not_model_delegates()
    {
        int modifiers = 0, factories = 0; var original = new XmlTypeInfo(typeof(Model), "query", () => { factories++; return new Model(); }, []);
        var resolver = Resolver(_ => original).WithAddedModifier(info => { modifiers++; return info; });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var selected = options.GetTypeInfo(typeof(Model));
        selected.ShouldBeSameAs(original); modifiers.ShouldBe(1); factories.ShouldBe(0);
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(selected); modifiers.ShouldBe(1);
    }

    [Test]
    public void Opaque_converter_does_not_make_query_converter_approval()
    {
        var info = new XmlTypeInfo(typeof(Model), "query", () => new Model(), [], "", _ => { }, null, null, null);
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => info) }; options.Converters.Add(new Converter());
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new Model(), options, info));
        Serializer.Serialize(new Model(), options).ShouldBe("<Model>opaque</Model>");
        Serializer.Serialize(new Model(), new XmlSerializerOptions { Converters = { new Converter() } }).ShouldBe("<Model>opaque</Model>");
    }

    [Test]
    public void Reflection_default_profile_is_unchanged_while_query_respects_explicit_miss()
    {
        var reflected = new XmlSerializerOptions(); reflected.GetTypeInfo(typeof(Model)).Properties.ShouldHaveSingleItem();
        var explicitMiss = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => null) };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => explicitMiss.GetTypeInfo(typeof(Model)));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => null) }.GetTypeInfo(typeof(int)));
        var scalar = new XmlSerializerOptions(); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => scalar.GetTypeInfo(typeof(int)));
        Serializer.Serialize(11, scalar).ShouldBe("<Int32>11</Int32>");
        Serializer.Serialize(new Model { Value = 4 }, new XmlSerializerOptions()).ShouldContain("<Value>4</Value>",Shouldly.Case.Sensitive);
        Serializer.Serialize(5, new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => null) }).ShouldBe("<Int32>5</Int32>");
    }

    [Test]
    public void Operation_local_root_and_self_recursion_do_not_populate_options_cache()
    {
        int calls = 0, factories = 0;
        var property = new XmlPropertyInfo("Next", typeof(Loop), o => ((Loop)o).Next, (o, v) => ((Loop)o).Next = (Loop?)v);
        var explicitInfo = new XmlTypeInfo(typeof(Loop), "local", () => { factories++; return new Loop(); }, [property]);
        var selected = new XmlTypeInfo(typeof(Loop), "selected", () => new Loop(), []);
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => { calls++; return selected; }) };
        var xml = Serializer.Serialize(new Loop { Next = new Loop() }, options, explicitInfo);
        xml.ShouldContain("<local>",Shouldly.Case.Sensitive); calls.ShouldBe(0); factories.ShouldBe(0);
        options.GetTypeInfo(typeof(Loop)).ShouldBeSameAs(selected); calls.ShouldBe(1);
        var copy = Serializer.Deserialize("<local><Next/></local>", options, explicitInfo).ShouldBeOfType<Loop>();
        copy.Next.ShouldNotBeNull(); calls.ShouldBe(1); factories.ShouldBe(2);
        options.GetTypeInfo(typeof(Loop)).ShouldBeSameAs(selected); calls.ShouldBe(1);
    }
    private sealed class Loop { public Loop? Next { get; set; } }

    [Test]
    public void Explicit_options_last_routes_and_streams_preserve_values_and_borrowed_inputs()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new OwnedOptionsContext() };
        var info = options.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeOfType<XmlTypeInfo<ContextOptionsModel>>();
        var value = new ContextOptionsModel { Value = 17, Label = "eleven" }; var bytes = Serializer.SerializeToUtf8Bytes(value, options, info);
        var read = Serializer.Deserialize(bytes.AsSpan(), options, info)!; read.Value.ShouldBe(17); read.Label.ShouldBe("eleven");
        using var input = new MemoryStream(bytes); Serializer.Deserialize(input, options, info)!.Value.ShouldBe(17); input.CanRead.ShouldBeTrue();
        using var output = new MemoryStream(); Serializer.Serialize(output, value, options, info); output.CanWrite.ShouldBeTrue();
        Serializer.Deserialize<ContextOptionsModel>(output.ToArray().AsSpan(), options)!.Value.ShouldBe(17);
    }
    [TestCase("dtd")] [TestCase("internal")] [TestCase("external")]
    [TestCase("depth")] [TestCase("document")] [TestCase("entity")]
    public void Query_freezing_preserves_reader_security_settings_and_owned_reason(string policy)
    {
        foreach (bool stream in new[] { false, true })
        {
            var options = new XmlSerializerOptions { AllowDtd = policy is "internal" or "external" or "entity" };
            if (string.Equals(policy, "depth", StringComparison.Ordinal)) options.MaxDepth = 1;
            if (string.Equals(policy, "document", StringComparison.Ordinal)) options.MaxCharactersInDocument = 16;
            if (string.Equals(policy, "entity", StringComparison.Ordinal)) options.MaxCharactersFromEntities = 1;
            options.GetTypeInfo(typeof(Model));
            string xml = policy switch { "external" => "<!DOCTYPE r SYSTEM 'urn:stx:blocked'><r/>", "depth" => "<r><c/></r>",
                "document" => "<r>0123456789012345678901234567890123456789</r>", _ => "<!DOCTYPE r [<!ENTITY x 'ok'>]><r>&x;</r>" };
            if (string.Equals(policy, "internal", StringComparison.Ordinal)) Read(options, xml, stream).ShouldBe("ok");
            else
            {
                string reason = policy switch { "dtd" => "DTD", "depth" => "XML element nesting limit exceeded.", "document" => "XML document character limit exceeded.",
                    "entity" => "XML expanded entity character limit exceeded.", _ => "External XML entities and DTDs are not permitted." };
                var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(options, xml, stream));
                error.ToString().ShouldContain(reason,Shouldly.Case.Sensitive);
                if (policy is "depth" or "document" or "entity")
                {
                    var cause = error.InnerException.ShouldBeOfType<CoreXml.Internal.Reader.ParserFailure>();
                    cause.RawMessage.ShouldBe(reason);
                    cause.Code.ShouldBe(policy switch
                    {
                        "depth" => CoreXml.Internal.Reader.ParserErrorCode.ElementNestingLimit,
                        "document" => CoreXml.Internal.Reader.ParserErrorCode.DocumentLimit,
                        _ => CoreXml.Internal.Reader.ParserErrorCode.EntityLimit
                    });
                }
                var relaxed = new XmlSerializerOptions(options) { AllowDtd = true, MaxDepth = 64, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128 };
                Read(relaxed, "<!DOCTYPE r [<!ENTITY x 'ok'>]><r>&x;</r>", stream).ShouldBe("ok");
            }
        }
    }

    private static string Read(XmlSerializerOptions options, string xml, bool stream)
    {
        using var text = new StringReader(xml); using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        try { using var reader = stream ? options.CreateReader(input) : options.CreateReader(text); var result = new System.Text.StringBuilder();
            while (reader.Read()) if (reader.NodeType == CoreXmlNodeType.Text) result.Append(reader.Value); return result.ToString(); }
        finally { input.CanRead.ShouldBeTrue(); _ = text.Peek(); }
    }

    [Test]
    public void Null_type_on_frozen_options_does_not_query_or_change_cached_success()
    {
        var info = ValueInfo(); var probe = Resolver(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => options.GetTypeInfo(null!)).ParamName.ShouldBe("type");
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info); probe.Calls.ShouldBe(1); options.IsReadOnly.ShouldBeTrue();
    }
    [TestCase("miss")] [TestCase("wrong")] [TestCase("typed")] [TestCase("io")]
    public void Serializer_first_failure_is_shared_with_public_query_without_retry(string kind)
    {
        Exception failure = string.Equals(kind, "io", StringComparison.Ordinal) ? new IOException("io") : new NotSupportedException("user");
        var probe = Resolver(_ => kind switch { "miss" => null, "wrong" => Info(typeof(Other)), _ => throw failure });
        var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        var first = TestRecord.Exception(() => Serializer.Serialize(new Model { Value = 17 }, options)); first.ShouldNotBeNull();
        if (kind is "typed" or "io") first.ShouldBeSameAs(failure);
        TestRecord.Exception(() => options.GetTypeInfo(typeof(Model))).ShouldBeSameAs(first); probe.Calls.ShouldBe(1);
    }

    [Test]
    public void Two_contexts_with_different_definitions_keep_per_options_selection_and_real_assignments()
    {
        var a = new DefinitionContext(ValueInfo("first")); var b = new DefinitionContext(ValueInfo("second"));
        var first = a.Options.GetTypeInfo(typeof(Model)); var second = b.Options.GetTypeInfo(typeof(Model)); second.ShouldNotBeSameAs(first);
        Serializer.Serialize(new Model { Value = 11 }, a.Options).ShouldBe("<first><Value>11</Value></first>");
        Serializer.Deserialize<Model>("<second><Value>17</Value></second>", b.Options)!.Value.ShouldBe(17);
        var external = new XmlSerializerOptions { TypeInfoResolver = a }; external.GetTypeInfo(typeof(Model)).ShouldBeSameAs(first);
        a.Options.TypeInfoResolver.ShouldBeSameAs(a); b.Options.TypeInfoResolver.ShouldBeSameAs(b); a.Options.ShouldNotBeSameAs(external);
    }
    private sealed class DefinitionContext(XmlTypeInfo info) : XmlSerializerContext
    { public override XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null; }

    [Test]
    public void Frozen_options_parallel_queries_publish_one_successful_resolution()
    {
        int calls = 0; var info = Info(typeof(Model)); var resolver = Resolver(_ => { Interlocked.Increment(ref calls); return info; });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; options.MakeReadOnly();
        Parallel.For(0, 64, _ => options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info)); calls.ShouldBe(1);
    }

    [Test]
    public void Frozen_options_parallel_queries_publish_one_cached_fault()
    {
        int calls = 0; var error = new IOException("one fault"); var resolver = Resolver(_ => { Interlocked.Increment(ref calls); throw error; });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; options.MakeReadOnly();
        Parallel.For(0, 64, _ => TestRecord.Exception(() => options.GetTypeInfo(typeof(Model))).ShouldBeSameAs(error)); calls.ShouldBe(1);
    }

    [Test]
    public void Query_freeze_does_not_dispatch_converter_but_ordinary_converter_path_still_bypasses_metadata()
    {
        int calls = 0; var options = new XmlSerializerOptions(); options.Converters.Add(new EffectConverter(() => calls++));
        options.GetTypeInfo(typeof(Model)); calls.ShouldBe(0);
        Serializer.Serialize(new Model(), options).ShouldBe("<Model>opaque</Model>"); calls.ShouldBe(1);
    }
}
